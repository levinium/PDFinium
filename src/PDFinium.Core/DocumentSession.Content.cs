using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// Editing the page's own content: changes to the text, pictures and graphics the file has, and
/// new ones added to it. Each change is one undo step; the pages are drawn again with them, and
/// saving writes them into the pages.
/// </summary>
public sealed partial class DocumentSession
{
    public const double AddedLineSpacing = 1.15;

    private readonly Dictionary<int, Task<List<PageItem>>> _items = [];
    private readonly Dictionary<PageItem, ItemEdit> _edits = [];
    private readonly List<PageItem> _added = [];

    /// <summary>Items changed since the file was opened or saved, with how.</summary>
    public IReadOnlyDictionary<PageItem, ItemEdit> Edits => _edits;

    /// <summary>Content added since the file was opened or saved.</summary>
    public IReadOnlyList<PageItem> Added => _added;

    /// <summary>Something to write into the pages on the next save.</summary>
    public bool HasContentChanges => _edits.Count > 0 || _added.Count > 0 || _stamps.Count > 0;

    /// <summary>After the pages show changed content: the page pictures need drawing again.</summary>
    public event EventHandler? ContentChanged;

    /// <summary>Counts every content change; <see cref="ShownVersion"/> catches up once the pages show it.</summary>
    public int ContentVersion { get; private set; }

    public int ShownVersion { get; private set; }

    /// <summary>The page's text, pictures and graphics, as the file has them (edits don't change this list).</summary>
    public Task<List<PageItem>> PageItemsAsync(int page)
    {
        if (!_items.TryGetValue(page, out var task) || task.IsFaulted)
        {
            _items[page] = task = ReadItems(page);
        }

        return task;
    }

    private async Task<List<PageItem>> ReadItems(int page)
    {
        var g = Pages[page].Geometry;
        return PageItem.Read(page, await Pdfium.ReadPageObjectsAsync(page), g.Width, g.Height);
    }

    /// <summary>The page's lines of text.</summary>
    public async Task<List<TextLine>> TextLinesAsync(int page) => [.. (await PageItemsAsync(page)).OfType<TextLine>()];

    /// <summary>How an item has been changed (an empty edit when it hasn't).</summary>
    public ItemEdit EditOf(PageItem item) => _edits.TryGetValue(item, out var e) ? e : new ItemEdit();

    /// <summary>The words a line of text, or added text, shows now.</summary>
    public string TextOf(PageItem item) => EditOf(item).Text ?? (item as TextLine)?.Text ?? (item as TextParagraph)?.Text ?? (item as AddedText)?.Source?.Text ?? "";

    /// <summary>Text laid out by <see cref="LayOut"/>: added text, and text with several looks, line breaks or paragraph settings.</summary>
    private bool Formatted(PageItem item) =>
        item is AddedText || EditOf(item) is { Runs: not null } or { Paragraphs: not null } or { Sizing: not null } or { VAlign: not null } || TextOf(item).Contains(TextBreaks.Line);

    /// <summary>
    /// How text's box is sized now: as changed, as PDFinium wrote it, or as the file has it (a line
    /// as wide as its words, a paragraph wrapped in its width). Turned lines are always as wide as their words.
    /// </summary>
    public TextSizing SizingOf(PageItem item) => item switch
    {
        TextLine { Angle: not 0 } => TextSizing.AutoWidth,
        _ when EditOf(item).Sizing is { } changed => changed,
        _ => OwnSizing(item),
    };

    private static TextSizing OwnSizing(PageItem item) => item switch
    {
        AddedText a => a.Sizing,
        TextParagraph => TextSizing.AutoHeight,
        _ => TextSizing.AutoWidth,
    };

    /// <summary>Where text's words sit in a box with a set height: as changed, as PDFinium wrote it, or at the top.</summary>
    public TextVAlign VAlignOf(PageItem item) => EditOf(item).VAlign ?? (item as AddedText)?.VAlign ?? TextVAlign.Top;

    /// <summary>
    /// Puts text's words at the top, middle or bottom of a box with a set height, or, in a box as
    /// tall as its words, sets the edge it grows away from as lines are added. As one undo step.
    /// </summary>
    public void SetVAlign(PageItem item, TextVAlign align)
    {
        if (align == VAlignOf(item) || !CanSize(item))
        {
            return;
        }

        if (!InBox(item))
        {
            // A line of the file's text goes into a box of its own, its words staying where they are.
            ResizeText(item, BoundsOf(item), SizingOf(item), "Vertical alignment", align: align);
            return;
        }

        // A box as tall as its words is anchored where it is now.
        var now = FitsHeight(SizingOf(item)) ? BoundsOf(item) : (PdfRect?)null;
        Edit(item, e => e with { VAlign = align, Bounds = now ?? e.Bounds }, "Vertical alignment");
    }

    /// <summary>Text that wraps to a set width now (rather than growing as wide as its words).</summary>
    public bool Wraps(PageItem item) => item.IsText && !FitsWidth(SizingOf(item));

