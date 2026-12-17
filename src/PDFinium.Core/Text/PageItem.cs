using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.Core.Text;

/// <summary>
/// Something drawn on a page that can be picked and changed: a line of text, a picture, or a
/// drawn line, box or fill. <see cref="Objects"/> are the page objects it is made of, by their
/// index on the page in the file as it was opened or last saved.
/// </summary>
public abstract record PageItem(int PageIndex, IReadOnlyList<int> Objects, PdfRect Bounds)
{
    /// <summary>Set on content added in PDFinium (not yet saved), so each one is its own item.</summary>
    public Guid Added { get; init; }

    public bool IsAdded => Added != Guid.Empty;

    /// <summary>
    /// The page's form object (reusable content) it is drawn inside, by the form's index on the
    /// page; its <see cref="Objects"/> are then indexes inside that form. Null at the top level.
    /// </summary>
    public int? Container { get; init; }

    /// <summary>Text the Edit tool types into: a line of the file's text, or text added to the page.</summary>
    public bool IsText => this is TextLine or AddedText or TextParagraph;

    /// <summary>Pictures and graphics can be stretched; text only moves.</summary>
    public virtual bool CanResize => true;

    /// <summary>
    /// The items a page has: its lines of text, then its pictures and graphics. Graphics as big
    /// as the page (backgrounds, borders) are left out, so clicking a page doesn't pick them.
    /// </summary>
    public static List<PageItem> Read(int pageIndex, PageObjects objects, double pageWidth, double pageHeight)
    {
        // Text PDFinium wrote, with how to make it again: read back as it was typed.
        var written = new List<PageItem>();
        var drawnWith = new HashSet<int>();
        var sources = objects.Text.Where(r => r is { Group: not null, Source: not null }).GroupBy(r => r.Group!).ToDictionary(g => g.Key, g => g.First().Source!);
        var fileText = new List<TextRun>();
        foreach (var group in objects.Text.GroupBy(r => r.Group != null && sources.ContainsKey(r.Group) ? r.Group : null))
        {
            if (group.Key == null)
            {
                fileText.AddRange(group);
            }
            else if (TextSource.Parse(sources[group.Key]) is { } source)
            {
                var pieces = TextLine.Group(pageIndex, [.. group]);

                // Lines PDFinium drew with its words (underlines, strikethroughs) belong to them.
                var lines = group.First().Container == null ? objects.Shapes.Where(s => s.Group == group.Key).Select(s => s.Index).ToList() : [];
                drawnWith.UnionWith(lines);
                written.Add(new AddedText(pageIndex, source.Box, [.. group.Select(r => r.Index), .. lines])
                {
                    Source = source,
                    Sizing = source.Sizing,
                    VAlign = source.VAlign,
                    LineFactor = source.LineFactor,
                    Fonts = [.. pieces.SelectMany(p => p.Spans)],
                    Container = group.First().Container,
                });
            }
            else
            {
                fileText.AddRange(group);
            }
        }

        var items = TextParagraph.Gather(TextLine.Group(pageIndex, [.. objects.Text.Where(fileText.Contains)]));
        items.AddRange(written);
        foreach (var shape in objects.Shapes.Where(s => !drawnWith.Contains(s.Index)))
        {
            if (shape.IsPicture)
            {
                items.Add(new PagePicture(pageIndex, [shape.Index], shape.Bounds));
            }
            else if (shape.Bounds.Width < 0.95 * pageWidth || shape.Bounds.Height < 0.95 * pageHeight)
            {
                items.Add(new PageGraphic(pageIndex, [shape.Index], shape.Bounds, shape.Fill, shape.Stroke, shape.StrokeWidth));
            }
        }

        return items;
    }
}

/// <summary>A picture placed on the page.</summary>
public sealed record PagePicture(int PageIndex, IReadOnlyList<int> Objects, PdfRect Bounds) : PageItem(PageIndex, Objects, Bounds);

/// <summary>A drawn path: a line, a box, a fill, a curve.</summary>
public record PageGraphic(int PageIndex, IReadOnlyList<int> Objects, PdfRect Bounds, uint? Fill, uint? Stroke, double StrokeWidth)
    : PageItem(PageIndex, Objects, Bounds);

