using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>A piece of a laid-out line of rich text: its words, their look, where it starts and how wide it is.</summary>
public sealed record LaidPiece(string Text, TextStyle Style, double X, double Width);

/// <summary>A line of rich text as it is drawn: its pieces left to right, its width, and its largest size.</summary>
public sealed record LaidLine(IReadOnlyList<LaidPiece> Pieces, double Width, double Size)
{
    public string Text => string.Concat(Pieces.Select(p => p.Text));
}

/// <summary>
/// Rich text: the page's text and added text with words in more than one style. Text in one
/// style is kept as it always was (its words and one style); more than one style is kept as
/// runs, each drawn in its own font, size, weight, slant and colour.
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

    /// <summary>An item's words as the file draws them: by the looks its spans have.</summary>
    private IReadOnlyList<StyledRun> OwnRuns(PageItem item)
    {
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
    /// Gives an item new words in one or more styles, as one undo step. Words in one style are kept
    /// as words and a style (only what differs from the item's own look is recorded).
    /// </summary>
    public void EditRuns(PageItem item, IReadOnlyList<StyledRun> runs, string description = "Edit text")
    {
        var tidy = Tidy(runs);
        var text = string.Concat(tidy.Select(r => r.Text));
        if (tidy.Count == 0)
        {
            tidy = [new StyledRun("", EditOf(item).Runs?.FirstOrDefault()?.Style ?? StyleOf(item))];
        }

        var current = RunsOf(item);
        if (current.Count == tidy.Count && current.Zip(tidy).All(p => p.First == p.Second))
        {
            return;
        }

        Edit(item, e => OneStyle(item, e, tidy, text), description);
    }

    /// <summary>The edit for words in the given runs: plain words and a style when there is only one.</summary>
    private static ItemEdit OneStyle(PageItem item, ItemEdit e, IReadOnlyList<StyledRun> runs, string text)
    {
        if (runs.Count > 1)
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
    public void StyleRange(PageItem item, int from, int to, Func<TextStyle, TextStyle> change, string description)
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

        EditRuns(item, result, description);
    }

    /// <summary>
    /// A whole-item style change (font, size, bold, italic or colour) made to text in more than
    /// one style: each run takes the parts that changed, and keeps the rest of its look.
    /// </summary>
    private ItemEdit CarryStyle(PageItem item, ItemEdit before, ItemEdit after)
    {
        var runs = before.Runs;
        if (runs == null && after.Runs == null && before.IsEmpty && OwnRuns(item) is { Count: > 1 } own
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

        return mapped.Count > 1 ? after with { Runs = mapped, Text = string.Concat(mapped.Select(r => r.Text)) } : after with { Runs = null, Text = mapped.FirstOrDefault()?.Text ?? "" };
    }

    /// <summary>How wide words are in a look: in one of the item's own fonts when it has that look and the letters.</summary>
    public double MeasureIn(PageItem item, string text, TextStyle style) =>
        OwnFontFor(item, text, style) is { } own
            ? text.Sum(c => own.Advances.GetValueOrDefault(c)) * style.Size
            : FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, style.Size);

    /// <summary>
    /// Rich text laid out: a line of text as one line, wrapping text wrapped to its width (or to
    /// <paramref name="box"/>'s), as <see cref="AppearanceBuilder.Wrap(Func{string, double}, string, double)"/> wraps words.
    /// </summary>
    public List<LaidLine> LayOut(PageItem item, PdfRect? box = null)
    {
        var runs = RunsOf(item);
        var text = string.Concat(runs.Select(r => r.Text));
        if (item is TextLine)
        {
            text = text.ReplaceLineEndings(" ");
        }

        // The run each letter is in.
        var styleAt = new TextStyle[text.Length];
        var at = 0;
        foreach (var run in runs)
        {
            for (var i = 0; i < run.Text.Length && at < styleAt.Length; i++)
            {
                styleAt[at++] = run.Style;
            }
        }

        LaidLine Line(int start, int end)
        {
            var pieces = new List<LaidPiece>();
            var x = 0.0;
            var i = start;
            while (i < end)
            {
                var j = i + 1;
                while (j < end && styleAt[j] == styleAt[i])
                {
                    j++;
                }

                var words = text[i..j];
                var width = MeasureIn(item, words, styleAt[i]);
                pieces.Add(new LaidPiece(words, styleAt[i], x, width));
                x += width;
                i = j;
            }

            var size = pieces.Count > 0 ? pieces.Max(p => p.Style.Size) : (runs.Count > 0 ? runs[0].Style.Size : 12);
            return new LaidLine(pieces, x, size);
        }

        double Width(int start, int end) => Line(start, end).Width;

        if (item is TextLine || !item.Wraps)
        {
            return [Line(0, text.Length)];
        }

        var size0 = runs.Max(r => r.Style.Size);
        var limit = Math.Max(size0, (box ?? EditOf(item).Bounds ?? item.Bounds).Width);
        return [.. WrapRanges(text, Width, limit).Select(r => Line(r.Start, r.End))];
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
            var lineStart = p;
            var lineEnd = p; // The end of the words on the line so far.
            var any = false;
            var w = p;
            while (true)
            {
                var space = text.IndexOf(' ', w, paraEnd - w);
                var wordEnd = space < 0 ? paraEnd : space;
                if (any && measure(lineStart, wordEnd) > width)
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
            if (newline < 0)
            {
                break;
            }

            p = newline + 1;
        }

        return lines;
    }

    /// <summary>The distance between two baselines of rich wrapping text, for a line whose largest size is <paramref name="size"/>.</summary>
    private double StepFor(PageItem item, double size) =>
        item is TextParagraph p ? p.Step * size / p.First.Size : size * AddedLineSpacing;

    /// <summary>Where each line's baseline falls, top first, for rich wrapping text whose box's top is <paramref name="top"/>.</summary>
    private List<double> Baselines(PageItem item, IReadOnlyList<LaidLine> lines, double top)
    {
        var result = new List<double>();
        if (lines.Count == 0)
        {
            return result;
        }

        var first = lines[0];
        var family = first.Pieces.Count > 0 ? first.Pieces.MaxBy(p => p.Style.Size)!.Style.Family : FieldFont.Helvetica;
        double y;
        if (item is TextParagraph para)
        {
            y = top - (para.Bounds.Top - para.First.Y) * first.Size / para.First.Size;
        }
        else
        {
            var (ascent, _) = FontMetrics.Vertical(family);
            y = top - (StepFor(item, first.Size) - first.Size) / 2 - first.Size * ascent;
        }

        result.Add(y);
        for (var i = 1; i < lines.Count; i++)
        {
            y -= StepFor(item, lines[i].Size);
            result.Add(y);
        }

        return result;
    }

    /// <summary>Where rich wrapping text sits if its box is <paramref name="box"/>: that top, left and width, as tall as its lines.</summary>
    private PdfRect RichBoundsAt(PageItem item, PdfRect box)
    {
        var lines = LayOut(item, box);
        var baselines = Baselines(item, lines, box.Top);
        var last = lines.Count > 0 ? lines[^1] : null;
        var (_, descent) = FontMetrics.Vertical(last?.Pieces.FirstOrDefault()?.Style.Family ?? FieldFont.Helvetica);
        var bottom = baselines.Count > 0 ? baselines[^1] - descent * (last?.Size ?? 12) - (StepFor(item, last?.Size ?? 12) - (last?.Size ?? 12)) / 2 : box.Top - 12;
        return new PdfRect(box.Left, Math.Min(bottom, box.Top - 1), box.Right, box.Top);
    }

    /// <summary>A line of the file's text in more than one style: how wide and tall it is drawn now.</summary>
    private PdfRect RichLineBounds(TextLine line)
    {
        var laid = LayOut(line)[0];
        var ascent = laid.Pieces.Count > 0 ? laid.Pieces.Max(p => FontMetrics.Vertical(p.Style.Family).Ascent * p.Style.Size) : line.Bounds.Top - line.Y;
        var descent = laid.Pieces.Count > 0 ? laid.Pieces.Max(p => FontMetrics.Vertical(p.Style.Family).Descent * p.Style.Size) : line.Y - line.Bounds.Bottom;
        return new PdfRect(line.Bounds.Left, line.Y - descent, line.Bounds.Left + Math.Max(4, laid.Width), line.Y + ascent);
    }

    /// <summary>The words to draw for rich text: each piece of each line in its own look, from the baselines given.</summary>
    private List<NewText> RichTexts(PageItem item, IReadOnlyList<LaidLine> lines, IReadOnlyList<double> baselines, double x, double angle = 0)
    {
        var group = Guid.NewGuid().ToString("N")[..12];
        var texts = new List<NewText>();
        for (var i = 0; i < lines.Count && i < baselines.Count; i++)
        {
            foreach (var piece in lines[i].Pieces.Where(p => p.Text.Trim().Length > 0))
            {
                var (cos, sin) = (Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180));
                texts.Add(new NewText(piece.Text, piece.Style.StandardFont, piece.Style.Size, x + piece.X * cos, baselines[i] + piece.X * sin, piece.Style.Color)
                {
                    FontOf = OwnFontFor(item, piece.Text, piece.Style)?.Object,
                    Angle = angle,
                    Group = group,
                });
            }
        }

        return texts;
    }
}
