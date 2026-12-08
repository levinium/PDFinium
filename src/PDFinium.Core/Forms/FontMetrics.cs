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