    /// <summary>The box's width fits the words: they never wrap.</summary>
    public static bool FitsWidth(TextSizing sizing) => sizing is TextSizing.AutoWidth or TextSizing.FixedHeight;

    /// <summary>The box's height fits the words, rather than being set.</summary>
    public static bool FitsHeight(TextSizing sizing) => sizing is TextSizing.AutoWidth or TextSizing.AutoHeight;

    /// <summary>The sizing with the width and the height each fitting the words or set.</summary>
    public static TextSizing SizingFor(bool fitWidth, bool fitHeight) => (fitWidth, fitHeight) switch
    {
        (true, true) => TextSizing.AutoWidth,
        (false, true) => TextSizing.AutoHeight,
        (true, false) => TextSizing.FixedHeight,
        _ => TextSizing.Fixed,
    };

    /// <summary>
    /// Text laid out in a box (its top and left), rather than from a line of the file's text's
    /// own baseline: everything but a line as wide as its words with nothing set on its box.
    /// </summary>
    public bool InBox(PageItem item) =>
        item.IsText && !(item is TextLine line && (line.Angle != 0 || SizingOf(line) == TextSizing.AutoWidth && EditOf(line).VAlign == null));

    /// <summary>Whether text's box can be resized: everything but a turned line.</summary>
    public static bool CanSize(PageItem item) => item.IsText && item is not TextLine { Angle: not 0 };

    /// <summary>How text draws now: its own style with any changes made to it.</summary>
    public TextStyle StyleOf(PageItem item)
    {
        var e = EditOf(item);
        if (e.Runs is { Count: > 0 } runs)
        {
            return runs[0].Style; // Text in more than one style: its first words' look.
        }

        var own = OwnStyleOf(item);
        return new TextStyle(e.Family ?? own.Family, e.Size ?? own.Size, e.Bold ?? own.Bold, e.Italic ?? own.Italic, e.Color ?? own.Color)
        {
            LetterSpacing = own.LetterSpacing,
            WordSpacing = own.WordSpacing,
            Underline = own.Underline,
            Strike = own.Strike,
            Script = own.Script,
        };
    }

    /// <summary>
    /// The file's own line of text whose font draws an item's words: a line or paragraph whose
    /// font, weight and slant are unchanged, and whose font has every character it shows now.
    /// </summary>
    public TextLine? OwnFontOf(PageItem item)
    {
        var line = item as TextLine ?? (item as TextParagraph)?.First;
        var e = EditOf(item);
        return line != null && (e.Family ?? line.Family) == line.Family && (e.Bold ?? line.Bold) == line.Bold
            && (e.Italic ?? line.Italic) == line.Italic && line.FontHas(TextOf(item)) ? line : null;
    }