/// <summary>
/// Text added to the page: its words wrap to the width of <see cref="PageItem.Bounds"/> under
/// its top edge; its height follows from the words. Text PDFinium wrote earlier reads back as
/// added text too, its pieces in <paramref name="Written"/>.
/// </summary>
public sealed record AddedText(int PageIndex, PdfRect Bounds, IReadOnlyList<int>? Written = null) : PageItem(PageIndex, Written ?? [], Bounds)
{
    /// <summary>Text PDFinium wrote: its words, looks and paragraphs as they were typed.</summary>
    public TextSource? Source { get; init; }

    /// <summary>The distance between its baselines, for single spacing, in sizes of its words.</summary>
    public double LineFactor { get; init; } = 1.15;

    /// <summary>The file's fonts its words were written in, which can draw them again.</summary>
    public IReadOnlyList<LineSpan> Fonts { get; init; } = [];

    /// <summary>How its box is sized: text added to the page wraps in a set width unless made otherwise.</summary>
    public TextSizing Sizing { get; init; } = TextSizing.AutoHeight;

    /// <summary>Where its words sit in a box with a set height and room to spare.</summary>
    public TextVAlign VAlign { get; init; }
}

/// <summary>How the letters of text break: Enter starts a paragraph, Shift+Enter a line within one, as in Word.</summary>
public static class TextBreaks
{
    public const char Paragraph = '\n';

    public const char Line = '\u2028';

    public static bool IsBreak(char c) => c is Paragraph or Line;

    public static bool HasBreak(string text) => text.Contains(Paragraph) || text.Contains(Line);

    /// <summary>How many paragraphs words make.</summary>
    public static int Paragraphs(string text) => text.Count(c => c == Paragraph) + 1;

    /// <summary>The paragraph a letter is in.</summary>
    public static int ParagraphAt(string text, int at)
    {
        var count = 0;
        for (var i = 0; i < Math.Min(at, text.Length); i++)
        {
            if (text[i] == Paragraph)
            {
                count++;
            }
        }

        return count;
    }
}

/// <summary>How a paragraph's lines sit across its width.</summary>
public enum ParagraphAlign
{
    Left,
    Center,
    Right,
    Justify,
}

/// <summary>
/// How a paragraph is set, as in Word's Paragraph settings: its alignment, its line spacing (a
/// multiple of the words' size, or an exact distance in points; neither keeps the text's own),
/// the space before and after it, and its indents in points (a negative first line hangs).
/// </summary>
public sealed record ParagraphStyle
{
    public static readonly ParagraphStyle Default = new();

    public ParagraphAlign Align { get; init; }

    /// <summary>Line spacing as a multiple of single spacing (1 single, 1.5, 2 double); null keeps the text's own.</summary>
    public double? Spacing { get; init; }

    /// <summary>Line spacing as an exact distance between baselines, in points; set, it wins over <see cref="Spacing"/>.</summary>
    public double? Exactly { get; init; }

    public double Before { get; init; }

    public double After { get; init; }

    public double LeftIndent { get; init; }

    public double RightIndent { get; init; }

    public double FirstIndent { get; init; }
}

/// <summary>
/// A rectangle, ellipse, line or arrow added to the page. Lines and arrows run from
/// (Ends.Left, Ends.Bottom) to (Ends.Right, Ends.Top).
/// </summary>
public sealed record AddedShape(int PageIndex, PdfRect Bounds, Annotations.CommentKind Kind, PdfRect Ends, uint? Fill, uint? Stroke, double StrokeWidth)
    : PageGraphic(PageIndex, [], Bounds, Fill, Stroke, StrokeWidth)
{
    public bool IsLine => Kind is Annotations.CommentKind.Line or Annotations.CommentKind.Arrow;

    /// <summary>Freehand ink: the strokes as drawn, in <see cref="PageItem.Bounds"/>.</summary>
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes { get; init; } = [];

    /// <summary>Freehand ink: how solid it is (a highlighter is see-through and darkens what is under it).</summary>
    public double Opacity { get; init; } = 1;
}

/// <summary>Words drawn in one style: a piece of rich text.</summary>
public sealed record StyledRun(string Text, TextStyle Style);

/// <summary>
/// A stretch of a line's (or paragraph's) words drawn in one of the file's fonts and one look:
/// from letter <paramref name="Start"/>, <paramref name="Length"/> letters long. The spans of a
/// line follow on from each other and cover all its words.
/// </summary>
/// <param name="Object">One of its text objects, whose font can draw new words in it.</param>
public sealed record LineSpan(int Start, int Length, TextStyle Style, string OwnFont, IReadOnlyDictionary<char, double> Advances, int Object)
{
    /// <summary>Whether its font has every letter of <paramref name="text"/>.</summary>
    public bool Has(string text) => Advances.Count > 0 && text.All(c => c == '\n' || Advances.ContainsKey(c));
}

