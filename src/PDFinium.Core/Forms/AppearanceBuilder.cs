using System.Globalization;
using System.Text;

namespace PDFinium.Core.Forms;

/// <summary>An appearance stream's content plus the font resources it names.</summary>
public sealed record Appearance(byte[] Content, IReadOnlySet<string> Fonts)
{
    /// <summary>A picture the content draws as /Im0 (a signed signature field's signature).</summary>
    public PDFinium.Core.Annotations.ImageData? Image { get; init; }
}

/// <summary>
/// Draws field appearances as PDF content streams. Every field PDFinium writes carries these,
/// so viewers that don't build their own (macOS Preview, many phone apps) show the field exactly
/// as PDFinium does. Width and height are the widget's size in its own upright frame.
/// </summary>
public static class AppearanceBuilder
{
    public const double Padding = 2;
    public const double DefaultAutoSize = 12;
    private const string BorderColor = "0.55 0.55 0.55 RG";

    public static Appearance Text(FormField field, string text, double w, double h)
    {
        var s = new ContentWriter();
        Border(s, field, w, h);
        var size = TextSize(field, text, w, h);
        var font = FontMetrics.ResourceName(field.Font);
        s.Line("/Tx BMC").Line("q");
        s.Line($"{N(1)} {N(1)} {N(w - 2)} {N(h - 2)} re W n");
        if (text.Length > 0)
        {
            s.Line("BT").Line($"/{font} {N(size)} Tf 0 g");
            var lines = field.Multiline ? Wrap(field.Font, text, size, w - 2 * Padding) : [text];
            var (ascent, descent) = FontMetrics.Vertical(field.Font);
            var leading = size * 1.15;
            var y = field.Multiline
                ? h - Padding - size * ascent
                : (h - size * (ascent + descent)) / 2 + size * descent;
            var first = true;
            double lastX = 0;
            foreach (var line in lines)
            {
                var x = AlignX(field, line, size, w);
                if (first)
                {
                    s.Line($"{N(x)} {N(y)} Td");
                    first = false;
                }
                else
                {
                    s.Line($"{N(x - lastX)} {N(-leading)} Td");
                }

                lastX = x;
                s.Literal(line).Line(" Tj");
            }

            s.Line("ET");
        }

        s.Line("Q").Line("EMC");
        return s.Done(font);
    }

    public static Appearance CheckBox(FormField field, bool on, double w, double h)
    {
        var s = new ContentWriter();
        Border(s, field, w, h);
        return on && Mark(s, field.OnMark, w, h) ? s.Done("ZaDb") : s.Done();
    }

    /// <summary>
    /// Draws a check box's or radio button's mark, centred: the check as Acrobat's ZapfDingbats
    /// check (true, the font is used); a circle, cross, diamond, square or star as shapes, so they
    /// look the same in every viewer.
    /// </summary>
    private static bool Mark(ContentWriter s, char mark, double w, double h)
    {
        if (mark == '4')
        {
            // ZapfDingbats "4" is the check mark Acrobat itself uses (glyph a20, 846 wide, ~705 high).
            var size = Math.Min(w, h) * 0.8;
            var x = (w - size * 0.846) / 2;
            var y = (h - size * 0.705) / 2;
            s.Line("q").Line("BT").Line($"/ZaDb {N(size)} Tf 0 g").Line($"{N(x)} {N(y)} Td").Line("(4) Tj").Line("ET").Line("Q");
            return true;
        }

        var (cx, cy, side) = (w / 2, h / 2, MarkSide(w, h));
        s.Line("q 0 g 0 G");
        if (mark == 'l')
        {
            Circle(s, cx, cy, side / 2);
            s.Line("f");
        }
        else if (mark == '8')
        {
            var d = side / 2;
            s.Line($"{N(side * 0.15)} w 1 J");
            s.Line($"{N(cx - d)} {N(cy - d)} m {N(cx + d)} {N(cy + d)} l {N(cx - d)} {N(cy + d)} m {N(cx + d)} {N(cy - d)} l S");
        }
        else
        {
            var points = MarkPoints(mark, cx, cy, side);
            s.Line($"{N(points[0].X)} {N(points[0].Y)} m");
            foreach (var (x, y) in points.Skip(1))
            {
                s.Line($"{N(x)} {N(y)} l");
            }

            s.Line("h f");
        }

        s.Line("Q");
        return false;
    }

    /// <summary>How big a mark other than the check is: the side of the square it fills, 0.6 of the box.</summary>
    public static double MarkSide(double w, double h) => Math.Min(w, h) * 0.6;