    /// <summary>How wide words are when an item draws them at <paramref name="size"/>: in its own font if it keeps it.</summary>
    public double Measure(PageItem item, string text, double size) =>
        OwnFontOf(item) is { } own ? own.MeasureOwn(text, size) : StyleOf(item) is var style ? FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, size) : 0;

    /// <summary>
    /// Wrapping text's lines: wrapped to its width (or to the width of <paramref name="box"/>),
    /// or a paragraph's own lines while nothing has made it rewrap.
    /// </summary>
    public List<string> LinesOf(PageItem item, PdfRect? box = null)
    {
        if (box == null && item is TextParagraph kept && !Rewraps(kept))
        {
            return [.. kept.Lines.Select(l => l.Text)];
        }

        if (Formatted(item))
        {
            return [.. LayOut(item, box).Select(l => l.Text)];
        }

        var style = StyleOf(item);
        var width = (box ?? EditOf(item).Bounds ?? item.Bounds).Width;
        return AppearanceBuilder.Wrap(t => Measure(item, t, style.Size), TextOf(item), Math.Max(style.Size, width));
    }

    /// <summary>A paragraph is drawn again, wrapped, once its words, style or width change; added text always is.</summary>
    public bool Rewraps(PageItem item) => item switch
    {
        AddedText => true,
        TextParagraph p => EditOf(p) is var e && (e.Redraws || e.Bounds is { } b && Math.Abs(b.Width - p.Bounds.Width) > 0.5),
        _ => false,
    };

    /// <summary>The distance between the baselines of wrapping text: a paragraph keeps its own spacing.</summary>
    public double LineStepOf(PageItem item) => StepFor(item, StyleOf(item).Size, ParagraphsOf(item)[0]);

    /// <summary>Where the first baseline of wrapping text falls when its box's top is <paramref name="box"/>'s.</summary>
    public double FirstBaselineAt(PageItem item, PdfRect box)
    {
        var style = StyleOf(item);
        if (item is TextParagraph p)
        {
            return box.Top - (p.Bounds.Top - p.First.Y) * style.Size / p.First.Size;
        }


        var (ascent, _) = FontMetrics.Vertical(style.Family);
        return box.Top - (LineStepOf(item) - style.Size) / 2 - style.Size * ascent;
    }

    /// <summary>
    /// Where text in a box sits if its box is <paramref name="box"/>: that top and left, its width
    /// (or as wide as its words), as tall as its lines (or the box, if set and taller). Sized as
    /// <paramref name="sizing"/> says, or as it is now.
    /// </summary>
    public PdfRect TextBoundsAt(PageItem item, PdfRect box, TextSizing? sizing = null)
    {
        if (Formatted(item) || sizing is { } other && other != SizingOf(item))
        {
            return RichBoundsAt(item, box, sizing);
        }

        var lines = Math.Max(1, LinesOf(item, box).Count);
        if (item is TextParagraph p)
        {
            var descent = (p.First.Y - p.First.Bounds.Bottom) * StyleOf(p).Size / p.First.Size;
            return new PdfRect(box.Left, FirstBaselineAt(p, box) - (lines - 1) * LineStepOf(p) - descent, box.Right, box.Top);
        }

        var height = lines * StyleOf(item).Size * AddedLineSpacing;
        return new PdfRect(box.Left, box.Top - height, box.Right, box.Top);
    }

    /// <summary>Where an item is now: moved, stretched, or as large as its words.</summary>
    public PdfRect BoundsOf(PageItem item)
    {
        var edit = EditOf(item);
        if (item is AddedText added)
        {
            return TextBoundsAt(added, edit.Bounds ?? added.Bounds);
        }

        if (item is TextParagraph paragraph)
        {
            var box = edit.Bounds ?? paragraph.Bounds;
            if (Rewraps(paragraph))
            {
                return TextBoundsAt(paragraph, box);
            }

            var (dx, dy) = (box.Left - paragraph.Bounds.Left, box.Top - paragraph.Bounds.Top);
            var b = paragraph.Bounds;
            return new PdfRect(b.Left + dx, b.Bottom + dy, b.Right + dx, b.Top + dy);
        }

        if (item is AddedShape { IsLine: true } drawnLine)
        {
            return Comment.LineBounds(EndsOf(drawnLine), edit.StrokeWidth ?? drawnLine.StrokeWidth, drawnLine.Kind == CommentKind.Arrow);
        }

        if (item is not TextLine line)
        {
            return edit.Bounds ?? item.Bounds;
        }

        if (InBox(line))
        {
            return TextBoundsAt(line, edit.Bounds ?? line.Bounds);
        }

        var bounds = line.Bounds;
        if (edit.Runs != null || edit.Paragraphs != null)
        {
            bounds = line.Angle == 0 ? RichLineBounds(line) : TurnedBounds(line, Math.Max(4, LayOut(line)[0].Width), LayOut(line)[0].Size);
        }
        else if (edit.Redraws)
        {
            var size = edit.Size ?? line.Size;
            var k = size / line.Size;
            var width = Math.Max(4, Measure(line, TextOf(line), size));
            bounds = line.Angle == 0
                ? new PdfRect(bounds.Left, line.Y - (line.Y - bounds.Bottom) * k, bounds.Left + width, line.Y + (bounds.Top - line.Y) * k)
                : TurnedBounds(line, width, size);
        }

        if (edit.Bounds is { } moved)
        {
            var (dx, dy) = (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom);
            bounds = new PdfRect(bounds.Left + dx, bounds.Bottom + dy, bounds.Right + dx, bounds.Top + dy);
        }

        return bounds;
    }

    /// <summary>The box round turned text drawn again: its words' box, turned about where its baseline starts.</summary>
    private PdfRect TurnedBounds(TextLine line, double width, double size)
    {
        var (ascent, descent) = FontMetrics.Vertical(StyleOf(line).Family);
        var a = line.Angle * Math.PI / 180;
        var (cos, sin) = (Math.Cos(a), Math.Sin(a));
        var corners = new[] { (0.0, -descent * size), (width, -descent * size), (width, ascent * size), (0.0, ascent * size) }
            .Select(p => (X: line.X + p.Item1 * cos - p.Item2 * sin, Y: line.Y + p.Item1 * sin + p.Item2 * cos)).ToList();
        return new PdfRect(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
    }

    /// <summary>Where an added line's ends are now: start at (Left, Bottom), end at (Right, Top).</summary>
    public PdfRect EndsOf(AddedShape line) => EditOf(line).Ends ?? line.Ends;

    /// <summary>Changes an item as one undo step.</summary>
    public void Edit(PageItem item, Func<ItemEdit, ItemEdit> change, string description, object? mergeKey = null)
    {
        var before = EditOf(item);
        var after = CarryStyle(item, before, change(before));
        if (after.Runs == null && ((item as TextLine)?.Text ?? (item as TextParagraph)?.Text) is { } own && after.Text == own)
        {
            after = after with { Text = null }; // Its own words again: no new words to draw.
        }

        if (after == before)
        {
            return;
        }

        Set(item, after);
        Undo.Push(new UndoStep(description, () => Set(item, before), () => Set(item, after), mergeKey));
    }

    private void Set(PageItem item, ItemEdit value)
    {
        if (value.IsEmpty)
        {
            _edits.Remove(item);
        }
        else
        {
            _edits[item] = value;
        }

        _ = ShowContentAsync();
    }

    /// <summary>Puts new content on its page as one undo step.</summary>
    public void AddItem(PageItem item, ItemEdit start, string description)
    {
        void Add()
        {
            _added.Add(item);
            Set(item, start);
        }

        void Remove()
        {
            _added.Remove(item);
            _edits.Remove(item);
            _ = ShowContentAsync();
        }

        Add();
        Undo.Push(new UndoStep(description, Remove, Add));
    }

    /// <summary>Content added to a page, still there (not deleted).</summary>
    public IEnumerable<PageItem> AddedOn(int page) => _added.Where(a => a.PageIndex == page);

    /// <summary>
    /// New text on a page, with its top-left corner at (x, y), wrapping at <paramref name="width"/>
    /// (or, sized <see cref="TextSizing.AutoWidth"/>, as wide as its words).
    /// </summary>
    public AddedText AddText(int page, double x, double y, double width, string text, TextStyle style, TextSizing sizing = TextSizing.AutoHeight, double? height = null)
    {
        var item = new AddedText(page, new PdfRect(x, y - (height ?? style.Size), x + width, y)) { Added = Guid.NewGuid(), Sizing = sizing };
        AddItem(item, new ItemEdit { Text = text, Family = style.Family, Size = style.Size, Bold = style.Bold, Italic = style.Italic, Color = style.Color }, "Add text");
        return item;
    }

    /// <summary>A new picture on a page, filling <paramref name="at"/>.</summary>
    public PagePicture AddPicture(int page, ImageData image, PdfRect at)
    {
        var item = new PagePicture(page, [], at) { Added = Guid.NewGuid() };
        AddItem(item, new ItemEdit { Picture = image, PictureAt = at }, "Add picture");
        return item;
    }

    /// <summary>
    /// A new rectangle or ellipse filling a box, or a line or arrow between two points (start at
    /// (Left, Bottom), end at (Right, Top)).
    /// </summary>
    public AddedShape AddShape(int page, CommentKind kind, PdfRect drawn, uint stroke, double width)
    {
        var line = kind is CommentKind.Line or CommentKind.Arrow;
        var bounds = line
            ? Comment.LineBounds(drawn, width, kind == CommentKind.Arrow)
            : new PdfRect(Math.Min(drawn.Left, drawn.Right), Math.Min(drawn.Bottom, drawn.Top), Math.Max(drawn.Left, drawn.Right), Math.Max(drawn.Bottom, drawn.Top));
        var item = new AddedShape(page, bounds, kind, line ? drawn : default, null, stroke, width) { Added = Guid.NewGuid() };
        AddItem(item, new ItemEdit(), kind switch
        {
            CommentKind.Ellipse => "Add ellipse",
            CommentKind.Line => "Add line",
            CommentKind.Arrow => "Add arrow",
            _ => "Add rectangle",
        });
        return item;
    }

    /// <summary>Freehand strokes drawn into the page itself, as a pen, pencil or highlighter draws.</summary>
    public AddedShape AddInk(int page, IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, uint color, double width, double opacity)
    {
        var item = new AddedShape(page, Ink.Bounds(strokes, width), CommentKind.Ink, default, null, color, width)
        {
            Added = Guid.NewGuid(),
            Strokes = strokes,
            Opacity = opacity,
        };
        AddItem(item, new ItemEdit(), "Draw");
        return item;
    }

    /// <summary>Gives a line or added text new words (a line's own words again take the edit away).</summary>
    public void EditText(PageItem item, string text)
    {
        var words = text.ReplaceLineEndings("\n").TrimEnd();
        if (TextBreaks.HasBreak(words) && (item is TextLine || words.Contains(TextBreaks.Line)))
        {
            EditRuns(item, [new StyledRun(words, StyleOf(item))]); // Lines of their own: laid out, not one line of words.
            return;
        }

        Edit(item, e => e with { Text = words }, "Edit text");
    }

    /// <summary>Moves or stretches an item; steps with the same <paramref name="mergeKey"/> (one drag) undo as one.</summary>
    public void MoveItem(PageItem item, PdfRect bounds, object? mergeKey = null)
    {
        if (item is AddedShape { IsLine: true } line)
        {
            var (dx, dy) = (bounds.Left - BoundsOf(line).Left, bounds.Bottom - BoundsOf(line).Bottom);
            var e = EndsOf(line);
            MoveEnds(line, new PdfRect(e.Left + dx, e.Bottom + dy, e.Right + dx, e.Top + dy), "Move");
            return;
        }

        var now = BoundsOf(item);
        var resized = Math.Abs(bounds.Width - now.Width) > 0.01 || ((!Wraps(item) || !FitsHeight(SizingOf(item))) && Math.Abs(bounds.Height - now.Height) > 0.01);
        if (!resized && item.IsText && !FitsHeight(SizingOf(item)))
        {
            // Moved, not sized: the height it was given moves with it (its words may need more).
            var set = EditOf(item).Bounds ?? item.Bounds;
            var (dx, dy) = (bounds.Left - now.Left, bounds.Top - now.Top);
            bounds = new PdfRect(set.Left + dx, set.Bottom + dy, set.Right + dx, set.Top + dy);
        }

        Edit(item, e => e with { Bounds = bounds }, resized ? "Resize" : "Move", mergeKey);
    }

    /// <summary>Comments drawn one over another in their order: pictures, shapes and text boxes.</summary>
    public static bool IsLayered(Comment c) => !c.IsReply && (c.IsImage || c.IsShape || c.IsTextBox);

    /// <summary>Whether a picture, shape or text box comment can go further in front or behind.</summary>
    public bool CanArrange(Comment c, Arrange step) => ArrangedIndex(c, step) != null;

    /// <summary>
    /// Moves a picture, shape or text box comment in front of or behind the others on its page,
    /// as <see cref="ArrangeAsync"/> does for page content. Later in the list is in front.
    /// </summary>
    public void ArrangeComment(Comment c, Arrange step)
    {
        if (ArrangedIndex(c, step) is { } to)
        {
            Comments.Move(Comments.IndexOf(c), to);
        }
    }

    private int? ArrangedIndex(Comment c, Arrange step)
    {
        var from = Comments.IndexOf(c);
        if (from < 0 || !IsLayered(c))
        {
            return null;
        }

        var others = Comments.Select((o, i) => (Comment: o, Index: i))
            .Where(x => x.Index != from && x.Comment.PageIndex == c.PageIndex && IsLayered(x.Comment)).ToList();
        var r = c.Rect;
        bool Overlaps(Comment o) => o.Rect.Left < r.Right && o.Rect.Right > r.Left && o.Rect.Bottom < r.Top && o.Rect.Top > r.Bottom;
        var above = others.Where(x => x.Index > from).ToList();
        var below = others.Where(x => x.Index < from).ToList();
        return step switch
        {
            Arrange.Front when above.Count > 0 => above[^1].Index,
            Arrange.Forward when above.Count > 0 => (above.FirstOrDefault(x => Overlaps(x.Comment)) is { Comment: not null } over ? over : above[0]).Index,
            Arrange.Backward when below.Count > 0 => (below.LastOrDefault(x => Overlaps(x.Comment)) is { Comment: not null } under ? under : below[^1]).Index,
            Arrange.Back when below.Count > 0 => below[0].Index,
            _ => null,
        };
    }

    /// <summary>Added items start in front of the file's own content, in the order they were added.</summary>
    private const double AddedLayers = 1e6;

    /// <summary>Where an item is drawn among the others on its page; higher is in front.</summary>
    public double LayerOf(PageItem item) =>
        EditOf(item).Layer ?? (item.IsAdded ? AddedLayers + _added.IndexOf(item) : item.Container ?? (item.Objects.Count > 0 ? item.Objects.Min() : 0));

    /// <summary>
    /// Moves an item in front of or behind the others on its page. Forward and backward step past
    /// the next item that overlaps it (the next one at all if none does); front and back go past
    /// every item. Returns false when it is already there.
    /// </summary>
    public async Task<bool> ArrangeAsync(PageItem item, Arrange step)
    {
        // Inside reusable content, it is drawn where that is: it can't go in front of or behind other things alone.
        if (item.Container != null || ArrangedLayer(await PageItemsAsync(item.PageIndex), item, step) is not { } layer)
        {
            return false;
        }

        Edit(item, e => e with { Layer = layer }, step switch
        {
            Arrange.Front => "Bring to front",
            Arrange.Forward => "Bring forward",
            Arrange.Backward => "Send backward",
            _ => "Send to back",
        });
        return true;
    }

    /// <summary>Whether <see cref="ArrangeAsync"/> would move the item (true while the page's items are still being read).</summary>
    public bool CanArrange(PageItem item, Arrange step) => item.Container == null &&
        (!_items.TryGetValue(item.PageIndex, out var read) || !read.IsCompletedSuccessfully || ArrangedLayer(read.Result, item, step) != null);

    private double? ArrangedLayer(List<PageItem> fileItems, PageItem item, Arrange step)
    {
        var page = item.PageIndex;
        var others = fileItems.Concat(AddedOn(page))
            .Where(i => !ReferenceEquals(i, item) && !EditOf(i).Deleted)
            .Select(i => (Item: i, Key: LayerOf(i)))
            .OrderBy(x => x.Key)
            .ToList();
        var mine = LayerOf(item);
        var bounds = BoundsOf(item);
        bool Overlaps(PageItem i) => BoundsOf(i) is var b && b.Left < bounds.Right && bounds.Left < b.Right && b.Bottom < bounds.Top && bounds.Bottom < b.Top;
        double? key = null;
        switch (step)
        {
            case Arrange.Front when others.Any(o => o.Key >= mine):
                key = others[^1].Key + 1;
                break;
            case Arrange.Back when others.Any(o => o.Key <= mine):
                key = others[0].Key - 0.5;
                break;
            case Arrange.Forward:
                var above = others.Where(o => o.Key > mine).ToList();
                if ((above.FirstOrDefault(o => Overlaps(o.Item)) is { Item: not null } next ? next : above.FirstOrDefault()) is { Item: not null } passed)
                {
                    var after = others.FirstOrDefault(o => o.Key > passed.Key);
                    key = after.Item != null ? (passed.Key + after.Key) / 2 : passed.Key + 1;
                }

                break;
            case Arrange.Backward:
                var below = others.Where(o => o.Key < mine).Reverse().ToList();
                if ((below.FirstOrDefault(o => Overlaps(o.Item)) is { Item: not null } prev ? prev : below.FirstOrDefault()) is { Item: not null } under)
                {
                    var before = others.LastOrDefault(o => o.Key < under.Key);
                    key = before.Item != null ? (under.Key + before.Key) / 2 : under.Key - 0.5;
                }

                break;
        }

        return key;
    }

    /// <summary>Puts an added line's ends somewhere new.</summary>
    public void MoveEnds(AddedShape line, PdfRect ends, string description = "Move end") =>
        Edit(line, e => e with { Ends = ends }, description);

    /// <summary>Mirrors an item across its middle: left to right, or upside down.</summary>
    public void Flip(PageItem item, bool across)
    {
        if (item is AddedShape { IsLine: true } line)
        {
            var b = BoundsOf(line);
            var (cx, cy) = ((b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2);
            var e = EndsOf(line);
            MoveEnds(line, across
                ? new PdfRect(2 * cx - e.Left, e.Bottom, 2 * cx - e.Right, e.Top)
                : new PdfRect(e.Left, 2 * cy - e.Bottom, e.Right, 2 * cy - e.Top), "Flip");
            return;
        }

        Edit(item, e => across ? e with { FlipX = !e.FlipX } : e with { FlipY = !e.FlipY }, "Flip");
    }

    public void DeleteItem(PageItem item) => Edit(item, e => e with { Deleted = true }, "Delete");

    /// <summary>The edits and additions as PDFium makes them.</summary>
    private IReadOnlyList<PageObjectEdit> ObjectEdits() =>
        [.. _edits.Where(pair => !pair.Key.IsAdded).Select(pair => ObjectEdit(pair.Key, pair.Value)), .. _added.Select(a => ObjectEdit(a, EditOf(a))), .. _stamps];

    private PageObjectEdit ObjectEdit(PageItem item, ItemEdit edit)
    {
        var result = new PageObjectEdit(item.PageIndex, item.Objects)
        {
            Remove = edit.Deleted, Layer = edit.Layer ?? (item.IsAdded ? LayerOf(item) : null), Container = item.Container,
        };
        if (edit.Deleted)
        {
            return result;
        }

        if (item is TextLine line)
        {
            var (dx, dy) = edit.Bounds is { } moved ? (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom) : (0, 0);
            var style = StyleOf(line);
            if (edit.Runs != null || edit.Paragraphs != null || edit.Sizing != null || edit.VAlign != null)
            {
                var (texts, lines) = RichTexts(line);
                return result with { Replace = true, Texts = texts, Paths = lines };
            }

            return edit.Redraws
                ? result with { Replace = true, Texts = [new NewText(TextOf(line), style.StandardFont, style.Size, line.X + dx, line.Y + dy, style.Color) { FontOf = OwnFontOf(line)?.Objects[0], Angle = line.Angle }] }
                : result with { Transform = ObjectMatrix.Translate(dx, dy), Fill = edit.Color };
        }

        if (item is TextParagraph para)
        {
            var box = edit.Bounds ?? para.Bounds;
            var (dx, dy) = (box.Left - para.Bounds.Left, box.Top - para.Bounds.Top);
            if (!Rewraps(para))
            {
                return result with { Transform = ObjectMatrix.Translate(dx, dy), Fill = edit.Color };
            }

            var style = StyleOf(para);
            var piece = Guid.NewGuid().ToString("N")[..12];
            var step = LineStepOf(para);
            var first = FirstBaselineAt(para, box);
            var x = para.First.X + dx;
            if (Formatted(para))
            {
                var (texts, lines) = RichTexts(para, box);
                return result with { Replace = true, Texts = texts, Paths = lines };
            }

            return result with
            {
                Replace = true,
                Texts = [.. LinesOf(para, box).Select((text, i) => new NewText(text, style.StandardFont, style.Size, x, first - i * step, style.Color) { FontOf = OwnFontOf(para)?.Objects[0], Group = piece })],
            };
        }

        if (item is AddedText added)
        {
            var (texts, lines) = RichTexts(added);
            return result with { Replace = true, Texts = texts, Paths = lines };
        }

        var to = edit.Bounds ?? item.Bounds;
        if (edit.Picture is { } picture)
        {
            var at = edit.PictureAt ?? item.Bounds;
            var unit = new ObjectMatrix(at.Width, 0, 0, at.Height, at.Left, at.Bottom);
            return result with { Replace = true, Picture = NewPicture(picture, unit.Then(Placement(at, to, edit.Turns, edit.FlipX, edit.FlipY))) };
        }

        if (item is AddedShape shape)
        {
            // Lines are drawn from their ends; boxes and ellipses are fitted to their place.
            var m = shape.IsLine ? ObjectMatrix.Identity : Placement(shape.Bounds, to, edit.Turns, edit.FlipX, edit.FlipY);
            return result with { Replace = true, Paths = ShapePaths(shape, edit, m) };
        }

        return result with
        {
            Transform = Placement(item.Bounds, to, edit.Turns, edit.FlipX, edit.FlipY),
            Fill = item is PageGraphic { Fill: not null } && !edit.NoFill ? edit.Color : null,
            NoFill = item is PageGraphic { Fill: not null, Stroke: not null } && edit.NoFill,
            Stroke = item is PageGraphic { Stroke: not null } ? edit.Stroke : null,
            StrokeWidth = item is PageGraphic { Stroke: not null } ? edit.StrokeWidth : null,
            Dash = item is PageGraphic { Stroke: not null } g && edit.Dash is { } d ? LineDashes.Pattern(d, edit.StrokeWidth ?? g.StrokeWidth) : null,
        };
    }

    /// <summary>An added shape's outline (and arrowhead), placed by <paramref name="m"/>.</summary>
    private static List<NewPath> ShapePaths(AddedShape shape, ItemEdit edit, ObjectMatrix m)
    {
        (double X, double Y) P(double x, double y) => (m.A * x + m.C * y + m.E, m.B * x + m.D * y + m.F);
        PathSegment Seg(SegmentKind kind, double x, double y)
        {
            var (px, py) = P(x, y);
            return new PathSegment(kind, px, py);
        }

        var fill = edit.NoFill ? null : edit.Color ?? shape.Fill;
        var stroke = edit.Stroke ?? shape.Stroke;
        var width = edit.StrokeWidth ?? shape.StrokeWidth;
        var dash = LineDashes.Pattern(edit.Dash ?? LineDash.Solid, width);
        if (shape.Kind == CommentKind.Ink)
        {
            // Each stroke smoothed into curves; moved and resized with the placement.
            return [.. shape.Strokes.Select(points =>
            {
                var path = Ink.Smooth(points);
                var segments = new List<PathSegment> { Seg(SegmentKind.Move, path.Start.X, path.Start.Y) };
                foreach (var (c1, c2, end) in path.Curves)
                {
                    var (p1x, p1y) = P(c1.X, c1.Y);
                    var (p2x, p2y) = P(c2.X, c2.Y);
                    var (px, py) = P(end.X, end.Y);
                    segments.Add(new PathSegment(SegmentKind.Curve, px, py, p1x, p1y, p2x, p2y));
                }

                return new NewPath(segments, null, stroke, width) { Round = true, Opacity = shape.Opacity, Multiply = shape.Opacity < 0.6 };
            })];
        }

        if (shape.IsLine)
        {
            var e = edit.Ends ?? shape.Ends;
            var paths = new List<NewPath> { new([Seg(SegmentKind.Move, e.Left, e.Bottom), Seg(SegmentKind.Line, e.Right, e.Top)], null, stroke, width) { Dash = dash } };
            if (shape.Kind == CommentKind.Arrow && CommentWriter.ArrowHead(e, width) is { } head)
            {
                paths.Add(new([Seg(SegmentKind.Move, head.A.X, head.A.Y), Seg(SegmentKind.Line, e.Right, e.Top), Seg(SegmentKind.Line, head.B.X, head.B.Y)], null, stroke, width));
            }

            return paths;
        }

        // Inset by half the line, so the outline's outer edge is the shape's box.
        var inset = stroke != null ? width / 2 : 0;
        var r = shape.Bounds;
        var (l, bt, rt, t) = (r.Left + inset, r.Bottom + inset, r.Right - inset, r.Top - inset);
        if (shape.Kind == CommentKind.Ellipse)
        {
            const double K = 0.5523;
            var (cx, cy, rx, ry) = ((l + rt) / 2, (bt + t) / 2, (rt - l) / 2, (t - bt) / 2);
            PathSegment Curve(double x1, double y1, double x2, double y2, double x, double y)
            {
                var (p1x, p1y) = P(x1, y1);
                var (p2x, p2y) = P(x2, y2);
                var (px, py) = P(x, y);
                return new PathSegment(SegmentKind.Curve, px, py, p1x, p1y, p2x, p2y);
            }

            return [new([
                Seg(SegmentKind.Move, cx + rx, cy),
                Curve(cx + rx, cy + K * ry, cx + K * rx, cy + ry, cx, cy + ry),
                Curve(cx - K * rx, cy + ry, cx - rx, cy + K * ry, cx - rx, cy),
                Curve(cx - rx, cy - K * ry, cx - K * rx, cy - ry, cx, cy - ry),
                Curve(cx + K * rx, cy - ry, cx + rx, cy - K * ry, cx + rx, cy),
                new PathSegment(SegmentKind.Close, 0, 0)], fill, stroke, width) { Dash = dash }];
        }

        return [new([
            Seg(SegmentKind.Move, l, bt), Seg(SegmentKind.Line, rt, bt), Seg(SegmentKind.Line, rt, t), Seg(SegmentKind.Line, l, t),
            new PathSegment(SegmentKind.Close, 0, 0)], fill, stroke, width) { Dash = dash }];
    }

    /// <summary>
    /// Takes what is drawn in <paramref name="from"/> to <paramref name="to"/>: mirrored and
    /// turned about its middle, then stretched to fit.
    /// </summary>
    public static ObjectMatrix Placement(PdfRect from, PdfRect to, int turns, bool flipX, bool flipY)
    {
        if (turns % 4 == 0 && !flipX && !flipY)
        {
            return ObjectMatrix.Fit(from, to);
        }

        var (w, h) = turns % 2 == 0 ? (from.Width, from.Height) : (from.Height, from.Width);
        return ObjectMatrix.Translate(-(from.Left + from.Right) / 2, -(from.Bottom + from.Top) / 2)
            .Then(ObjectMatrix.Scale(flipX ? -1 : 1, flipY ? -1 : 1))
            .Then(ObjectMatrix.Turn(turns))
            .Then(ObjectMatrix.Scale(w > 0.01 ? to.Width / w : 1, h > 0.01 ? to.Height / h : 1))
            .Then(ObjectMatrix.Translate((to.Left + to.Right) / 2, (to.Bottom + to.Top) / 2));
    }

    private static NewPicture NewPicture(ImageData image, ObjectMatrix matrix)
    {
        if (image.Jpeg != null)
        {
            return new NewPicture(image.Width, image.Height, image.Jpeg, null, matrix);
        }

        var rgba = image.Rgba!;
        var bgra = new byte[rgba.Length];
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (rgba[i + 2], rgba[i + 1], rgba[i], rgba[i + 3]);
        }

        return new NewPicture(image.Width, image.Height, null, bgra, matrix);
    }

    /// <summary>Turns a picture or graphic a quarter turn (anticlockwise for positive), keeping its middle.</summary>
    public void Turn(PageItem item, int turns)
    {
        var b = BoundsOf(item);
        var (cx, cy) = ((b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2);
        if (item is AddedShape { IsLine: true } line)
        {
            var e = EndsOf(line);
            var k = turns > 0 ? 1 : -1;
            (double X, double Y) Rotate(double x, double y) => (cx - k * (y - cy), cy + k * (x - cx));
            var (sx, sy) = Rotate(e.Left, e.Bottom);
            var (ex, ey) = Rotate(e.Right, e.Top);
            MoveEnds(line, new PdfRect(sx, sy, ex, ey), "Rotate");
            return;
        }

        var turned = turns % 2 == 0 ? b : new PdfRect(cx - b.Height / 2, cy - b.Width / 2, cx + b.Height / 2, cy + b.Width / 2);
        Edit(item, e => e with { Turns = ((e.Turns + turns) % 4 + 4) % 4, Bounds = turned }, "Rotate");
    }

    /// <summary>Puts a different picture in a picture's place, as large as fits with its own proportions.</summary>
    public void ReplacePicture(PagePicture item, ImageData image)
    {
        var b = BoundsOf(item);
        var k = Math.Min(b.Width / image.Width, b.Height / image.Height);
        var (w, h) = (image.Width * k, image.Height * k);
        var (cx, cy) = ((b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2);
        var at = new PdfRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2);
        Edit(item, e => e with { Picture = image, PictureAt = at, Turns = 0, FlipX = false, FlipY = false, Bounds = at }, "Replace picture");
    }

    /// <summary>Redraws the pages from the file with the edits made.</summary>
    internal async Task ShowContentAsync()
    {
        var version = ++ContentVersion;
        await Pdfium.ReloadAsync(_source.Bytes, ObjectEdits());
        if (version == ContentVersion)
        {
            ShownVersion = version;
            ContentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>After a save the changes are part of the file: the items are read again from it.</summary>
    private async Task ForgetContentChangesAsync(byte[] saved)
    {
        _edits.Clear();
        _added.Clear();
        _stamps = [];
        _items.Clear();
        Undo.Clear();
        await Pdfium.ReloadAsync(saved, []);
        ShownVersion = ++ContentVersion;
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }
}
