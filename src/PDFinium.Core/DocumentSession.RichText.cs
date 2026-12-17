using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// A piece of a laid-out line of rich text: its words, their look, where it starts (from the
/// left of the text's box) and how wide it is. <see cref="Spread"/> is what a justified line adds
/// after each of its spaces.
/// </summary>
public sealed record LaidPiece(string Text, TextStyle Style, double X, double Width)
{
    public double Spread { get; init; }

    /// <summary>Where its first letter is in the text.</summary>
    public int Start { get; init; }
}

/// <summary>
/// A line of rich text as it is drawn: its pieces left to right, its width, its largest size, the
/// paragraph it is in, and whether it starts that paragraph.
/// </summary>
public sealed record LaidLine(IReadOnlyList<LaidPiece> Pieces, double Width, double Size)
{
    public string Text => string.Concat(Pieces.Select(p => p.Text));

    public int Paragraph { get; init; }

    public bool FirstInParagraph { get; init; } = true;

    /// <summary>Where its words start, from the left of the text's box: its indent and alignment.</summary>
    public double Left { get; init; }

    /// <summary>Where its words end, from the left of the text's box.</summary>
    public double Right => Left + Width;

    /// <summary>Where its letters start in the text.</summary>
    public int Start { get; init; }

    /// <summary>Where its letters end in the text: at the break or space after it that ends it, if any.</summary>
    public int End { get; init; }
}

/// <summary>
/// A line of words being typed, as the editor draws it: its letters (<see cref="Start"/> to
/// <see cref="End"/>), where the caret goes before each of them and after the last
/// (<see cref="Carets"/>, from the left of the text), where its baseline is below the top of the
/// text, and how far its letters reach above and below that baseline. All in page points.
/// </summary>
public sealed record TypedLine(int Start, int End, IReadOnlyList<LaidPiece> Pieces, IReadOnlyList<double> Carets, double Baseline, double Ascent, double Descent)
{
    public double Top => Baseline - Ascent;

    public double Bottom => Baseline + Descent;
}

/// <summary>Words being typed, laid out as the page will have them: line by line, top to bottom, and how wide and tall they are in all.</summary>
public sealed record TypedLayout(IReadOnlyList<TypedLine> Lines, double Width, double Height);

/// <summary>A piece of text placed on the page: its words, look, where its baseline starts, and the space a justified line adds after each space.</summary>
public sealed record PlacedPiece(string Text, TextStyle Style, double X, double Y, double Spread);

/// <summary>
/// Rich text: the page's text and added text with words in more than one style, in paragraphs
/// set as Word sets them (alignment, line spacing, space before and after, indents) and with
/// letter and word spacing. Text in one plain style is kept as it always was (its words and one
/// style); anything more is kept as runs and paragraph settings, laid out here.
/// </summary>
public sealed partial class DocumentSession
{
    /// <summary>An item's words piece by piece, each with its look: one piece when it is in one style.</summary>
    public IReadOnlyList<StyledRun> RunsOf(PageItem item)
    {
        var e = EditOf(item);
        if (e.Runs is { } runs)
        {
            return runs;
        }

        return e.Text == null && e.Family == null && e.Size == null && e.Bold == null && e.Italic == null && e.Color == null
            ? OwnRuns(item)
            : [new StyledRun(TextOf(item), StyleOf(item))];
    }

    /// <summary>An item's words as the file draws them: by the looks its spans have, or as PDFinium wrote them.</summary>
    private IReadOnlyList<StyledRun> OwnRuns(PageItem item)
    {
        if (item is AddedText { Source: { } source })
        {
            return source.Runs;
        }

        var text = TextOf(item);
        var spans = SpansOf(item);
        if (spans.Count < 2)
        {
            return [new StyledRun(text, StyleOf(item))];
        }

        return Tidy(spans.Where(s => s.Start < text.Length).Select(s => new StyledRun(text.Substring(s.Start, Math.Min(s.Length, text.Length - s.Start)), s.Style)));
    }

    /// <summary>The file's fonts and looks an item's words are drawn in.</summary>
    private static IReadOnlyList<LineSpan> SpansOf(PageItem item) => item switch
    {
        TextLine { Spans.Count: > 0 } l => l.Spans,
        TextParagraph { Spans.Count: > 0 } p => p.Spans,
        TextLine l => [new LineSpan(0, l.Text.Length, new TextStyle(l.Family, l.Size, l.Bold, l.Italic, l.Color), l.OwnFont, l.Advances, l.Objects.Count > 0 ? l.Objects[0] : -1)],
        TextParagraph p => SpansOf(p.First),
        AddedText a => a.Fonts,
        _ => [],
    };

    /// <summary>The file's font that can draw words in a look: one of the item's own with that family, weight and slant, and every letter.</summary>
    private static LineSpan? OwnFontFor(PageItem item, string text, TextStyle style) =>
        SpansOf(item).FirstOrDefault(s => s.Style.Family == style.Family && s.Style.Bold == style.Bold && s.Style.Italic == style.Italic && s.Object >= 0 && s.Has(text));

    /// <summary>Whether an item's words are in more than one style.</summary>
    public bool IsMixed(PageItem item) => RunsOf(item).Count > 1;

    /// <summary>How an item's text was drawn before any change to it.</summary>
    private static TextStyle OwnStyleOf(PageItem item)
    {
        if (item is AddedText { Source.Runs: [var first, ..] })
        {
            return first.Style;
        }

        var line = item as TextLine ?? (item as TextParagraph)?.First;
        return new TextStyle(line?.Family ?? FieldFont.Helvetica, line?.Size ?? 12, line?.Bold ?? false, line?.Italic ?? false, line?.Color ?? 0);
    }

    /// <summary>Runs with neighbours in the same style joined and empty ones left out.</summary>
    public static List<StyledRun> Tidy(IEnumerable<StyledRun> runs)
    {
        var tidy = new List<StyledRun>();
        foreach (var run in runs)
        {
            if (run.Text.Length == 0)
            {
                continue;
            }

            if (tidy.Count > 0 && tidy[^1].Style == run.Style)
            {
                tidy[^1] = tidy[^1] with { Text = tidy[^1].Text + run.Text };
            }
            else
            {
                tidy.Add(run);
            }
        }

        return tidy;
    }