/// <summary>
/// How text is drawn: font, size, weight, slant and colour, and its character spacing as in
/// Word's Font settings: points added after each letter, and after each space.
/// </summary>
public sealed record TextStyle(FieldFont Family, double Size, bool Bold, bool Italic, uint Color)
{
    public string StandardFont => TextLine.FontName(Family, Bold, Italic);

    public double LetterSpacing { get; init; }

    public double WordSpacing { get; init; }

    /// <summary>Spaced out (or in): its letters can't be written as one piece of words.</summary>
    public bool Spaced => LetterSpacing != 0 || WordSpacing != 0;

    /// <summary>A line drawn under the words.</summary>
    public bool Underline { get; init; }

    /// <summary>A line drawn through the words.</summary>
    public bool Strike { get; init; }

    /// <summary>Raised and smaller (superscript), or lowered and smaller (subscript).</summary>
    public TextScript Script { get; init; }

    /// <summary>More than a font, size, weight, slant and colour: kept piece by piece, never as one plain look.</summary>
    public bool Rich => Spaced || Underline || Strike || Script != TextScript.None;

    /// <summary>The size the letters are drawn at: superscript and subscript are two thirds of the size.</summary>
    public double DrawnSize => Script == TextScript.None ? Size : Size * 0.65;

    /// <summary>How far above the baseline the letters sit: up for superscript, down for subscript.</summary>
    public double Rise => Script switch
    {
        TextScript.Super => Size * 0.35,
        TextScript.Sub => -Size * 0.14,
        _ => 0,
    };

    /// <summary>The lines drawn with the words, as Word draws them: each one's height above the letters' baseline and its thickness.</summary>
    public IEnumerable<(double Rise, double Thickness)> Lines()
    {
        var thickness = Math.Max(0.4, DrawnSize * (Bold ? 0.07 : 0.05));
        if (Underline)
        {
            yield return (-DrawnSize * 0.12, thickness);
        }

        if (Strike)
        {
            yield return (DrawnSize * 0.27, thickness);
        }
    }
}

/// <summary>Letters raised or lowered, as Word's superscript and subscript.</summary>
public enum TextScript
{
    None,
    Super,
    Sub,
}

/// <summary>
/// How text's box is sized, its width and height each on its own: fitting the words, or a size
/// of its own. A set width is one the words wrap in; a set height is kept, the box taller only
/// if the words need more room.
/// </summary>
public enum TextSizing
{
    /// <summary>Width and height both fit the words: it never wraps.</summary>
    AutoWidth,

    /// <summary>A set width the words wrap in; the height fits them.</summary>
    AutoHeight,

    /// <summary>A set width and a set height.</summary>
    Fixed,

    /// <summary>The width fits the words (it never wraps); a set height.</summary>
    FixedHeight,
}

/// <summary>
/// Where words sit in a box with a set height and room to spare. When they need more room than
/// that, the box grows away from this edge: down from the top, both ways from the middle, up
/// from the bottom.
/// </summary>
public enum TextVAlign
{
    Top,
    Middle,
    Bottom,
}

/// <summary>
/// How an item has been changed since the file was opened or saved. Unset parts are as they were.
/// </summary>
public sealed record ItemEdit
{
    /// <summary>New words for a line of text.</summary>
    public string? Text { get; init; }

    /// <summary>
    /// Text in more than one style: its words piece by piece, each with its own font, size,
    /// weight, slant and colour. <see cref="Text"/> then holds all its words together.
    /// </summary>
    public IReadOnlyList<StyledRun>? Runs { get; init; }

    /// <summary>How each paragraph of its words is set (see <see cref="TextBreaks"/>), first to last; null leaves them as they are.</summary>
    public IReadOnlyList<ParagraphStyle>? Paragraphs { get; init; }

    /// <summary>
    /// Where the item is now. Pictures and graphics fill it; text keeps its size and moves by
    /// the change in its bottom-left corner.
    /// </summary>
    public PdfRect? Bounds { get; init; }

    public bool Deleted { get; init; }