    /// <summary>The corners of a square ('n'), diamond ('u') or five-pointed star ('H') mark around (cx, cy), y up.</summary>
    public static (double X, double Y)[] MarkPoints(char mark, double cx, double cy, double side)
    {
        var d = side / 2;
        return mark switch
        {
            'n' => [(cx - d, cy - d), (cx + d, cy - d), (cx + d, cy + d), (cx - d, cy + d)],
            'u' => [(cx, cy + d), (cx + d, cy), (cx, cy - d), (cx - d, cy)],
            _ => [.. Enumerable.Range(0, 10).Select(i =>
            {
                var radius = i % 2 == 0 ? d : d * 0.382;
                var angle = Math.PI / 2 + i * Math.PI / 5;
                return (cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));
            })],
        };
    }

    public static Appearance Radio(FormField field, bool on, double w, double h)
    {
        var s = new ContentWriter();
        var r = Math.Min(w, h) / 2;
        var cx = w / 2;
        var cy = h / 2;
        if (field.ShowBorder)
        {
            s.Line("1 g");
            Circle(s, cx, cy, r - 0.5);
            s.Line("f");
            s.Line(BorderColor).Line("1 w");
            Circle(s, cx, cy, r - 0.5);
            s.Line("S");
        }

        if (on && field.OnMark == 'l')
        {
            // The usual dot: half the button, as Chrome draws it.
            s.Line("0 g");
            Circle(s, cx, cy, r * 0.45);
            s.Line("f");
        }
        else if (on && Mark(s, field.OnMark, w, h))
        {
            return s.Done("ZaDb");
        }

        return s.Done();
    }

    /// <summary>Room on a dropdown's right for its arrow, which Chrome draws there and PDFinium shows on the page.</summary>
    public const double ArrowRoom = 13;

    public static Appearance Dropdown(FormField field, string value, double w, double h)
    {
        var copy = field.Clone();
        copy.Multiline = false;
        copy.FontSize = DropdownTextSize(field, value, w, h);
        return Text(copy, value, w, h);
    }

    /// <summary>A dropdown's text size: Auto fits the words in the room left of its arrow, as a single-line field's does.</summary>
    public static double DropdownTextSize(FormField field, string value, double w, double h)
    {
        var copy = field.Clone();
        copy.Multiline = false;
        return TextSize(copy, value, Math.Max(1, w - ArrowRoom), h);
    }

    /// <summary>A list box's text size: Auto is 12 points, as Acrobat and Chrome draw it; the list scrolls rather than shrinks.</summary>
    public static double ListSize(FormField field) => field.FontSize > 0 ? field.FontSize : DefaultAutoSize;

    /// <summary>
    /// The first option a list box shows: the top, or far enough down that the chosen option is the
    /// last row, so it can be seen. Saved as /TI, which Acrobat and Chrome start the list from.
    /// </summary>
    public static int ListTop(FormField field, string value, double h)
    {
        var rows = Math.Max(1, (int)Math.Floor((h - Padding) / (ListSize(field) * 1.15)));
        var index = field.Options.ToList().IndexOf(value);
        return index < rows ? 0 : index - rows + 1;
    }

    public static Appearance ListBox(FormField field, string value, double w, double h)
    {
        var s = new ContentWriter();
        Border(s, field, w, h);
        var size = ListSize(field);
        var font = FontMetrics.ResourceName(field.Font);
        var (ascent, _) = FontMetrics.Vertical(field.Font);
        var leading = size * 1.15;
        s.Line("/Tx BMC").Line("q").Line($"{N(1)} {N(1)} {N(w - 2)} {N(h - 2)} re W n");
        var top = h - Padding;
        foreach (var option in field.Options.Skip(ListTop(field, value, h)))
        {
            if (top - leading < 0)
            {
                break;
            }

            if (option == value)
            {
                // Acrobat's own selection colour, so a filled list looks the same everywhere.
                s.Line($"0.6 0.75 0.86 rg {N(1)} {N(top - leading)} {N(w - 2)} {N(leading)} re f");
            }

            s.Line("BT").Line($"/{font} {N(size)} Tf 0 g").Line($"{N(Padding)} {N(top - size * ascent - (leading - size) / 2)} Td");
            s.Literal(option).Line(" Tj").Line("ET");
            top -= leading;
        }

        s.Line("Q").Line("EMC");
        return s.Done(font);
    }

    public static Appearance Signature(FormField field, double w, double h)
    {
        var s = new ContentWriter();
        Border(s, field, w, h);
        if (field.SignatureImage is not { } image)
        {
            return s.Done();
        }

        var (x, y, dw, dh) = SignatureBox(image, w, h);
        s.Line($"q {N(dw)} 0 0 {N(dh)} {N(x)} {N(y)} cm /Im0 Do Q");
        return s.Done() with { Image = image };
    }

    /// <summary>Where a signature sits in a w by h field: as large as fits, kept in proportion, centred.</summary>
    public static (double X, double Y, double W, double H) SignatureBox(PDFinium.Core.Annotations.ImageData image, double w, double h)
    {
        var inset = Math.Min(2, Math.Min(w, h) / 10);
        var fit = Math.Min((w - inset * 2) / image.Width, (h - inset * 2) / image.Height);
        var (dw, dh) = (image.Width * fit, image.Height * fit);
        return ((w - dw) / 2, (h - dh) / 2, dw, dh);
    }

    /// <summary>How tall a line of a single-line field is, in sizes: Acrobat's, so Auto picks the size it does.</summary>
    private const double AutoLineFactor = 1.35;

    /// <summary>
    /// The size text is drawn at: the field's own, or for Auto the largest that fits, as Acrobat
    /// and Chrome size it. A single line is as large as the field's height allows, smaller if the
    /// words are wider than the field. Several lines start at 12 points, never larger, and shrink
    /// until the wrapped lines fit. Neither goes below 4 points.
    /// </summary>
    public static double TextSize(FormField field, string text, double w, double h)
    {
        if (field.FontSize > 0)
        {
            return field.FontSize;
        }

        if (field.Multiline)
        {
            return MultilineAutoSize(field.Font, text, w, h);
        }

        var size = (h - 2) / AutoLineFactor;
        var width = FontMetrics.Measure(field.Font, text, 1);
        if (width > 0)
        {
            size = Math.Min(size, (w - 2 * Padding) / width);
        }

        return Math.Max(4, size);
    }

    /// <summary>The largest size up to 12 at which the wrapped lines fit in the field, both across and down.</summary>
    private static double MultilineAutoSize(FieldFont font, string text, double w, double h)
    {
        var across = w - 2 * Padding;
        bool Fits(double size)
        {
            var lines = Wrap(font, text, size, across);
            return 2 * Padding + lines.Count * size * 1.15 <= h && lines.All(l => FontMetrics.Measure(font, l, size) <= across);
        }

        if (text.Length == 0 || Fits(DefaultAutoSize))
        {
            return DefaultAutoSize;
        }

        var (low, high) = (4.0, DefaultAutoSize);
        if (!Fits(low))
        {
            return low;
        }

        for (var i = 0; i < 12; i++)
        {
            var middle = (low + high) / 2;
            (low, high) = Fits(middle) ? (middle, high) : (low, middle);
        }

        return Math.Floor(low * 10) / 10;
    }

    public static List<string> Wrap(FieldFont font, string text, double size, double width) =>
        Wrap(t => FontMetrics.Measure(font, t, size), text, width);

    /// <summary>Words wrapped to <paramref name="width"/> as <paramref name="measure"/> measures them; a newline always breaks.</summary>
    public static List<string> Wrap(Func<string, double> measure, string text, double width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && measure(candidate) > width)
                {
                    lines.Add(line.ToString());
                    line.Clear().Append(word);
                }
                else
                {
                    line.Clear().Append(candidate);
                }
            }

            lines.Add(line.ToString());
        }

        return lines;
    }

    private static double AlignX(FormField field, string line, double size, double w) => field.Align switch
    {
        TextAlign.Center => (w - FontMetrics.Measure(field.Font, line, size)) / 2,
        TextAlign.Right => w - Padding - FontMetrics.Measure(field.Font, line, size),
        _ => Padding,
    };

    private static void Border(ContentWriter s, FormField field, double w, double h)
    {
        if (!field.ShowBorder)
        {
            return;
        }

        s.Line("1 g").Line($"0 0 {N(w)} {N(h)} re f");
        s.Line(BorderColor).Line("1 w").Line($"0.5 0.5 {N(w - 1)} {N(h - 1)} re S");
    }

    private static void Circle(ContentWriter s, double cx, double cy, double r)
    {
        const double k = 0.5523;
        var c = r * k;
        s.Line($"{N(cx + r)} {N(cy)} m");
        s.Line($"{N(cx + r)} {N(cy + c)} {N(cx + c)} {N(cy + r)} {N(cx)} {N(cy + r)} c");
        s.Line($"{N(cx - c)} {N(cy + r)} {N(cx - r)} {N(cy + c)} {N(cx - r)} {N(cy)} c");
        s.Line($"{N(cx - r)} {N(cy - c)} {N(cx - c)} {N(cy - r)} {N(cx)} {N(cy - r)} c");
        s.Line($"{N(cx + c)} {N(cy - r)} {N(cx + r)} {N(cy - c)} {N(cx + r)} {N(cy)} c");
    }

    /// <summary>A number as PDF writes it: invariant, at most 3 decimals, no exponent.</summary>
    public static string N(double value) =>
        Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private sealed class ContentWriter
    {
        private readonly MemoryStream _bytes = new();

        public ContentWriter Line(string text)
        {
            var b = Encoding.ASCII.GetBytes(text);
            _bytes.Write(b);
            _bytes.WriteByte((byte)'\n');
            return this;
        }

        public ContentWriter Literal(string text)
        {
            _bytes.Write(FontMetrics.Literal(text));
            return this;
        }

        public Appearance Done(params string[] fonts) => new(_bytes.ToArray(), new HashSet<string>(fonts));
    }
}