    /// <summary>
    /// How each paragraph of an item's words is set, one for each paragraph it has now (see
    /// <see cref="TextBreaks"/>): as changed, as PDFinium wrote them, or Word's defaults.
    /// </summary>
    public IReadOnlyList<ParagraphStyle> ParagraphsOf(PageItem item)
    {
        var set = EditOf(item).Paragraphs ?? (item as AddedText)?.Source?.Paragraphs ?? [];
        return Fit(set, TextBreaks.Paragraphs(TextOf(item)));
    }

    /// <summary>Paragraph settings for <paramref name="count"/> paragraphs: the last one's carry on to new ones, as Enter carries them in Word.</summary>
    private static List<ParagraphStyle> Fit(IReadOnlyList<ParagraphStyle> set, int count) =>
        [.. Enumerable.Range(0, count).Select(i => i < set.Count ? set[i] : set.Count > 0 ? set[^1] : ParagraphStyle.Default)];

    /// <summary>
    /// Gives an item new words in one or more styles (and, when given, its paragraphs' settings),
    /// as one undo step. Words in one plain style are kept as words and a style (only what differs
    /// from the item's own look is recorded).
    /// </summary>
    public void EditRuns(PageItem item, IReadOnlyList<StyledRun> runs, string description = "Edit text", IReadOnlyList<ParagraphStyle>? paragraphs = null, object? mergeKey = null)
    {
        var tidy = Tidy(runs);
        var text = string.Concat(tidy.Select(r => r.Text));
        if (tidy.Count == 0)
        {
            tidy = [new StyledRun("", EditOf(item).Runs?.FirstOrDefault()?.Style ?? StyleOf(item))];
        }

        var current = RunsOf(item);
        var sameParagraphs = paragraphs == null || paragraphs.SequenceEqual(ParagraphsOf(item));
        if (current.Count == tidy.Count && current.Zip(tidy).All(p => p.First == p.Second) && sameParagraphs)
        {
            return;
        }

        Edit(item, e => KeepParagraphs(item, OneStyle(item, e, tidy, text), paragraphs), description, mergeKey);
    }

    /// <summary>The paragraph settings to keep with an edit: those given, else the item's own, fitted to its paragraphs; null when all are Word's defaults on text without its own.</summary>
    private ItemEdit KeepParagraphs(PageItem item, ItemEdit e, IReadOnlyList<ParagraphStyle>? given)
    {
        var text = e.Text ?? TextOf(item);
        var set = Fit(given ?? e.Paragraphs ?? (item as AddedText)?.Source?.Paragraphs ?? [], TextBreaks.Paragraphs(text));
        var own = item is AddedText { Source: not null };
        return e with { Paragraphs = !own && set.All(p => p == ParagraphStyle.Default) ? null : set };
    }

    /// <summary>
    /// Changes how the paragraphs from letter <paramref name="from"/> to <paramref name="to"/> are
    /// set (the paragraph at the caret when they are the same), as one undo step.
    /// </summary>
    public void SetParagraphs(PageItem item, int from, int to, Func<ParagraphStyle, ParagraphStyle> change, string description, object? mergeKey = null)
    {
        var text = TextOf(item);
        var (first, last) = (TextBreaks.ParagraphAt(text, from), TextBreaks.ParagraphAt(text, Math.Max(from, to)));
        var set = ParagraphsOf(item).Select((p, i) => i >= first && i <= last ? change(p) : p).ToList();
        Edit(item, e => KeepParagraphs(item, e, set), description, mergeKey);
    }

    /// <summary>
    /// The edit for words in the given runs: plain words and a style when there is only one plain
    /// look and nothing else to keep. Text whose own looks are more than plain (underlined, spaced)
    /// keeps its runs, so taking that look away isn't undone by the look it was written with.
    /// </summary>
    private ItemEdit OneStyle(PageItem item, ItemEdit e, IReadOnlyList<StyledRun> runs, string text)
    {
        if (runs.Count > 1 || runs[0].Style.Rich || OwnRuns(item).Any(r => r.Style.Rich) || text.Contains(TextBreaks.Line) || (item is TextLine && TextBreaks.HasBreak(text)))
        {
            return e with { Runs = runs, Text = text };
        }

        var own = OwnStyleOf(item);
        var s = runs[0].Style;
        return e with
        {
            Runs = null,
            Text = text,
            Family = s.Family == own.Family && item is not AddedText ? null : s.Family,
            Size = Math.Abs(s.Size - own.Size) < 0.01 && item is not AddedText ? null : s.Size,
            Bold = s.Bold == own.Bold && item is not AddedText ? null : s.Bold,
            Italic = s.Italic == own.Italic && item is not AddedText ? null : s.Italic,
            Color = s.Color == own.Color && item is not AddedText ? null : s.Color,
        };
    }

    /// <summary>
    /// Changes the look of the words from <paramref name="from"/> to <paramref name="to"/> (letter
    /// positions in its words) as one undo step; the rest keep theirs.
    /// </summary>
    public void StyleRange(PageItem item, int from, int to, Func<TextStyle, TextStyle> change, string description, object? mergeKey = null)
    {
        var runs = RunsOf(item);
        var result = new List<StyledRun>();
        var at = 0;
        foreach (var run in runs)
        {
            var (start, end) = (at, at + run.Text.Length);
            at = end;
            var (a, b) = (Math.Clamp(from, start, end), Math.Clamp(to, start, end));
            if (b <= a)
            {
                result.Add(run);
                continue;
            }

            result.Add(run with { Text = run.Text[..(a - start)] });
            result.Add(new StyledRun(run.Text[(a - start)..(b - start)], change(run.Style)));
            result.Add(run with { Text = run.Text[(b - start)..] });
        }

        EditRuns(item, result, description, mergeKey: mergeKey);
    }