    /// <summary>Text: its colour. Graphics: their fill.</summary>
    public uint? Color { get; init; }

    /// <summary>Text: font size in points.</summary>
    public double? Size { get; init; }

    public FieldFont? Family { get; init; }

    public bool? Bold { get; init; }

    public bool? Italic { get; init; }

    /// <summary>Graphics: their line colour and thickness.</summary>
    public uint? Stroke { get; init; }

    public double? StrokeWidth { get; init; }

    /// <summary>Pictures and graphics: quarter turns anticlockwise, and mirroring.</summary>
    public int Turns { get; init; }

    public bool FlipX { get; init; }

    public bool FlipY { get; init; }

    /// <summary>Pictures: a different picture in their place, first drawn filling <see cref="PictureAt"/>.</summary>
    public Annotations.ImageData? Picture { get; init; }

    public PdfRect? PictureAt { get; init; }

    /// <summary>
    /// Where the item is drawn among the others on its page: a key compared with the other items'
    /// keys (an item of the file's own is keyed by its first object's index). Higher is in front.
    /// </summary>
    public double? Layer { get; init; }

    /// <summary>Added lines and arrows: where their two ends are now.</summary>
    public PdfRect? Ends { get; init; }

    /// <summary>Graphics: their fill taken away (a new fill colour puts one back).</summary>
    public bool NoFill { get; init; }

    /// <summary>Graphics: their line solid, dashed or dotted; null leaves it as it is.</summary>
    public LineDash? Dash { get; init; }

    /// <summary>Text: how its box is sized; null leaves it as it was.</summary>
    public TextSizing? Sizing { get; init; }

    /// <summary>Text: where its words sit in a box with a set height; null leaves it as it was.</summary>
    public TextVAlign? VAlign { get; init; }

    /// <summary>Text drawn again in a standard font (rather than kept and moved or recoloured).</summary>
    public bool Redraws => Text != null || Runs != null || Paragraphs != null || Size != null || Family != null || Bold != null || Italic != null || Sizing != null || VAlign != null;

    public bool IsEmpty => this == new ItemEdit();
}

