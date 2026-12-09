using System.Text;
using System.Text.RegularExpressions;
using PDFinium.Pdfium;

namespace PDFinium.Core.Forms;

/// <summary>A field the detector proposes, in view space (points, origin top-left).</summary>
public sealed record DetectedField(FieldKind Kind, ViewRect Rect, string Label, bool Multiline = false, string? Group = null, string? Export = null);

/// <summary>Everything found on one page.</summary>
public sealed record DetectionResult(IReadOnlyList<DetectedField> Fields, bool LooksScanned);

/// <summary>
/// Finds where a form's blanks are: underscore and dotted runs, drawn lines, empty boxes and
/// table cells, check box and circle glyphs or shapes. Each proposal gets a kind and a label
/// from the text around it. Works on what is drawn, so a scanned page (one big image) yields
/// nothing and is reported as such.
/// </summary>
public static partial class FieldDetector
{
    private const double Tol = 2;

    private enum TokKind { Word, Blank, Box, Circle }

    private sealed record Tok(TokKind Kind, string Text, ViewRect Rect, double Size);

    private readonly record struct Seg(double Pos, double A, double B)
    {
        public double Length => B - A;
    }

    private sealed record Cell(ViewRect Rect, List<Tok> Words, bool HasOther);

    private sealed record Candidate(int Priority, DetectedField Field);

    public static DetectionResult Detect(PageContent content, PageGeometry geometry, IEnumerable<ViewRect>? existing = null)
    {
        var page = new ViewRect(0, 0, geometry.Width, geometry.Height);
        ViewRect ToView(PdfRect r)
        {
            var (x1, y1) = geometry.ToView(r.Left, r.Bottom);
            var (x2, y2) = geometry.ToView(r.Right, r.Top);
            return ViewRect.FromCorners(x1, y1, x2, y2);
        }

        var toks = Tokenize(content.Chars, ToView);
        var words = toks.Where(t => t.Kind == TokKind.Word).ToList();
        if (!toks.Any(t => t.Kind == TokKind.Word) && content.Images.Select(ToView).Sum(r => r.Width * r.Height) > 0.5 * page.Width * page.Height)
        {
            return new DetectionResult([], LooksScanned: true);
        }

        var (hs, vs, circles) = ReadPaths(content.Paths, ToView);
        var cells = FindCells(hs, vs, toks, page);

        // Small empty squares are check boxes, whether drawn or typed as a glyph.
        var squares = cells.Where(c => c.Words.Count == 0 && !c.HasOther && IsSquare(c.Rect)).Select(c => Inset(c.Rect, 0.5)).ToList();
        cells.RemoveAll(c => c.Words.Count == 0 && !c.HasOther && IsSquare(c.Rect));

        var candidates = new List<Candidate>();
        candidates.AddRange(Choices(toks, squares, circles, words));
        foreach (var blank in toks.Where(t => t.Kind == TokKind.Blank))
        {
            var lineY = blank.Text.StartsWith('_') ? blank.Rect.CenterY : blank.Rect.Bottom;
            if (Blank(blank.Rect.X, blank.Rect.Right, lineY, toks, hs, page, isRule: false) is { } f)
            {
                candidates.Add(new Candidate(1, f));
            }
        }

        foreach (var line in FreeLines(hs, cells))
        {
            foreach (var (a, b) in Uncovered(line, words))
            {
                if (Blank(a, b, line.Pos, toks, hs, page, isRule: true) is { } f)
                {
                    candidates.Add(new Candidate(2, f));
                }
            }
        }

        candidates.AddRange(CellFields(cells, words, page));

        var taken = (existing ?? []).ToList();
        var result = new List<DetectedField>();
        foreach (var c in candidates.OrderBy(c => c.Priority))
        {
            var r = c.Field.Rect;
            if (r.X < -1 || r.Y < -1 || r.Right > page.Width + 1 || r.Bottom > page.Height + 1 || taken.Any(t => Overlap(t, r) > 0.3))
            {
                continue;
            }

            taken.Add(r);
            result.Add(c.Field);
        }

        // Reading order: top to bottom, then left to right on a line.
        result.Sort((p, q) => Math.Abs(p.Rect.Y - q.Rect.Y) < 4 ? p.Rect.X.CompareTo(q.Rect.X) : p.Rect.Y.CompareTo(q.Rect.Y));
        return new DetectionResult(result, LooksScanned: false);
    }