    /// <summary>
    /// A whole-item style change (font, size, bold, italic or colour) made to text in more than
    /// one style: each run takes the parts that changed, and keeps the rest of its look.
    /// </summary>
    private ItemEdit CarryStyle(PageItem item, ItemEdit before, ItemEdit after)
    {
        var runs = before.Runs;
        if (runs == null && after.Runs == null && before.Text == null && before.Family == null && before.Size == null && before.Bold == null
            && before.Italic == null && before.Color == null && OwnRuns(item) is var own && (own.Count > 1 || own.Any(r => r.Style.Rich))
            && (after.Family != null || after.Size != null || after.Bold != null || after.Italic != null || after.Color != null))
        {
            runs = own; // The file's own words in several looks: a change to all of them keeps the rest of each look.
            after = after with { Runs = own };
        }

        if (runs == null || !ReferenceEquals(after.Runs, runs))
        {
            return after;
        }

        var mapped = Tidy(runs.Select(r => r with
        {
            Style = r.Style with
            {
                Family = after.Family != before.Family && after.Family is { } f ? f : r.Style.Family,
                Size = after.Size != before.Size && after.Size is { } z ? z : r.Style.Size,
                Bold = after.Bold != before.Bold && after.Bold is { } bo ? bo : r.Style.Bold,
                Italic = after.Italic != before.Italic && after.Italic is { } it ? it : r.Style.Italic,
                Color = after.Color != before.Color && after.Color is { } c ? c : r.Style.Color,
            },
        }));

        // Plain new words (from an editor that knows only words) take the first run's look.
        var text = string.Concat(mapped.Select(r => r.Text));
        if (after.Text != null && after.Text != text)
        {
            mapped = [new StyledRun(after.Text, mapped.Count > 0 ? mapped[0].Style : new TextStyle(FieldFont.Helvetica, 12, false, false, 0))];
        }

        var joined = string.Concat(mapped.Select(r => r.Text));
        return mapped.Count > 1 || mapped.Any(r => r.Style.Rich) || joined.Contains(TextBreaks.Line) || (item is TextLine && TextBreaks.HasBreak(joined))
            ? after with { Runs = mapped, Text = joined }
            : after with { Runs = null, Text = mapped.FirstOrDefault()?.Text ?? "" };
    }