/// <summary>
/// A line of text on a page that can be edited as one: neighbouring text objects on the same
/// baseline in the same font, size and colour.
/// </summary>
/// <param name="Objects">The text objects it is made of, by their index on the page.</param>
/// <param name="X">Where its baseline starts.</param>
/// <param name="Family">The standard font closest to its own: Helvetica, Times or Courier.</param>
public sealed record TextLine(
    int PageIndex, IReadOnlyList<int> Objects, string Text, PdfRect Bounds, double X, double Y, double Size,
    FieldFont Family, bool Bold, bool Italic, uint Color) : PageItem(PageIndex, Objects, Bounds)
{
    public override bool CanResize => false;

    /// <summary>The name of the file's own font it is drawn in.</summary>
    public string OwnFont { get; init; } = "";

    /// <summary>
    /// How far each character advances in that font at size 1: the characters drawn in it on this
    /// page, so the font is known to have them (an embedded font often has no others).
    /// </summary>
    public IReadOnlyDictionary<char, double> Advances { get; init; } = new Dictionary<char, double>();

    /// <summary>Whether its own font has every character of <paramref name="text"/>.</summary>
    public bool FontHas(string text) => Advances.Count > 0 && text.All(c => c == '\n' || Advances.ContainsKey(c));

    /// <summary>Its baseline's direction, in degrees anticlockwise: 0 for upright text.</summary>
    public double Angle { get; init; }

    /// <summary>Its words by the look they are drawn in: one span when it is all in one.</summary>
    public IReadOnlyList<LineSpan> Spans { get; init; } = [];

    /// <summary>The piece of text PDFinium wrote it as part of, if it did (see <see cref="TextRun.Group"/>).</summary>
    public string? PieceOf { get; init; }

    /// <summary>The width of <paramref name="text"/> in its own font at <paramref name="size"/>.</summary>
    public double MeasureOwn(string text, double size) => text.Sum(c => Advances.GetValueOrDefault(c)) * size;

    /// <summary>The standard PDF font the edited words are drawn in.</summary>
    public string StandardFont => FontName(Family, Bold, Italic);

    /// <summary>The standard PDF font for a family, weight and slant.</summary>
    public static string FontName(FieldFont family, bool bold, bool italic) => (family, bold, italic) switch
    {
        (FieldFont.Times, false, false) => "Times-Roman",
        (FieldFont.Times, true, false) => "Times-Bold",
        (FieldFont.Times, false, true) => "Times-Italic",
        (FieldFont.Times, true, true) => "Times-BoldItalic",
        (FieldFont.Courier, false, false) => "Courier",
        (FieldFont.Courier, true, false) => "Courier-Bold",
        (FieldFont.Courier, false, true) => "Courier-Oblique",
        (FieldFont.Courier, true, true) => "Courier-BoldOblique",
        (_, false, false) => "Helvetica",
        (_, true, false) => "Helvetica-Bold",
        (_, false, true) => "Helvetica-Oblique",
        _ => "Helvetica-BoldOblique",
    };

    /// <summary>
    /// The page's editable lines: upright, filled text, grouped in drawing order. A run joins the
    /// line before it when it sits on the same baseline just to its right in the same font, size
    /// and colour; a space goes between them when the gap looks like one.
    /// </summary>
    public static List<TextLine> Group(int pageIndex, IReadOnlyList<TextRun> runs)
    {
        // Every character drawn in each font on the page, with how far it advances.
        var advances = new Dictionary<string, Dictionary<char, double>>();
        foreach (var run in runs)
        {
            if (!advances.TryGetValue(run.FontName, out var known))
            {
                advances[run.FontName] = known = [];
            }

            foreach (var (c, width) in run.Advances)
            {
                known.TryAdd(c, width);
            }
        }

        TextLine Line(List<TextRun> current) =>
            Make(pageIndex, current, advances) with
            {
                OwnFont = current[0].FontName, Advances = advances[current[0].FontName], Angle = current[0].Angle, Container = current[0].Container, PieceOf = current[0].Group,
            };

        var lines = new List<TextLine>();
        List<TextRun> current = [];
        foreach (var run in runs.Where(r => (r.Upright || r.Turned) && r.RenderMode == 0 && r.Size > 0.5 && r.Text.Trim().Length > 0))
        {
            if (current.Count > 0 && !Continues(current[^1], run))
            {
                lines.Add(Line(current));
                current = [];
            }

            current.Add(run);
        }

        if (current.Count > 0)
        {
            lines.Add(Line(current));
        }

        return lines;
    }

    private static bool Continues(TextRun last, TextRun next)
    {
        if (next.Container != last.Container)
        {
            return false;
        }

        var sameLook = next.FontName == last.FontName && next.Color == last.Color && Math.Abs(next.Size - last.Size) < 0.05 * last.Size;
        if (!sameLook)
        {
            // Words in another look on the same baseline, right after: one line in more than one
            // style (a bold word in a sentence). Pieces PDFinium wrote as one always join.
            var size = Math.Max(last.Size, next.Size);
            var together = last.Group != null && last.Group == next.Group;
            return last.Upright && next.Upright && Math.Abs(next.Y - last.Y) < 0.2 * Math.Min(last.Size, next.Size)
                && next.Bounds.Left >= last.Bounds.Left - 0.5
                && next.Bounds.Left - last.Bounds.Right < (together ? 1.5 : 0.5) * size;
        }

        if (last.Upright && next.Upright)
        {
            return Math.Abs(next.Y - last.Y) < 0.2 * last.Size
                && next.Bounds.Left >= last.Bounds.Left
                && next.Bounds.Left - last.Bounds.Right < 1.5 * last.Size;
        }

        // Turned text: along and across its own baseline.
        if (!last.Turned || !next.Turned || Math.Abs(next.Angle - last.Angle) > 0.5)
        {
            return false;
        }

        var (along, across) = Along(last, next);
        return Math.Abs(across) < 0.2 * last.Size && along >= 0 && along - Advance(last) < 1.5 * last.Size;
    }

    /// <summary>Where <paramref name="next"/> starts, along and across <paramref name="last"/>'s baseline.</summary>
    private static (double Along, double Across) Along(TextRun last, TextRun next)
    {
        var a = last.Angle * Math.PI / 180;
        var (dx, dy) = (next.X - last.X, next.Y - last.Y);
        return (dx * Math.Cos(a) + dy * Math.Sin(a), -dx * Math.Sin(a) + dy * Math.Cos(a));
    }

    /// <summary>How far a run's words reach along its baseline.</summary>
    private static double Advance(TextRun run) => run.Text.Sum(c => run.Advances.GetValueOrDefault(c)) * run.Size;

    /// <summary>The space between two runs on one line.</summary>
    private static double Gap(TextRun before, TextRun after) =>
        before.Upright ? after.Bounds.Left - before.Bounds.Right : Along(before, after).Along - Advance(before);

    /// <summary>The standard look closest to how a run is drawn: its font's family, weight and slant, its size and colour.</summary>
    public static TextStyle LookOf(TextRun run)
    {
        var lower = run.FontName.ToLowerInvariant();

        // PDF font flags: 1 fixed pitch, 2 serif, 64 italic.
        var family = lower.Contains("courier") || lower.Contains("mono") || lower.Contains("consola") || (run.FontFlags & 1) != 0 ? FieldFont.Courier
            : lower.Contains("times") || lower.Contains("serif") && !lower.Contains("sans") || lower.Contains("georgia") || lower.Contains("garamond")
              || lower.Contains("cambria") || lower.Contains("book") || ((run.FontFlags & 2) != 0 && !lower.Contains("sans")) ? FieldFont.Times
            : FieldFont.Helvetica;
        var bold = run.FontWeight >= 600 || lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") || lower.Contains("semibold");
        var italic = run.ItalicAngle != 0 || (run.FontFlags & 64) != 0 || lower.Contains("italic") || lower.Contains("oblique");
        return new TextStyle(family, run.Size, bold, italic, run.Color);
    }

    private static TextLine Make(int pageIndex, List<TextRun> runs, Dictionary<string, Dictionary<char, double>>? advances = null)
    {
        var text = new System.Text.StringBuilder(runs[0].Text);
        var spans = new List<LineSpan>();
        LineSpan Span(TextRun run, int start) =>
            new(start, 0, LookOf(run), run.FontName, advances?.GetValueOrDefault(run.FontName) ?? run.Advances, run.Index);

        var current = Span(runs[0], 0);
        var plain = current.Style;
        for (var i = 1; i < runs.Count; i++)
        {
            var gap = Gap(runs[i - 1], runs[i]);
            var spaced = gap > 0.15 * runs[i].Size && !char.IsWhiteSpace(text[^1]) && !char.IsWhiteSpace(runs[i].Text[0]);
            if (spaced)
            {
                text.Append(' ');
            }

            // A space between two looks goes with the line's own look, so a bold word is just the word.
            var look = Span(runs[i], spaced && current.Style != plain ? text.Length - 1 : text.Length);
            if (look.Style != current.Style || look.OwnFont != current.OwnFont)
            {
                spans.Add(current with { Length = text.Length - current.Start });
                current = look;
            }

            text.Append(char.IsWhiteSpace(text[^1]) ? runs[i].Text.TrimStart() : runs[i].Text);
        }

        var words = text.ToString().TrimEnd();
        spans.Add(current with { Length = words.Length - current.Start });
        spans = [.. spans.Where(s => s.Length > 0)];

        // Spaces at the end of a word in another look (a bold word) go with the line's own look after it.
        for (var i = 0; i + 1 < spans.Count; i++)
        {
            while (spans[i].Style != plain && spans[i].Length > 1 && char.IsWhiteSpace(words[spans[i].Start + spans[i].Length - 1]))
            {
                spans[i] = spans[i] with { Length = spans[i].Length - 1 };
                spans[i + 1] = spans[i + 1] with { Start = spans[i + 1].Start - 1, Length = spans[i + 1].Length + 1 };
            }
        }

        var first = spans.Count > 0 ? spans[0].Style : LookOf(runs[0]);
        var bounds = new PdfRect(runs.Min(r => r.Bounds.Left), runs.Min(r => r.Bounds.Bottom), runs.Max(r => r.Bounds.Right), runs.Max(r => r.Bounds.Top));
        return new TextLine(pageIndex, [.. runs.Select(r => r.Index)], words, bounds, runs[0].X, runs[0].Y, runs[0].Size, first.Family, first.Bold, first.Italic, runs[0].Color)
        {
            Spans = spans,
        };
    }
}

