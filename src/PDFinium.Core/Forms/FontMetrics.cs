using System.Text;

namespace PDFinium.Core.Forms;

/// <summary>
/// Glyph widths (1/1000 em) for the standard fonts PDFinium writes, from Adobe's published AFM
/// files, and the WinAnsi encoding they are written in. Used to place and wrap text in field
/// appearances the same way viewers will.
/// </summary>
public static class FontMetrics
{
    // Characters 32..126.
    private static readonly short[] Helvetica =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    private static readonly short[] Times =
    [
        250, 333, 408, 500, 500, 833, 778, 180, 333, 333, 500, 564, 250, 333, 250, 278,
        500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 278, 278, 564, 564, 564, 444,
        921, 722, 667, 667, 722, 611, 556, 722, 722, 333, 389, 722, 611, 889, 722, 722,
        556, 722, 667, 556, 611, 722, 722, 944, 722, 722, 611, 333, 278, 333, 469, 500,
        333, 444, 500, 444, 500, 444, 333, 500, 500, 278, 278, 500, 278, 778, 500, 500,
        500, 500, 333, 389, 278, 500, 500, 722, 500, 500, 444, 480, 200, 480, 541,
    ];

    private static readonly short[] HelveticaBold =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611,
        611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    ];

    private static readonly short[] TimesBold =
    [
        250, 333, 555, 500, 500, 1000, 833, 278, 333, 333, 500, 570, 250, 333, 250, 278,
        500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 570, 570, 570, 500,
        930, 722, 667, 722, 722, 667, 611, 778, 778, 389, 500, 778, 667, 944, 722, 778,
        611, 778, 722, 556, 667, 722, 722, 1000, 722, 722, 667, 333, 278, 333, 581, 500,
        333, 500, 556, 444, 556, 444, 333, 500, 556, 278, 333, 556, 278, 833, 556, 500,
        556, 556, 444, 389, 333, 556, 500, 722, 500, 500, 444, 394, 220, 394, 520,
    ];

    private static readonly short[] TimesItalic =
    [
        250, 333, 420, 500, 500, 833, 778, 214, 333, 333, 500, 675, 250, 333, 250, 278,
        500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 675, 675, 675, 500,
        920, 611, 611, 667, 722, 611, 611, 722, 722, 333, 444, 667, 556, 833, 667, 722,
        611, 722, 611, 500, 556, 722, 611, 833, 611, 556, 556, 389, 278, 389, 422, 500,
        333, 500, 500, 444, 500, 444, 278, 500, 500, 278, 278, 444, 278, 722, 500, 500,
        500, 500, 389, 389, 278, 500, 444, 667, 444, 444, 389, 400, 275, 400, 541,
    ];

    private static readonly short[] TimesBoldItalic =
    [
        250, 389, 555, 500, 500, 833, 778, 278, 333, 333, 500, 570, 250, 333, 250, 278,
        500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 570, 570, 570, 500,
        832, 667, 667, 667, 722, 667, 667, 722, 778, 389, 500, 667, 611, 889, 722, 722,
        611, 722, 667, 556, 611, 722, 667, 889, 667, 611, 611, 333, 278, 333, 570, 500,
        333, 500, 500, 444, 500, 444, 333, 500, 556, 278, 278, 500, 278, 778, 556, 500,
        500, 500, 389, 389, 278, 556, 444, 667, 500, 444, 389, 348, 220, 348, 570,
    ];

    public static string ResourceName(FieldFont font) => font switch
    {
        FieldFont.Times => "TiRo",
        FieldFont.Courier => "Cour",
        _ => "Helv",
    };

    public static string BaseFont(FieldFont font) => font switch
    {
        FieldFont.Times => "Times-Roman",
        FieldFont.Courier => "Courier",
        _ => "Helvetica",
    };

    public static FieldFont FromResourceName(string name) => name switch
    {
        "TiRo" or "Times-Roman" or "Times" => FieldFont.Times,
        "Cour" or "Courier" => FieldFont.Courier,
        _ => FieldFont.Helvetica,
    };

    public static double CharWidth(FieldFont font, char c)
    {
        if (font == FieldFont.Courier)
        {
            return 600;
        }

        var table = font == FieldFont.Times ? Times : Helvetica;
        return c is >= ' ' and <= '~' ? table[c - 32] : font == FieldFont.Times ? 500 : 556;
    }

    /// <summary>A character's width in a weight and slant of a family (Helvetica's oblique is as wide as its upright).</summary>
    public static double CharWidth(FieldFont font, bool bold, bool italic, char c)
    {
        var table = (font, bold, italic) switch
        {
            (FieldFont.Courier, _, _) => null,
            (FieldFont.Times, true, true) => TimesBoldItalic,
            (FieldFont.Times, true, false) => TimesBold,
            (FieldFont.Times, false, true) => TimesItalic,
            (FieldFont.Times, false, false) => Times,
            (_, true, _) => HelveticaBold,
            _ => Helvetica,
        };
        return table == null ? 600 : c is >= ' ' and <= '~' ? table[c - 32] : table['n' - 32];
    }

    /// <summary>Width of <paramref name="text"/> in points at <paramref name="size"/>, in a weight and slant.</summary>
    public static double Measure(FieldFont font, bool bold, bool italic, string text, double size)
    {
        double total = 0;
        foreach (var c in text)
        {
            total += CharWidth(font, bold, italic, c);
        }

        return total * size / 1000;
    }

    /// <summary>Width of <paramref name="text"/> in points at <paramref name="size"/>.</summary>
    public static double Measure(FieldFont font, string text, double size)
    {
        double total = 0;
        foreach (var c in text)
        {
            total += CharWidth(font, c);
        }

        return total * size / 1000;
    }

    /// <summary>Ascent and descent as fractions of the font size.</summary>
    public static (double Ascent, double Descent) Vertical(FieldFont font) => font switch
    {
        FieldFont.Times => (0.683, 0.217),
        FieldFont.Courier => (0.629, 0.157),
        _ => (0.718, 0.207),
    };

    private static readonly Encoding WinAnsiEncoding = CreateWinAnsi();

    private static Encoding CreateWinAnsi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
    }

    /// <summary>True when every character can be shown with the standard fonts.</summary>
    public static bool IsWinAnsi(string text) => WinAnsiEncoding.GetString(WinAnsiEncoding.GetBytes(text)) == text;

    /// <summary>A PDF literal string, WinAnsi encoded and escaped: (text).</summary>
    public static byte[] Literal(string text)
    {
        var bytes = WinAnsiEncoding.GetBytes(text);
        var output = new List<byte>(bytes.Length + 2) { (byte)'(' };
        foreach (var b in bytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\')
            {
                output.Add((byte)'\\');
            }

            output.Add(b);
        }

        output.Add((byte)')');
        return [.. output];
    }
}