    /// <summary>How wide words are in a look: in one of the item's own fonts when it has that look and the letters.</summary>
    public double MeasureIn(PageItem item, string text, TextStyle style) =>
        OwnFontFor(item, text, style) is { } own
            ? text.Sum(c => own.Advances.GetValueOrDefault(c)) * style.DrawnSize
            : FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, style.DrawnSize);

    /// <summary>How far words reach: their letters, with the look's letter and word spacing and <paramref name="spread"/> after each space.</summary>
    private double Advance(PageItem item, string text, TextStyle style, double spread = 0) =>
        MeasureIn(item, text, style) + style.LetterSpacing * text.Length + (style.WordSpacing + spread) * text.Count(c => c == ' ');

    /// <summary>
    /// Text laid out as Word lays it out: paragraph by paragraph (Enter), a new line at each line
    /// break (Shift+Enter), wrapped to the box's width (or <paramref name="box"/>'s) less the
    /// paragraph's indents, each line placed by the paragraph's alignment. A line of the file's
    /// text doesn't wrap: its lines are aligned across the widest of them.
    /// </summary>
    public List<LaidLine> LayOut(PageItem item, PdfRect? box = null) =>
        LayOutRuns(item, RunsOf(item), ParagraphsOf(item), Wraps(item) ? (box ?? EditOf(item).Bounds ?? item.Bounds).Width : null);

    /// <summary>
    /// How wide text that doesn't wrap is: its widest line with that paragraph's indents. Its box
    /// starts where its lines are measured from, so an indent moves the words inside it.
    /// </summary>
    private static double NaturalWidth(IReadOnlyList<LaidLine> lines, IReadOnlyList<ParagraphStyle> paragraphs)
    {
        var widest = 0.0;
        foreach (var line in lines)
        {
            var set = paragraphs.Count == 0 ? ParagraphStyle.Default : paragraphs[Math.Min(line.Paragraph, paragraphs.Count - 1)];
            widest = Math.Max(widest, Math.Max(line.Right, set.LeftIndent + (line.FirstInParagraph ? set.FirstIndent : 0) + line.Width) + set.RightIndent);
        }

        return Math.Max(4, widest);
    }

    /// <summary>Where text's lines are measured from and its first baseline, on the page now.</summary>
    public (double X, double Baseline) OriginOf(PageItem item)
    {
        var (_, x, baselines, box) = Placement(item, null);
        return (x, baselines.Count > 0 ? baselines[0] : box.Top - StyleOf(item).Size);
    }

    /// <summary>
    /// Gives text a new box, sized as <paramref name="sizing"/> says, as one undo step. A line of
    /// the file's text put in a box keeps its words where they were along any edge left where it
    /// was: the left edge where its letters start, the top where its first baseline is.
    /// </summary>
    public void ResizeText(PageItem item, PdfRect box, TextSizing sizing, string description = "Resize", object? mergeKey = null, TextVAlign? align = null)
    {
        var now = BoundsOf(item);
        if (item is TextLine line && !InBox(line) && (sizing != TextSizing.AutoWidth || align != null))
        {
            var (x, baseline) = OriginOf(line);
            if (Math.Abs(box.Left - now.Left) < 0.01)
            {
                box = box with { Left = x, Right = x + box.Width };
            }

            if (Math.Abs(box.Top - now.Top) < 0.01)
            {
                var laid = LayOutRuns(line, RunsOf(line), ParagraphsOf(line), FitsWidth(sizing) ? null : box.Width);
                var top = baseline + (box.Top - FirstBaseline(line, laid, box.Top));

                // As tall as its words as a box lays them out, so a box anchored on its middle or bottom keeps them where they were.
                var bottom = FitsHeight(sizing) ? top - WordsHeight(line, laid, ParagraphsOf(line)) : box.Bottom + (top - box.Top);
                box = new PdfRect(box.Left, bottom, box.Right, top);
            }
        }
        else if (item is TextLine boxed && InBox(boxed) && sizing == TextSizing.AutoWidth && (align ?? EditOf(boxed).VAlign) == null)
        {
            // Back to a line as wide as its words: placed by where its letters start and its first baseline.
            var (x, baseline) = OriginOf(boxed);
            var (dx, dy) = (x - boxed.X, baseline - boxed.Y);
            box = new PdfRect(boxed.Bounds.Left + dx, boxed.Bounds.Bottom + dy, boxed.Bounds.Right + dx, boxed.Bounds.Top + dy);
        }

        Edit(item, e => e with { Bounds = box, Sizing = sizing == OwnSizing(item) && item is not TextLine ? null : sizing, VAlign = align ?? e.VAlign }, description, mergeKey);
    }

    /// <summary>
    /// Changes how text's box is sized, from the panel, keeping it where it is: a set width starts
    /// as wide as the words are now, a set height as tall as they are now.
    /// </summary>
    public void SetSizing(PageItem item, TextSizing sizing)
    {
        if (sizing == SizingOf(item) || !CanSize(item))
        {
            return;
        }

        var was = SizingOf(item);
        var box = BoundsOf(item);
        if (FitsWidth(was) && !FitsWidth(sizing))
        {
            // A set width starts as wide as the words, a hair wider so they don't wrap.
            box = box with { Right = box.Right + 0.5 };
        }

        if (!FitsHeight(was) && FitsHeight(sizing))
        {
            // Out of a set height: the words stay where they are, the box closing in on them.
            var (top, height) = SetWords(item);
            box = box with { Top = top, Bottom = top - height };
        }

        ResizeText(item, box, sizing, FitsWidth(sizing) != FitsWidth(was)
            ? FitsWidth(sizing) ? "Fit width to words" : "Set width"
            : FitsHeight(sizing) ? "Fit height to words" : "Set height");
    }

    /// <summary>Words in their looks and paragraphs laid out as an item has them, wrapped to <paramref name="width"/> (or not at all).</summary>
    private List<LaidLine> LayOutRuns(PageItem item, IReadOnlyList<StyledRun> runs, IReadOnlyList<ParagraphStyle> paragraphs, double? width)
    {
        if (paragraphs.Count == 0)
        {
            paragraphs = [ParagraphStyle.Default];
        }

        var text = string.Concat(runs.Select(r => r.Text));

        // The look each letter is in.
        var styleAt = new TextStyle[text.Length];
        var at = 0;
        foreach (var run in runs)
        {
            for (var i = 0; i < run.Text.Length && at < styleAt.Length; i++)
            {
                styleAt[at++] = run.Style;
            }
        }

        var fallback = runs.Count > 0 ? runs[0].Style : StyleOf(item);
        TextStyle LookAt(int i) => text.Length == 0 ? fallback : styleAt[Math.Clamp(i, 0, text.Length - 1)];

        List<LaidPiece> Pieces(int start, int end, double left, double spread)
        {
            var pieces = new List<LaidPiece>();
            var x = left;
            var i = start;
            while (i < end)
            {
                var j = i + 1;
                while (j < end && styleAt[j] == styleAt[i])
                {
                    j++;
                }

                var words = text[i..j];
                var advance = Advance(item, words, styleAt[i], spread);
                pieces.Add(new LaidPiece(words, styleAt[i], x, advance) { Spread = spread, Start = i });
                x += advance;
                i = j;
            }

            return pieces;
        }

        double Width(int start, int end) => Pieces(start, end, 0, 0).Sum(p => p.Width);

        var wraps = width != null;
        var largest = runs.Count > 0 ? runs.Max(r => r.Style.Size) : fallback.Size;
        var limit = width is { } w ? Math.Max(largest, w) : double.PositiveInfinity;

        // The lines' letters: by paragraph, then by line break, then wrapped.
        var raw = new List<(int Start, int End, int Paragraph, bool First, bool Ends)>();
        var p = 0;
        for (var k = 0; ; k++)
        {
            var paraEnd = text.IndexOf(TextBreaks.Paragraph, p);
            paraEnd = paraEnd < 0 ? text.Length : paraEnd;
            var set = paragraphs[Math.Min(k, paragraphs.Count - 1)];
            var first = true;
            var s = p;
            while (true)
            {
                var lineBreak = text.IndexOf(TextBreaks.Line, s, paraEnd - s);
                var segmentEnd = lineBreak < 0 ? paraEnd : lineBreak;
                var room = limit - set.LeftIndent - set.RightIndent;
                var ranges = WrapSegment(text, s, segmentEnd, Width, Math.Max(largest, room - (first ? set.FirstIndent : 0)), Math.Max(largest, room));
                for (var r = 0; r < ranges.Count; r++)
                {
                    // A justified line is spread to the width unless it ends its paragraph or a line break ends it.
                    raw.Add((ranges[r].Start, ranges[r].End, k, first, r == ranges.Count - 1));
                    first = false;
                }

                if (lineBreak < 0)
                {
                    break;
                }

                s = lineBreak + 1;
            }

            if (paraEnd >= text.Length)
            {
                break;
            }

            p = paraEnd + 1;
        }

        var natural = raw.Select(r => Width(r.Start, r.End)).ToList();
        if (!wraps)
        {
            limit = 0;
            for (var i = 0; i < raw.Count; i++)
            {
                var set = paragraphs[Math.Min(raw[i].Paragraph, paragraphs.Count - 1)];
                limit = Math.Max(limit, set.LeftIndent + (raw[i].First ? set.FirstIndent : 0) + natural[i] + set.RightIndent);
            }
        }

        var lines = new List<LaidLine>();
        for (var i = 0; i < raw.Count; i++)
        {
            var (start, end, k, first, ends) = raw[i];
            var set = paragraphs[Math.Min(k, paragraphs.Count - 1)];
            var indent = set.LeftIndent + (first ? set.FirstIndent : 0);
            var room = limit - indent - set.RightIndent;
            var left = indent;
            var spread = 0.0;
            var spaces = text[start..end].Count(c => c == ' ');
            switch (set.Align)
            {
                case ParagraphAlign.Center:
                    left += (room - natural[i]) / 2;
                    break;
                case ParagraphAlign.Right:
                    left += room - natural[i];
                    break;
                case ParagraphAlign.Justify when !ends && spaces > 0 && room > natural[i]:
                    spread = (room - natural[i]) / spaces;
                    break;
            }

            var pieces = Pieces(start, end, left, spread);
            var size = pieces.Count > 0 ? pieces.Max(x => x.Style.Size) : LookAt(start).Size;
            lines.Add(new LaidLine(pieces, pieces.Sum(x => x.Width), size) { Paragraph = k, FirstInParagraph = first, Left = left, Start = start, End = end });
        }

        return lines;
    }

    /// <summary>A stretch of words without breaks wrapped at spaces: the first line to <paramref name="firstWidth"/>, the rest to <paramref name="width"/>.</summary>
    private static List<(int Start, int End)> WrapSegment(string text, int start, int end, Func<int, int, double> measure, double firstWidth, double width)
    {
        var lines = new List<(int, int)>();
        var lineStart = start;
        var lineEnd = start;
        var any = false;
        var w = start;
        while (true)
        {
            var space = w < end ? text.IndexOf(' ', w, end - w) : -1;
            var wordEnd = space < 0 ? end : space;
            if (any && measure(lineStart, wordEnd) > (lines.Count == 0 ? firstWidth : width))
            {
                lines.Add((lineStart, lineEnd));
                lineStart = w;
            }

            lineEnd = wordEnd;
            any = true;
            if (space < 0)
            {
                break;
            }

            w = space + 1;
        }

        lines.Add((lineStart, lineEnd));
        return lines;
    }

    /// <summary>The letter ranges of wrapped lines, breaking as the plain-text wrap does: at spaces, and always at a newline.</summary>
    public static List<(int Start, int End)> WrapRanges(string text, Func<int, int, double> measure, double width)
    {
        var lines = new List<(int, int)>();
        var p = 0;
        while (true)
        {
            var newline = text.IndexOf('\n', p);
            var paraEnd = newline < 0 ? text.Length : newline;
            lines.AddRange(WrapSegment(text, p, paraEnd, measure, width, width));
            if (newline < 0)
            {
                break;
            }

            p = newline + 1;
        }

        return lines;
    }

    /// <summary>Single spacing: the distance between two baselines of an item's words of <paramref name="size"/>.</summary>
    private static double SingleStep(PageItem item, double size) => item switch
    {
        TextParagraph p => p.Step * size / p.First.Size,
        AddedText a => size * a.LineFactor,
        _ => size * AddedLineSpacing,
    };

    /// <summary>The distance from the baseline before to a line whose largest size is <paramref name="size"/>, in a paragraph set as <paramref name="set"/>.</summary>
    private static double StepFor(PageItem item, double size, ParagraphStyle set) =>
        set.Exactly is { } exactly ? exactly : SingleStep(item, size) * (set.Spacing ?? 1);

    /// <summary>How far below the first line's baseline each line's baseline is: line spacing, and the space after and before paragraphs.</summary>
    private List<double> Drops(PageItem item, IReadOnlyList<LaidLine> lines) => Drops(item, lines, ParagraphsOf(item));

    private static List<double> Drops(PageItem item, IReadOnlyList<LaidLine> lines, IReadOnlyList<ParagraphStyle> paragraphs)
    {
        ParagraphStyle SetOf(LaidLine line) => paragraphs[Math.Min(line.Paragraph, paragraphs.Count - 1)];
        var drops = new List<double>();
        var y = 0.0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                y += StepFor(item, lines[i].Size, SetOf(lines[i]));
                if (lines[i].FirstInParagraph)
                {
                    y += SetOf(lines[i - 1]).After + SetOf(lines[i]).Before;
                }
            }

            drops.Add(y);
        }

        return drops;
    }

    /// <summary>Where wrapping text's first baseline falls when its box's top is <paramref name="top"/>: under the first paragraph's space before.</summary>
    private double FirstBaseline(PageItem item, IReadOnlyList<LaidLine> lines, double top) =>
        FirstBaseline(item, lines, top, ParagraphsOf(item), StyleOf(item));

    private static double FirstBaseline(PageItem item, IReadOnlyList<LaidLine> lines, double top, IReadOnlyList<ParagraphStyle> paragraphs, TextStyle fallback)
    {
        var first = lines.Count > 0 ? lines[0] : null;
        var size = first?.Size ?? fallback.Size;
        var set = paragraphs.Count > 0 ? paragraphs[0] : ParagraphStyle.Default;
        if (item is TextParagraph para)
        {
            return top - set.Before - (para.Bounds.Top - para.First.Y) * size / para.First.Size;
        }

        var family = first is { Pieces.Count: > 0 } ? first.Pieces.MaxBy(p => p.Style.Size)!.Style.Family : fallback.Family;
        var (ascent, _) = FontMetrics.Vertical(family);
        return top - set.Before - (StepFor(item, size, set) - size) / 2 - size * ascent;
    }

    /// <summary>
    /// A box with a set height (<paramref name="area"/>) holding words <paramref name="height"/>
    /// tall: the box, and the top the words are laid out under. Words that fit sit at its top,
    /// middle or bottom; words that need more room grow it away from that edge, so the edge they
    /// are aligned to stays where it was put.
    /// </summary>
    public static (PdfRect Box, double WordsTop) SetHeightBox(PdfRect area, double height, TextVAlign align)
    {
        var k = align switch { TextVAlign.Middle => 0.5, TextVAlign.Bottom => 1.0, _ => 0.0 };
        if (height <= area.Height)
        {
            return (area, area.Top - (area.Height - height) * k);
        }

        var top = align switch
        {
            TextVAlign.Middle => (area.Top + area.Bottom + height) / 2,
            TextVAlign.Bottom => area.Bottom + height,
            _ => area.Top,
        };
        return (area with { Bottom = top - height, Top = top }, top);
    }

    /// <summary>
    /// The top of a box as tall as its words (<paramref name="height"/>), anchored on
    /// <paramref name="area"/> by its alignment: its top kept, its middle, or its bottom, so it grows
    /// away from that edge as lines are added.
    /// </summary>
    public static double AnchoredTop(PdfRect area, double height, TextVAlign align) => align switch
    {
        TextVAlign.Middle => (area.Top + area.Bottom + height) / 2,
        TextVAlign.Bottom => area.Bottom + height,
        _ => area.Top,
    };

    /// <summary>Where text with a set height has its words: the top their lines are laid out under, and how tall they are.</summary>
    private (double Top, double Height) SetWords(PageItem item)
    {
        var area = EditOf(item).Bounds ?? item.Bounds;
        var paragraphs = ParagraphsOf(item);
        var lines = LayOutRuns(item, RunsOf(item), paragraphs, Wraps(item) ? area.Width : null);
        var height = WordsHeight(item, lines, paragraphs);
        return (SetHeightBox(area, height, VAlignOf(item)).WordsTop, height);
    }

    /// <summary>How tall wrapping text's lines are: the first's space before, every step down, and a step for the last line.</summary>
    private double WordsHeight(PageItem item, IReadOnlyList<LaidLine> lines, IReadOnlyList<ParagraphStyle> paragraphs)
    {
        var last = lines.Count > 0 ? lines[^1] : null;
        var set = last == null ? paragraphs[0] : paragraphs[Math.Min(last.Paragraph, paragraphs.Count - 1)];
        return paragraphs[0].Before + (lines.Count > 0 ? Drops(item, lines, paragraphs)[^1] : 0) + StepFor(item, last?.Size ?? StyleOf(item).Size, set);
    }

    /// <summary>
    /// Words being typed into an item, laid out as the page will have them once typing finishes:
    /// wrapped to <paramref name="width"/> (or, for a line of the file's text, not wrapped), each
    /// line where its baseline will be below the top of the text. The editor draws this, so what
    /// is typed looks as it will on the page: indents, alignment, spacing and all.
    /// </summary>
    public TypedLayout LayOutTyped(PageItem item, IReadOnlyList<StyledRun> runs, IReadOnlyList<ParagraphStyle> paragraphs, double? width)
    {
        var text = string.Concat(runs.Select(r => r.Text));
        var fallback = runs.Count > 0 ? runs[0].Style : StyleOf(item);
        var set = Fit(paragraphs, TextBreaks.Paragraphs(text));
        var laid = LayOutRuns(item, runs, set, width);
        var drops = Drops(item, laid, set);

        // The look of each letter, for an empty line's caret: the look of the break that ends it.
        TextStyle LookAt(int at)
        {
            var i = 0;
            foreach (var run in runs)
            {
                if (at < i + run.Text.Length)
                {
                    return run.Style;
                }

                i += run.Text.Length;
            }

            return runs.Count > 0 ? runs[^1].Style : fallback;
        }

        (double Ascent, double Descent) Reach(LaidLine line)
        {
            var looks = line.Pieces.Count > 0 ? line.Pieces.Select(p => p.Style) : [LookAt(line.Start > 0 && line.Start == line.End ? line.Start - 1 : line.Start)];
            return (looks.Max(s => FontMetrics.Vertical(s.Family).Ascent * s.Size), looks.Max(s => FontMetrics.Vertical(s.Family).Descent * s.Size));
        }

        // The first baseline below the top: under the first paragraph's space before, as on the page.
        var firstReach = laid.Count > 0 ? Reach(laid[0]) : (fallback.Size * 0.8, fallback.Size * 0.2);
        var ownLine = item is TextLine typedLine && !InBox(typedLine) && width == null;
        var first = ownLine ? firstReach.Item1 : -FirstBaseline(item, laid, 0, set, fallback);

        var lines = new List<TypedLine>();
        for (var i = 0; i < laid.Count; i++)
        {
            var line = laid[i];
            var carets = new double[line.End - line.Start + 1];
            var x = line.Left;
            var at = line.Start;
            carets[0] = x;
            foreach (var piece in line.Pieces)
            {
                for (var k = 0; k < piece.Text.Length; k++)
                {
                    x += Advance(item, piece.Text[k].ToString(), piece.Style, piece.Spread);
                    carets[piece.Start + k + 1 - line.Start] = x;
                }

                at = piece.Start + piece.Text.Length;
            }

            // Spaces a wrapped line ends on, past its last word: the caret stays at its end.
            for (var k = at + 1 - line.Start; k < carets.Length; k++)
            {
                carets[k] = x;
            }

            var (ascent, descent) = Reach(line);
            lines.Add(new TypedLine(line.Start, line.End, line.Pieces, carets, first + drops[i], ascent, descent));
        }

        double height;
        if (ownLine)
        {
            height = lines.Count > 0 ? lines[^1].Bottom : fallback.Size;
        }
        else
        {
            // As tall as on the page: the first's space before, every step down, and a step for the last line.
            var last = laid.Count > 0 ? laid[^1] : null;
            var lastSet = last == null ? set[0] : set[Math.Min(last.Paragraph, set.Count - 1)];
            height = Math.Max(set[0].Before + (drops.Count > 0 ? drops[^1] : 0) + StepFor(item, last?.Size ?? fallback.Size, lastSet), lines.Count > 0 ? lines[^1].Bottom : 0);
        }

        var wide = width ?? NaturalWidth(laid, set);
        return new TypedLayout(lines, wide, height);
    }

    /// <summary>
    /// Where on the page the words being typed start: the left edge their lines are measured
    /// from, and the top their baselines are measured down from. Wrapping text is in
    /// <paramref name="box"/> (or its own box); a line of the file's text keeps its first baseline.
    /// </summary>
    public (double X, double Top) TypingOrigin(PageItem item, PdfRect? box, TypedLayout layout)
    {
        var edit = EditOf(item);
        if (item is TextLine line && !InBox(line))
        {
            var (dx, dy) = edit.Bounds is { } moved ? (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom) : (0, 0);
            return (line.X + dx, line.Y + dy + (layout.Lines.Count > 0 ? layout.Lines[0].Baseline : 0));
        }

        var area = box ?? edit.Bounds ?? item.Bounds;
        var top = !FitsHeight(SizingOf(item)) ? SetHeightBox(area, layout.Height, VAlignOf(item)).WordsTop : AnchoredTop(area, layout.Height, VAlignOf(item));
        return (item is TextParagraph p ? p.First.X + (area.Left - p.Bounds.Left) : area.Left, top);
    }

    /// <summary>Where each line's baseline falls, top first, for rich wrapping text whose box's top is <paramref name="top"/>.</summary>
    private List<double> Baselines(PageItem item, IReadOnlyList<LaidLine> lines, double top)
    {
        var first = FirstBaseline(item, lines, top);
        return [.. Drops(item, lines).Select(d => first - d)];
    }

    /// <summary>
    /// Where rich text in a box sits if its box is <paramref name="box"/>: that top and left, its
    /// width (or as wide as its words), as tall as its lines (or the box, when its height is set).
    /// </summary>
    private PdfRect RichBoundsAt(PageItem item, PdfRect box, TextSizing? sizing = null)
    {
        // As tall as its lines' spacing: the first's space before, every step down, and a step for the last line.
        var how = sizing ?? SizingOf(item);
        var paragraphs = ParagraphsOf(item);
        var lines = LayOutRuns(item, RunsOf(item), paragraphs, FitsWidth(how) ? null : box.Width);
        var height = WordsHeight(item, lines, paragraphs);
        var right = FitsWidth(how) ? box.Left + NaturalWidth(lines, paragraphs) : box.Right;
        if (!FitsHeight(how))
        {
            return SetHeightBox(box with { Right = right }, height, VAlignOf(item)).Box;
        }

        var top = AnchoredTop(box, height, VAlignOf(item));
        return new PdfRect(box.Left, Math.Min(top - height, top - 1), right, top);
    }

    /// <summary>A line of the file's text with looks, breaks or paragraph settings: how wide and tall it is drawn now.</summary>
    private PdfRect RichLineBounds(TextLine line)
    {
        var lines = LayOut(line);
        var drops = Drops(line, lines);
        double Ascent(LaidLine l) => l.Pieces.Count > 0 ? l.Pieces.Max(p => FontMetrics.Vertical(p.Style.Family).Ascent * p.Style.Size) : line.Bounds.Top - line.Y;
        double Descent(LaidLine l) => l.Pieces.Count > 0 ? l.Pieces.Max(p => FontMetrics.Vertical(p.Style.Family).Descent * p.Style.Size) : line.Y - line.Bounds.Bottom;
        // Measured from where its letters start, so an indent moves the words inside it, not the line.
        var left = Math.Min(0, lines.Count > 0 ? lines.Min(l => l.Left) : 0);
        var right = NaturalWidth(lines, ParagraphsOf(line));
        return new PdfRect(
            line.Bounds.Left + left,
            line.Y - drops[^1] - Descent(lines[^1]),
            line.Bounds.Left + Math.Max(left + 4, right),
            line.Y + Ascent(lines[0]));
    }

    /// <summary>
    /// An item's words placed on the page, piece by piece, as they are written: wrapping text in
    /// <paramref name="box"/> (or its own box), a line of the file's text from its baseline.
    /// </summary>
    public List<PlacedPiece> PlacedPieces(PageItem item, PdfRect? box = null, TextSizing? sizing = null)
    {
        var (lines, x, baselines, _) = Placement(item, box, sizing);
        var placed = new List<PlacedPiece>();
        for (var i = 0; i < lines.Count && i < baselines.Count; i++)
        {
            placed.AddRange(lines[i].Pieces.Select(p => new PlacedPiece(p.Text, p.Style, x + p.X, baselines[i], p.Spread)));
        }

        return placed;
    }

    /// <summary>An item's laid-out lines, where their left edge is, each line's baseline, and the box to keep with it so it reopens in the same place.</summary>
    private (List<LaidLine> Lines, double X, List<double> Baselines, PdfRect Box) Placement(PageItem item, PdfRect? box, TextSizing? sizing = null)
    {
        var how = sizing ?? SizingOf(item);
        var wraps = item.IsText && !FitsWidth(how);
        var edit = EditOf(item);
        List<LaidLine> lines;
        double x;
        List<double> baselines;
        double width;
        if (item is TextLine line && how == TextSizing.AutoWidth && !InBox(line))
        {
            var (dx, dy) = edit.Bounds is { } moved ? (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom) : (0, 0);
            lines = LayOutRuns(line, RunsOf(line), ParagraphsOf(line), null);
            x = line.X + dx;
            baselines = [.. Drops(line, lines).Select(d => line.Y + dy - d)];
            width = NaturalWidth(lines, ParagraphsOf(line)) + 0.5;
        }
        else
        {
            var area = box ?? edit.Bounds ?? item.Bounds;
            lines = LayOutRuns(item, RunsOf(item), ParagraphsOf(item), wraps ? area.Width : null);
            x = item is TextParagraph p ? p.First.X + (area.Left - p.Bounds.Left) : area.Left;
            width = wraps ? area.Width : NaturalWidth(lines, ParagraphsOf(item)) + 0.5;
            if (!FitsHeight(how))
            {
                // A set height: the words where their alignment puts them; the box kept as it was set, so it reopens so.
                var (_, wordsTop) = SetHeightBox(area, WordsHeight(item, lines, ParagraphsOf(item)), VAlignOf(item));
                return (lines, x, Baselines(item, lines, wordsTop), new PdfRect(x, area.Bottom, x + width, area.Top));
            }

            var align = VAlignOf(item);
            if (align != TextVAlign.Top)
            {
                // Anchored on its middle or bottom: the box as it is, so it reopens anchored there.
                var height = WordsHeight(item, lines, ParagraphsOf(item));
                var anchored = AnchoredTop(area, height, align);
                return (lines, x, Baselines(item, lines, anchored), new PdfRect(x, anchored - height, x + width, anchored));
            }

            baselines = Baselines(item, lines, area.Top);
        }

        // The top that puts the first baseline where it is for text added to the page.
        var top = baselines.Count > 0 ? baselines[0] : 0;
        if (lines.Count > 0)
        {
            var first = lines[0];
            var family = first.Pieces.Count > 0 ? first.Pieces.MaxBy(p => p.Style.Size)!.Style.Family : StyleOf(item).Family;
            var set = ParagraphsOf(item)[0];
            top += set.Before + (StepFor(item, first.Size, set) - first.Size) / 2 + first.Size * FontMetrics.Vertical(family).Ascent;
        }

        var bottom = baselines.Count > 0 ? baselines[^1] : top - 12;
        return (lines, x, baselines, new PdfRect(x, Math.Min(bottom, top - 1), x + width, top));
    }

    /// <summary>
    /// Whether text has to keep how it was typed to reopen as it was: on more than one line, with
    /// breaks, paragraph settings or spacing. A single line reads back as a line without it.
    /// </summary>
    private bool NeedsSource(PageItem item, int lines) =>
        lines > 1 || TextBreaks.HasBreak(TextOf(item)) || ParagraphsOf(item).Any(p => p != ParagraphStyle.Default) || RunsOf(item).Any(r => r.Style.Rich) || SizingOf(item) != TextSizing.AutoWidth || VAlignOf(item) != TextVAlign.Top;

    /// <summary>
    /// The words to write for rich text: each piece of each line in its own look. Letters spaced
    /// out are written one by one, and words spread apart (word spacing, justified lines) word by
    /// word, since a PDF's text objects here can't carry spacing. Superscript and subscript are
    /// written smaller, raised or lowered; underlines and strikethroughs are drawn as thin bars
    /// marked as part of the text. The first piece carries how to make the text again.
    /// </summary>
    private (List<NewText> Texts, List<NewPath> Lines) RichTexts(PageItem item, PdfRect? box = null)
    {
        var (lines, x, baselines, sourceBox) = Placement(item, box);
        var angle = (item as TextLine)?.Angle ?? 0;
        var group = Guid.NewGuid().ToString("N")[..12];
        var (cos, sin) = (Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180));
        var origin = baselines.Count > 0 ? baselines[0] : 0;
        var texts = new List<NewText>();
        void Put(string words, TextStyle style, double along, double drop)
        {
            if (words.Trim().Length == 0)
            {
                return;
            }

            drop -= style.Rise;
            texts.Add(new NewText(words, style.StandardFont, style.DrawnSize, x + along * cos + drop * sin, origin + along * sin - drop * cos, style.Color)
            {
                FontOf = OwnFontFor(item, words, style)?.Object,
                Angle = angle,
                Group = group,
            });
        }

        // A bar along a piece of a line, from along to along + length, its middle rise above the baseline.
        var bars = new List<NewPath>();
        void Bar(double along, double length, double rise, double thickness, double drop, uint color)
        {
            (double X, double Y) P(double a, double up) => (x + a * cos + (drop - up) * sin, origin + a * sin - (drop - up) * cos);
            var corners = new[] { P(along, rise - thickness / 2), P(along + length, rise - thickness / 2), P(along + length, rise + thickness / 2), P(along, rise + thickness / 2) };
            bars.Add(new NewPath(
                [new PathSegment(SegmentKind.Move, corners[0].X, corners[0].Y), new PathSegment(SegmentKind.Line, corners[1].X, corners[1].Y),
                 new PathSegment(SegmentKind.Line, corners[2].X, corners[2].Y), new PathSegment(SegmentKind.Line, corners[3].X, corners[3].Y),
                 new PathSegment(SegmentKind.Close, 0, 0)], color, null, 0) { Group = group });
        }

        for (var i = 0; i < lines.Count && i < baselines.Count; i++)
        {
            var drop = origin - baselines[i];
            foreach (var (piece, n) in lines[i].Pieces.Select((p, n) => (p, n)))
            {
                var style = piece.Style;

                // Word draws its lines under the spaces between words, but not past the last word of a line.
                var reach = n == lines[i].Pieces.Count - 1 ? Advance(item, piece.Text.TrimEnd(), style, piece.Spread) : piece.Width;
                foreach (var (rise, thickness) in style.Lines())
                {
                    if (reach > 0)
                    {
                        Bar(piece.X, reach, rise + style.Rise, thickness, drop, style.Color);
                    }
                }

                if (style.LetterSpacing != 0)
                {
                    var along = piece.X;
                    foreach (var c in piece.Text)
                    {
                        Put(c.ToString(), style, along, drop);
                        along += Advance(item, c.ToString(), style, piece.Spread);
                    }
                }
                else if (style.WordSpacing != 0 || piece.Spread != 0)
                {
                    var along = piece.X;
                    foreach (var word in piece.Text.Split(' '))
                    {
                        Put(word, style, along, drop);
                        along += MeasureIn(item, word, style) + MeasureIn(item, " ", style) + style.WordSpacing + piece.Spread;
                    }
                }
                else
                {
                    Put(piece.Text, style, piece.X, drop);
                }
            }
        }

        if (texts.Count > 0 && NeedsSource(item, lines.Count))
        {
            var lineFactor = item switch
            {
                AddedText a => a.LineFactor,
                TextParagraph p => p.Step / p.First.Size,
                _ => AddedLineSpacing,
            };
            var source = new TextSource(RunsOf(item), ParagraphsOf(item), sourceBox, lineFactor) { Sizing = SizingOf(item), VAlign = VAlignOf(item) };
            texts[0] = texts[0] with { Source = source.Write() };
        }

        return (texts, bars);
    }
}