    // ---- Text -------------------------------------------------------------------------------

    private static readonly HashSet<int> BoxGlyphs = [0x2610, 0x25A1, 0x25A2, 0x274F, 0x2750, 0x2751, 0x2752, 0x25FB, 0x25FD, 0xF06F, 0xF071, 0xF072, 0xF0A8];
    private static readonly HashSet<int> CircleGlyphs = [0x25CB, 0x25EF, 0x26AA, 0xF0A1];

    private static List<Tok> Tokenize(IReadOnlyList<PageChar> chars, Func<PdfRect, ViewRect> toView)
    {
        var toks = new List<Tok>();
        var text = new StringBuilder();
        var rects = new List<ViewRect>();
        double size = 0;
        var underscore = false;

        void Flush()
        {
            if (rects.Count > 0)
            {
                if (underscore)
                {
                    if (rects.Count >= 3)
                    {
                        toks.Add(new Tok(TokKind.Blank, text.ToString(), Union(rects), size));
                    }
                }
                else
                {
                    SplitDots(text.ToString(), rects, size, toks);
                }
            }

            text.Clear();
            rects.Clear();
        }

        foreach (var c in chars)
        {
            if (c.Generated || c.CodePoint <= 32 || c.CodePoint == 0xA0 || (c.CodePoint < 0x10000 && char.IsWhiteSpace((char)c.CodePoint)))
            {
                Flush();
                continue;
            }

            var r = toView(c.Box);
            if (r.Width <= 0 && r.Height <= 0)
            {
                continue;
            }

            var fs = c.FontSize > 2 ? c.FontSize : Math.Max(r.Height, 8);
            if (BoxGlyphs.Contains(c.CodePoint) || CircleGlyphs.Contains(c.CodePoint))
            {
                Flush();
                toks.Add(new Tok(BoxGlyphs.Contains(c.CodePoint) ? TokKind.Box : TokKind.Circle, "", Square(r), fs));
                continue;
            }

            var isUnderscore = c.CodePoint == '_';
            if (rects.Count > 0)
            {
                var prev = rects[^1];
                var gap = r.X - prev.Right;
                var sameLine = isUnderscore || underscore || Math.Abs(r.CenterY - prev.CenterY) <= 0.5 * Math.Max(r.Height, prev.Height);
                if (isUnderscore != underscore || gap > 0.25 * Math.Max(fs, size) || r.X < prev.X - 1 || !sameLine)
                {
                    Flush();
                }
            }

            if (rects.Count == 0)
            {
                underscore = isUnderscore;
                size = fs;
            }

            text.Append(char.ConvertFromUtf32(c.CodePoint));
            rects.Add(r);
        }

        Flush();
        return toks;
    }

    /// <summary>A word with a run of five or more dots (a leader to write on) splits around it.</summary>
    private static void SplitDots(string text, List<ViewRect> rects, double size, List<Tok> toks)
    {
        // One rect per UTF-16 unit is not guaranteed for surrogates; map by code point.
        var points = new List<string>();
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            points.Add(char.ConvertFromUtf32(char.ConvertToUtf32(text, i)));
        }

        if (points.Count != rects.Count)
        {
            toks.Add(new Tok(TokKind.Word, text, Union(rects), size));
            return;
        }

