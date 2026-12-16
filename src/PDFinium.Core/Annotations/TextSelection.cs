using System.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core.Annotations;

/// <summary>
/// Picking text on a page the way a reader drags across it: the character under the pointer,
/// the lines a range of characters covers, and the words themselves. Characters are in
/// PDFium's text order, which follows the reading order on almost every page.
/// </summary>
public static class TextSelection
{
    private static bool Visible(PageChar c) => c.Box.Right > c.Box.Left && c.Box.Top > c.Box.Bottom && !char.IsWhiteSpace((char)Math.Min(c.CodePoint, 0xFFFF));

    /// <summary>
    /// The character at a point (user space), or the nearest one on the same line, or the
    /// nearest within <paramref name="reach"/> points. -1 when there is no text nearby.
    /// </summary>
    public static int CharAt(IReadOnlyList<PageChar> chars, double x, double y, double reach = 24)
    {
        var best = -1;
        var bestDistance = double.MaxValue;
        var onLine = -1;
        var lineDistance = double.MaxValue;
        for (var i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (!Visible(c))
            {
                continue;
            }

            var b = c.Box;
            if (x >= b.Left - 0.5 && x <= b.Right + 0.5 && y >= b.Bottom - 1 && y <= b.Top + 1)
            {
                return i;
            }

            var dx = x < b.Left ? b.Left - x : x > b.Right ? x - b.Right : 0;
            var dy = y < b.Bottom ? b.Bottom - y : y > b.Top ? y - b.Top : 0;
            if (dy <= 2 && dx < lineDistance)
            {
                (onLine, lineDistance) = (i, dx);
            }

            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d < bestDistance)
            {
                (best, bestDistance) = (i, d);
            }
        }

        return onLine >= 0 ? onLine : bestDistance <= reach ? best : -1;
    }

    /// <summary>The character whose box holds the point (user space), within a point or so; -1 off the text.</summary>
    public static int CharUnder(IReadOnlyList<PageChar> chars, double x, double y)
    {
        for (var i = 0; i < chars.Count; i++)
        {
            var b = chars[i].Box;
            if (Visible(chars[i]) && x >= b.Left - 1.5 && x <= b.Right + 1.5 && y >= b.Bottom - 1.5 && y <= b.Top + 1.5)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The word around a character: the run of characters up to the spaces either side.</summary>
    public static (int From, int To) WordAt(IReadOnlyList<PageChar> chars, int index)
    {
        static bool InWord(PageChar c) => c.CodePoint > 0x20 && !char.IsWhiteSpace((char)Math.Min(c.CodePoint, 0xFFFF)) && c.CodePoint is not ('\r' or '\n');
        var from = index;
        var to = index;
        while (from > 0 && InWord(chars[from - 1]))
        {
            from--;
        }

        while (to < chars.Count - 1 && InWord(chars[to + 1]))
        {
            to++;
        }

        // Trailing punctuation isn't part of the word: "example.com," links without the comma.
        while (to > from && char.IsPunctuation((char)Math.Min(chars[to].CodePoint, 0xFFFF)) && chars[to].CodePoint is not ('/' or ')'))
        {
            to--;
        }

        return (from, to);
    }

    /// <summary>One rectangle per line for the characters from <paramref name="from"/> to <paramref name="to"/>, either order.</summary>
    public static List<PdfRect> Lines(IReadOnlyList<PageChar> chars, int from, int to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var lines = new List<PdfRect>();
        PdfRect? line = null;
        for (var i = Math.Max(0, from); i <= to && i < chars.Count; i++)
        {
            var c = chars[i];
            if (!Visible(c))
            {
                continue;
            }

            var b = c.Box;
            var middle = (b.Bottom + b.Top) / 2;
            if (line is { } l && middle >= l.Bottom && middle <= l.Top && b.Left >= l.Left - (l.Top - l.Bottom))
            {
                line = new PdfRect(Math.Min(l.Left, b.Left), Math.Min(l.Bottom, b.Bottom), Math.Max(l.Right, b.Right), Math.Max(l.Top, b.Top));
            }
            else
            {
                if (line is { } done)
                {
                    lines.Add(done);
                }

                line = b;
            }
        }

        if (line is { } last)
        {
            lines.Add(last);
        }

        return lines;
    }

    /// <summary>The words from <paramref name="from"/> to <paramref name="to"/>, spaces tidied.</summary>
    public static string Text(IReadOnlyList<PageChar> chars, int from, int to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var text = new StringBuilder();
        for (var i = Math.Max(0, from); i <= to && i < chars.Count; i++)
        {
            text.Append(Glyph(chars[i].CodePoint));
        }

        return Tidy(text.ToString());
    }

    /// <summary>The words inside marked-up lines (for comments read from a file).</summary>
    public static string TextIn(IReadOnlyList<PageChar> chars, IReadOnlyList<PdfRect> quads)
    {
        var text = new StringBuilder();
        var inside = false;
        foreach (var c in chars)
        {
            var x = (c.Box.Left + c.Box.Right) / 2;
            var y = (c.Box.Bottom + c.Box.Top) / 2;
            var hit = quads.Any(q => x >= q.Left - 1 && x <= q.Right + 1 && y >= q.Bottom - 1 && y <= q.Top + 1);
            if (hit)
            {
                text.Append(Glyph(c.CodePoint));
            }
            else if (inside)
            {
                text.Append(' ');
            }

            inside = hit;
        }

        return Tidy(text.ToString());
    }

    private static string Glyph(int codePoint) =>
        codePoint is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? " " : char.ConvertFromUtf32(codePoint);

    private static string Tidy(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