/// <summary>
/// Lines of the file's text that read as one block: the same font, size and colour, the same
/// left edge, one under the other at an even spacing. It is edited as one: the words rewrap to
/// its width when they, its style or its width change.
/// </summary>
/// <param name="Lines">Its lines, top first.</param>
/// <param name="Step">The distance between its baselines.</param>
/// <param name="Text">Its words: lines that run on joined by a space, a short line ending its own line.</param>
public sealed record TextParagraph(int PageIndex, IReadOnlyList<int> Objects, PdfRect Bounds, IReadOnlyList<TextLine> Lines, double Step, string Text)
    : PageItem(PageIndex, Objects, Bounds)
{
    public TextLine First => Lines[0];

    /// <summary>Its words by the look they are drawn in, across its lines (see <see cref="TextLine.Spans"/>).</summary>
    public IReadOnlyList<LineSpan> Spans { get; init; } = [];

    /// <summary>Lines one under the other become paragraphs; a line on its own stays a line.</summary>
    public static List<PageItem> Gather(IReadOnlyList<TextLine> lines)
    {
        var items = new List<PageItem>();
        var run = new List<TextLine>();
        foreach (var line in lines)
        {
            if (run.Count > 0 && !Follows(run, line))
            {
                items.Add(Make(run));
                run = [];
            }

            run.Add(line);
        }

        if (run.Count > 0)
        {
            items.Add(Make(run));
        }

        return items;
    }

    private static bool Follows(List<TextLine> run, TextLine next)
    {
        var first = run[0];
        if (next.PieceOf != null && next.PieceOf == first.PieceOf && next.Angle == 0 && next.Container == first.Container)
        {
            return true; // Lines PDFinium wrote as one piece of text.
        }

        if (next.Angle != 0 || first.Angle != 0 || next.Container != first.Container || next.OwnFont != first.OwnFont || next.Family != first.Family || next.Bold != first.Bold || next.Italic != first.Italic || next.Color != first.Color
            || Math.Abs(next.Size - first.Size) > 0.05 * first.Size || Math.Abs(next.X - first.X) > 0.5 * first.Size)
        {
            return false;
        }

        var step = run[^1].Y - next.Y;
        return step >= first.Size && step <= 1.8 * first.Size
            && (run.Count == 1 || Math.Abs(step - (first.Y - run[1].Y)) <= 0.15 * first.Size);
    }

    private static PageItem Make(List<TextLine> run)
    {
        if (run.Count == 1)
        {
            return run[0];
        }

        // A line nearly as wide as the widest runs on into the next; a shorter one ended where the writer ended it.
        var widest = run.Max(l => l.Bounds.Width);
        var text = new System.Text.StringBuilder(run[0].Text);
        var spans = new List<LineSpan>(run[0].Spans);
        for (var i = 1; i < run.Count; i++)
        {
            var before = run[i - 1];
            text.Append(before.Bounds.Width < 0.75 * widest ? "\n" : before.Text.EndsWith('-') ? "" : " ");

            // The joining space or newline goes with the span before it, so the spans cover every letter.
            if (spans.Count > 0)
            {
                spans[^1] = spans[^1] with { Length = text.Length - spans[^1].Start };
            }

            var start = text.Length;
            text.Append(run[i].Text);
            foreach (var span in run[i].Spans)
            {
                var moved = span with { Start = span.Start + start };
                if (spans.Count > 0 && spans[^1].Style == moved.Style && spans[^1].OwnFont == moved.OwnFont)
                {
                    spans[^1] = spans[^1] with { Length = moved.Start + moved.Length - spans[^1].Start };
                }
                else
                {
                    spans.Add(moved);
                }
            }
        }

        var bounds = new PdfRect(run.Min(l => l.Bounds.Left), run.Min(l => l.Bounds.Bottom), run.Max(l => l.Bounds.Right), run.Max(l => l.Bounds.Top));
        return new TextParagraph(run[0].PageIndex, [.. run.SelectMany(l => l.Objects)], bounds, run, (run[0].Y - run[^1].Y) / (run.Count - 1), text.ToString())
        {
            Container = run[0].Container,
            Spans = spans,
        };
    }
}

/// <summary>How a line is drawn.</summary>
public enum LineDash
{
    Solid,
    Dashed,
    Dotted,
}

public static class LineDashes
{
    /// <summary>The dashes and gaps for a line of <paramref name="width"/> points: in step with its thickness.</summary>
    public static IReadOnlyList<double> Pattern(LineDash dash, double width) => dash switch
    {
        LineDash.Dashed => [Math.Max(3, 3 * width), Math.Max(2, 2 * width)],
        LineDash.Dotted => [Math.Max(1, width), Math.Max(2, 2 * width)],
        _ => [],
    };
}