        var start = 0;
        while (start < points.Count)
        {
            var dots = points[start] is "." or "…";
            var end = start;
            while (end < points.Count && (points[end] is "." or "…") == dots)
            {
                end++;
            }

            var run = rects.GetRange(start, end - start);
            var runText = string.Concat(points.GetRange(start, end - start));
            var dotCount = points.Skip(start).Take(end - start).Sum(p => p == "…" ? 3 : 1);
            if (dots && dotCount >= 5)
            {
                toks.Add(new Tok(TokKind.Blank, runText, Union(run), size));
            }
            else if (toks.Count > 0 && toks[^1].Kind == TokKind.Word && start > 0 && !(points[start - 1] is "." or "…" && dotCountBefore(start) >= 5))
            {
                var last = toks[^1];
                toks[^1] = last with { Text = last.Text + runText, Rect = Union([last.Rect, .. run]) };
            }
            else
            {
                toks.Add(new Tok(TokKind.Word, runText, Union(run), size));
            }

            start = end;
        }

        int dotCountBefore(int index)
        {
            var n = 0;
            for (var i = index - 1; i >= 0 && points[i] is "." or "…"; i--)
            {
                n += points[i] == "…" ? 3 : 1;
            }

            return n;
        }
    }

    // ---- Paths ------------------------------------------------------------------------------

    private static (List<Seg> Hs, List<Seg> Vs, List<ViewRect> Circles) ReadPaths(IReadOnlyList<PagePath> paths, Func<PdfRect, ViewRect> toView)
    {
        var hs = new List<Seg>();
        var vs = new List<Seg>();
        var circles = new List<ViewRect>();
        foreach (var path in paths)
        {
            var b = toView(path.Bounds);
            if (path.HasCurves)
            {
                var side = Math.Max(b.Width, b.Height);
                if (path.Stroke && side is >= 6 and <= 22 && b.Width / Math.Max(b.Height, 0.1) is >= 0.8 and <= 1.25)
                {
                    circles.Add(b);
                }

                continue;
            }

            if (path.Stroke)
            {
                foreach (var l in path.Lines)
                {
                    var r = toView(new PdfRect(Math.Min(l.X1, l.X2), Math.Min(l.Y1, l.Y2), Math.Max(l.X1, l.X2), Math.Max(l.Y1, l.Y2)));
                    if (r.Height <= 1 && r.Width >= 3)
                    {
                        hs.Add(new Seg(r.CenterY, r.X, r.Right));
                    }
                    else if (r.Width <= 1 && r.Height >= 3)
                    {
                        vs.Add(new Seg(r.CenterX, r.Y, r.Bottom));
                    }
                }
            }
            else if (path.Fill)
            {
                // Filled hairline rectangles: how Word and many generators draw rules and borders.
                if (b.Height <= 3 && b.Width >= 8)
                {
                    hs.Add(new Seg(b.CenterY, b.X, b.Right));
                }
                else if (b.Width <= 3 && b.Height >= 8)
                {
                    vs.Add(new Seg(b.CenterX, b.Y, b.Bottom));
                }
            }
        }

        return (Merge(hs), Merge(vs), circles);
    }

    /// <summary>Joins segments on one line that touch or overlap.</summary>
    private static List<Seg> Merge(List<Seg> segs)
    {
        var result = new List<Seg>();
        foreach (var cluster in Cluster(segs.OrderBy(s => s.Pos).ToList()))
        {
            var pos = cluster.Average(s => s.Pos);
            Seg? cur = null;
            foreach (var s in cluster.OrderBy(s => s.A))
            {
                if (cur is { } c && s.A <= c.B + Tol)
                {
                    cur = c with { B = Math.Max(c.B, s.B) };
                }
                else
                {
                    if (cur != null)
                    {
                        result.Add(cur.Value);
                    }

                    cur = new Seg(pos, s.A, s.B);
                }
            }

            if (cur != null)
            {
                result.Add(cur.Value);
            }
        }

        return result;
    }

    private static IEnumerable<List<Seg>> Cluster(List<Seg> sorted)
    {
        var i = 0;
        while (i < sorted.Count)
        {
            var j = i + 1;
            while (j < sorted.Count && sorted[j].Pos - sorted[i].Pos <= 2.5)
            {
                j++;
            }

            yield return sorted.GetRange(i, j - i);
            i = j;
        }
    }

    // ---- Boxes and table cells --------------------------------------------------------------

    private static bool Covers(List<Seg> segs, double pos, double a, double b) =>
        segs.Any(s => Math.Abs(s.Pos - pos) <= Tol && s.A <= a + Tol && s.B >= b - Tol);

    /// <summary>
    /// The smallest rectangles the horizontal and vertical lines close. A cell that spans
    /// several columns (no line between them) comes out whole.
    /// </summary>
    private static List<Cell> FindCells(List<Seg> hs, List<Seg> vs, List<Tok> toks, ViewRect page)
    {
        var rects = new HashSet<(int, int, int, int)>();
        var found = new List<ViewRect>();
        foreach (var top in hs)
        {
            foreach (var left in vs)
            {
                if (left.Pos < top.A - Tol || left.Pos > top.B - 5 || left.A > top.Pos + Tol || left.B < top.Pos + 5)
                {
                    continue;
                }

                foreach (var bottom in hs.Where(h => h.Pos > top.Pos + 5 && h.Pos <= left.B + Tol && h.A <= left.Pos + Tol && h.B >= left.Pos + 4).OrderBy(h => h.Pos))
                {
                    var right = vs.Where(v => v.Pos > left.Pos + 5 && v.Pos <= Math.Min(top.B, bottom.B) + Tol
                                              && Covers(vs, v.Pos, top.Pos, bottom.Pos)
                                              && Covers(hs, top.Pos, left.Pos, v.Pos) && Covers(hs, bottom.Pos, left.Pos, v.Pos))
                        .Select(v => (double?)v.Pos).Min();
                    if (right is { } x2)
                    {
                        var r = new ViewRect(left.Pos, top.Pos, x2 - left.Pos, bottom.Pos - top.Pos);
                        if (rects.Add(((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom))))
                        {
                            found.Add(r);
                        }

                        break;
                    }
                }
            }
        }

        var cells = new List<Cell>();
        foreach (var r in found)
        {
            // A frame around other boxes, or around most of the page, is not a field.
            if (r.Width * r.Height > 0.7 * page.Width * page.Height
                || found.Any(o => o != r && o.X >= r.X - 0.5 && o.Y >= r.Y - 0.5 && o.Right <= r.Right + 0.5 && o.Bottom <= r.Bottom + 0.5 && o.Width * o.Height < r.Width * r.Height - 1))
            {
                continue;
            }

            var inside = toks.Where(t => r.Contains(t.Rect.CenterX, t.Rect.CenterY)).ToList();
            cells.Add(new Cell(r, inside.Where(t => t.Kind == TokKind.Word).ToList(), inside.Any(t => t.Kind != TokKind.Word)));
        }

        return cells;
    }

    [GeneratedRegex(@"\b(name|first|last|middle|address|street|city|state|zip|postal|country|phone|mobile|cell|fax|e-?mail|date|dob|birth|age|sex|gender|title|company|organi[sz]ation|employer|occupation|signature|sign|amount|total|account|number|no\.?|id|ssn|relationship|school|grade|contact|emergency|comments?|notes?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FieldWords();

    private static IEnumerable<Candidate> CellFields(List<Cell> cells, List<Tok> words, ViewRect page)
    {
        foreach (var cell in cells)
        {
            var r = cell.Rect;
            if (cell.HasOther)
            {
                continue;
            }

            if (cell.Words.Count == 0)
            {
                if (r.Width >= 20 && r.Height >= 11)
                {
                    var label = TableLabel(cell, cells);
                    if (label.Length == 0)
                    {
                        label = BlankLabel(r, words);
                    }

                    yield return Text(Inset(r, 1.5), label, 3);
                }

                continue;
            }

            // A heading over empty cells (a column) or beside one (a row) labels them; it gets no field itself.
            if (cells.Any(c => c.Words.Count == 0 && !c.HasOther
                               && ((Math.Abs(c.Rect.Y - r.Bottom) <= Tol && c.Rect.X < r.Right - 2 && c.Rect.Right > r.X + 2)
                                   || (Math.Abs(c.Rect.X - r.Right) <= Tol && c.Rect.Y < r.Bottom - 2 && c.Rect.Bottom > r.Y + 2))))
            {
                continue;
            }

            var text = Join(cell.Words);
            var wb = Union(cell.Words.Select(w => w.Rect));
            var belowFree = r.Bottom - wb.Bottom;
            var rightFree = r.Right - wb.Right;
            if (belowFree >= 12 && wb.Bottom - r.Y <= 0.5 * r.Height && wb.Height < 0.5 * r.Height)
            {
                // A caption at the top of a box, with room to write under it.
                yield return Text(new ViewRect(r.X + 1.5, wb.Bottom + 1, r.Width - 3, r.Bottom - wb.Bottom - 2.5), text, 3);
            }
            else if (rightFree >= 50 && r.Height >= 11 && wb.X - r.X < 0.4 * r.Width && (text.TrimEnd().EndsWith(':') || FieldWords().IsMatch(text)))
            {
                // "Name:" at the left of a box, with room to the right.
                yield return Text(new ViewRect(wb.Right + 4, r.Y + 1.5, r.Right - wb.Right - 5.5, r.Height - 3), text, 3);
            }
        }
    }

    /// <summary>
    /// For an empty table cell: the row's heading and the column's heading, found by walking
    /// left and up through cells that touch. A separate box nearby is not part of the table,
    /// so it never lends its heading.
    /// </summary>
    private static string TableLabel(Cell cell, List<Cell> cells)
    {
        Cell? Walk(Func<Cell, Cell?> next)
        {
            var cur = next(cell);
            for (var guard = 0; cur != null && cur.Words.Count == 0 && guard < 200; guard++)
            {
                cur = next(cur);
            }

            return cur is { Words.Count: > 0 } ? cur : null;
        }

        var row = Walk(c => cells.FirstOrDefault(o => Math.Abs(o.Rect.Right - c.Rect.X) <= Tol && o.Rect.Y < c.Rect.CenterY && o.Rect.Bottom > c.Rect.CenterY));
        var col = Walk(c => cells.FirstOrDefault(o => Math.Abs(o.Rect.Bottom - c.Rect.Y) <= Tol && o.Rect.X < c.Rect.CenterX && o.Rect.Right > c.Rect.CenterX));
        var parts = new[] { row, col }.Where(c => c != null).Select(c => Join(c!.Words)).Where(t => t.Length > 0);
        return Clean(string.Join(" ", parts));
    }

    // ---- Lines ------------------------------------------------------------------------------

    /// <summary>Horizontal lines, minus the parts that are edges of boxes or cells.</summary>
    private static IEnumerable<Seg> FreeLines(List<Seg> hs, List<Cell> cells)
    {
        foreach (var h in hs)
        {
            var edges = cells.Select(c => c.Rect)
                .Where(r => Math.Abs(r.Y - h.Pos) <= Tol || Math.Abs(r.Bottom - h.Pos) <= Tol)
                .Select(r => (r.X, r.Right)).ToList();
            foreach (var (a, b) in Subtract(h.A, h.B, edges, pad: Tol))
            {
                if (b - a >= 30)
                {
                    yield return new Seg(h.Pos, a, b);
                }
            }
        }
    }

    /// <summary>The parts of a line not taken by text written on it (an underlined heading is all text).</summary>
    private static IEnumerable<(double A, double B)> Uncovered(Seg line, List<Tok> words)
    {
        var on = words.Where(w => w.Rect.Right > line.A && w.Rect.X < line.B && w.Rect.Bottom >= line.Pos - 4 && w.Rect.Y < line.Pos)
            .Select(w => (w.Rect.X, w.Rect.Right)).ToList();
        return Subtract(line.A, line.B, on, pad: 3).Where(p => p.B - p.A >= 30);
    }

    private static List<(double A, double B)> Subtract(double a, double b, List<(double A, double B)> cuts, double pad)
    {
        var pieces = new List<(double, double)> { (a, b) };
        foreach (var (ca, cb) in cuts)
        {
            var next = new List<(double, double)>();
            foreach (var (pa, pb) in pieces)
            {
                if (cb + pad <= pa || ca - pad >= pb)
                {
                    next.Add((pa, pb));
                    continue;
                }

                if (ca - pad > pa)
                {
                    next.Add((pa, ca - pad));
                }

                if (cb + pad < pb)
                {
                    next.Add((cb + pad, pb));
                }
            }

            pieces = next;
        }

        return pieces;
    }

    /// <summary>A text field written on a line from x=a to x=b whose baseline is at y.</summary>
    private static DetectedField? Blank(double a, double b, double y, List<Tok> toks, List<Seg> hs, ViewRect page, bool isRule)
    {
        var words = toks.Where(t => t.Kind == TokKind.Word).ToList();
        if (b - a < 24)
        {
            return null;
        }

        // Room above: up to the nearest text or line that overlaps it.
        var above = toks.Where(w => w.Rect.Right > a && w.Rect.X < b && w.Rect.Bottom <= y - 1).Select(w => w.Rect.Bottom)
            .Concat(hs.Where(h => h.B > a && h.A < b && h.Pos < y - 1).Select(h => h.Pos))
            .DefaultIfEmpty(double.NegativeInfinity).Max();
        var height = double.IsNegativeInfinity(above) ? 18 : Math.Clamp(y - above - 1.5, 9, 22);
        var rect = new ViewRect(a, y - height, b - a, height - 0.5);

        // A rule across the page separates sections, unless a label on its left asks for an answer.
        if (isRule && b - a >= 0.75 * page.Width && LeftLabel(rect, words, null, maxGap: 160).Length == 0)
        {
            return null;
        }

        var label = BlankLabel(rect, words);

        return Text(rect, label, 0).Field;
    }

    // ---- Check boxes and radio buttons ------------------------------------------------------

    [GeneratedRegex(@"^\s*(yes|no|y|n|true|false)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex YesNo();

    private static IEnumerable<Candidate> Choices(List<Tok> toks, List<ViewRect> squares, List<ViewRect> circles, List<Tok> words)
    {
        var boxes = toks.Where(t => t.Kind == TokKind.Box).Select(t => t.Rect).Concat(squares).ToList();
        var radios = toks.Where(t => t.Kind == TokKind.Circle).Select(t => t.Rect).Concat(circles).ToList();

        // Two check boxes on one line labelled Yes and No answer one question: a radio pair.
        var boxLabels = boxes.ToDictionary(b => b, b => RightLabel(b, words, toks));
        foreach (var line in SameLine(boxes))
        {
            if (line.Count == 2 && line.All(b => YesNo().IsMatch(boxLabels[b])))
            {
                foreach (var b in line)
                {
                    boxes.Remove(b);
                    radios.Add(b);
                }
            }
        }

        foreach (var b in boxes)
        {
            yield return new Candidate(0, new DetectedField(FieldKind.CheckBox, b, boxLabels[b]));
        }

        var grouped = new HashSet<ViewRect>();
        var groups = SameLine(radios).Where(g => g.Count > 1).ToList();
        grouped.UnionWith(groups.SelectMany(g => g));

        // Options listed one under another.
        foreach (var column in radios.Where(r => !grouped.Contains(r)).GroupBy(r => Math.Round(r.X / 4)).Select(g => g.OrderBy(r => r.Y).ToList()))
        {
            var run = new List<ViewRect>();
            foreach (var r in column)
            {
                if (run.Count > 0 && r.Y - run[^1].Bottom > 22)
                {
                    groups.Add(run);
                    run = [];
                }

                run.Add(r);
            }

            if (run.Count > 0)
            {
                groups.Add(run);
            }
        }

        foreach (var g in groups)
        {
            var first = g[0];
            var question = Clean(LeftLabel(first, words, toks, maxGap: 200));
            if (question.Length == 0 || g.Count == 1)
            {
                question = g.Count == 1 ? RightLabel(first, words, toks) : Clean(AboveLabel(Union(g), words, 24));
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < g.Count; i++)
            {
                var export = RightLabel(g[i], words, toks);
                if (export.Length == 0 || !used.Add(export))
                {
                    export = $"Choice{i + 1}";
                    used.Add(export);
                }

                yield return new Candidate(0, new DetectedField(FieldKind.Radio, g[i], export, Group: question, Export: export));
            }
        }
    }

    private static IEnumerable<List<ViewRect>> SameLine(List<ViewRect> rects)
    {
        foreach (var line in rects.OrderBy(r => r.CenterY).ThenBy(r => r.X).Aggregate(new List<List<ViewRect>>(), (acc, r) =>
                 {
                     if (acc.Count > 0 && Math.Abs(acc[^1][0].CenterY - r.CenterY) <= 3)
                     {
                         acc[^1].Add(r);
                     }
                     else
                     {
                         acc.Add([r]);
                     }

                     return acc;
                 }))
        {
            yield return line.OrderBy(r => r.X).ToList();
        }
    }

    // ---- Labels -----------------------------------------------------------------------------

    /// <summary>The label of a blank: text to its left on the line, else a caption under it, else above.</summary>
    private static string BlankLabel(ViewRect r, List<Tok> words)
    {
        var left = LeftLabel(r, words, null, maxGap: 160);
        if (left.Length > 0)
        {
            return Clean(left);
        }

        var below = words.Where(w => w.Rect.Y >= r.Bottom - 2 && w.Rect.Y <= r.Bottom + 14 && w.Rect.CenterX > r.X - 4 && w.Rect.CenterX < r.Right + 4).ToList();
        if (below.Count > 0)
        {
            return Clean(Join(FirstLine(below)));
        }

        return Clean(AboveLabel(r, words, 16));
    }

    private static string AboveLabel(ViewRect r, List<Tok> words, double within)
    {
        var above = words.Where(w => w.Rect.Bottom <= r.Y + 2 && w.Rect.Bottom >= r.Y - within && w.Rect.Right > r.X && w.Rect.X < r.Right).ToList();
        if (above.Count == 0)
        {
            return "";
        }

        var lowest = above.Max(w => w.Rect.Bottom);
        return Join(above.Where(w => lowest - w.Rect.Bottom < 4).ToList());
    }

    /// <summary>Words on the same line ending just left of <paramref name="r"/>, back to a gap or another blank.</summary>
    private static string LeftLabel(ViewRect r, List<Tok> words, List<Tok>? stops, double maxGap)
    {
        var line = words.Where(w => w.Rect.Right <= r.X + 3 && w.Rect.CenterY >= r.Y - 3 && w.Rect.CenterY <= r.Bottom + 4)
            .OrderByDescending(w => w.Rect.Right).ToList();
        if (line.Count == 0 || r.X - line[0].Rect.Right > maxGap)
        {
            return "";
        }

        var picked = new List<Tok> { line[0] };
        foreach (var w in line.Skip(1))
        {
            var prev = picked[^1];
            if (prev.Rect.X - w.Rect.Right > 1.2 * prev.Size || picked.Count >= 6 || w.Text.EndsWith(':')
                || (stops?.Any(s => s.Kind != TokKind.Word && s.Rect.X >= w.Rect.Right - 1 && s.Rect.Right <= prev.Rect.X + 1 && Math.Abs(s.Rect.CenterY - w.Rect.CenterY) < 6) ?? false))
            {
                break;
            }

            picked.Add(w);
        }

        picked.Reverse();
        return Join(picked);
    }

    /// <summary>Words just right of a check box or radio button.</summary>
    private static string RightLabel(ViewRect r, List<Tok> words, List<Tok>? stops = null)
    {
        var line = words.Where(w => w.Rect.X >= r.Right - 1 && w.Rect.CenterY >= r.Y - 3 && w.Rect.CenterY <= r.Bottom + 3)
            .OrderBy(w => w.Rect.X).ToList();
        if (line.Count == 0 || line[0].Rect.X - r.Right > 25)
        {
            return Clean(LeftLabel(r, words, stops, maxGap: 25));
        }

        var picked = new List<Tok> { line[0] };
        foreach (var w in line.Skip(1))
        {
            var prev = picked[^1];
            if (w.Rect.X - prev.Rect.Right > 1.2 * prev.Size || picked.Count >= 8
                || (stops?.Any(s => s.Kind != TokKind.Word && s.Rect.X >= prev.Rect.Right - 1 && s.Rect.Right <= w.Rect.X + 1 && Math.Abs(s.Rect.CenterY - w.Rect.CenterY) < 6) ?? false))
            {
                break;
            }

            picked.Add(w);
        }

        return Clean(Join(picked));
    }

    private static List<Tok> FirstLine(List<Tok> words)
    {
        var top = words.Min(w => w.Rect.Y);
        return words.Where(w => w.Rect.Y - top < 4).ToList();
    }

    /// <summary>Words in reading order: lines (by vertical overlap) top to bottom, each left to right.</summary>
    private static string Join(List<Tok> words)
    {
        var lines = new List<List<Tok>>();
        foreach (var w in words.OrderBy(w => w.Rect.Y))
        {
            var line = lines.FirstOrDefault(l => w.Rect.CenterY > l[0].Rect.Y && w.Rect.CenterY < l[0].Rect.Bottom);
            if (line == null)
            {
                lines.Add([w]);
            }
            else
            {
                line.Add(w);
            }
        }

        return string.Join(" ", lines.SelectMany(l => l.OrderBy(w => w.Rect.X)).Select(w => w.Text));
    }

    private static string Clean(string label)
    {
        label = label.Trim().TrimEnd(':', '*', '-', ' ').Trim();
        var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Take(8));
    }

    // ---- Kinds ------------------------------------------------------------------------------

    [GeneratedRegex(@"\bdate\b|\bdob\b|d\.o\.b|\bbirth\s*date\b|\bdate\s+of\s+birth\b|\bbirthday\b", RegexOptions.IgnoreCase)]
    private static partial Regex DateWords();

    [GeneratedRegex(@"\bsign(ature)?s?\b|\bsigned\b|\binitials?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SignatureWords();

    [GeneratedRegex(@"\b(comments?|notes?|explain|describe|description|additional|remarks|details|reason)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LongTextWords();

    private static Candidate Text(ViewRect r, string label, int priority)
    {
        var kind = DateWords().IsMatch(label) ? FieldKind.Date : SignatureWords().IsMatch(label) ? FieldKind.Signature : FieldKind.Text;
        var multiline = kind == FieldKind.Text && (r.Height >= 40 || (r.Height >= 28 && LongTextWords().IsMatch(label)));
        return new Candidate(priority, new DetectedField(kind, r, label, multiline));
    }

    // ---- Geometry ---------------------------------------------------------------------------

    private static ViewRect Union(IEnumerable<ViewRect> rects)
    {
        double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
        foreach (var r in rects)
        {
            x1 = Math.Min(x1, r.X); y1 = Math.Min(y1, r.Y);
            x2 = Math.Max(x2, r.Right); y2 = Math.Max(y2, r.Bottom);
        }

        return new ViewRect(x1, y1, x2 - x1, y2 - y1);
    }

    private static ViewRect Square(ViewRect r)
    {
        var side = Math.Max(r.Width, r.Height);
        return new ViewRect(r.CenterX - side / 2, r.CenterY - side / 2, side, side);
    }

    private static bool IsSquare(ViewRect r) => r.Width is >= 6 and <= 24 && r.Width / r.Height is >= 0.75 and <= 1.33;

    private static ViewRect Inset(ViewRect r, double by) => new(r.X + by, r.Y + by, r.Width - 2 * by, r.Height - 2 * by);

    /// <summary>Overlap area as a share of the smaller rectangle.</summary>
    private static double Overlap(ViewRect p, ViewRect q)
    {
        var w = Math.Min(p.Right, q.Right) - Math.Max(p.X, q.X);
        var h = Math.Min(p.Bottom, q.Bottom) - Math.Max(p.Y, q.Y);
        if (w <= 0 || h <= 0)
        {
            return 0;
        }

        return w * h / Math.Max(Math.Min(p.Width * p.Height, q.Width * q.Height), 1);
    }
}
