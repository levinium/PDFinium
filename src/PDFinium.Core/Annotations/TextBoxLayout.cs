using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using static PDFinium.Core.Forms.AppearanceBuilder;

namespace PDFinium.Core.Annotations;

/// <summary>
/// How a text box's words sit: wrapped to its width in Helvetica, one line every 1.15 sizes,
/// the box as tall as its lines. The page view and the saved appearance both use this, so
/// what is typed is what prints.
/// </summary>
public static class TextBoxLayout
{
    public const double Inset = 2;
    public const double DefaultWidth = 200;
    public const double DefaultSize = 12;
    public const double LineSpacing = 1.15;

    public static List<string> Lines(Comment c) =>
        AppearanceBuilder.Wrap(FieldFont.Helvetica, c.Text, c.FontSize, Math.Max(1, c.Rect.Right - c.Rect.Left - 2 * Inset));

    public static double Height(Comment c) => 2 * Inset + Math.Max(1, Lines(c).Count) * c.FontSize * LineSpacing;

    /// <summary>The box on the page: its top, left and width as placed, its height from its text.</summary>
    public static PdfRect Bounds(Comment c)
    {
        var height = Math.Max(Height(c), c.Rect.Top - c.Rect.Bottom);
        return new PdfRect(c.Rect.Left, c.Rect.Top - height, c.Rect.Right, c.Rect.Top);
    }

    /// <summary>The appearance stream: the lines in the box's colour, nothing else (no border, no fill).</summary>
    internal static PdfStream Appearance(Comment c)
    {
        var bounds = Bounds(c);
        var w = bounds.Right - bounds.Left;
        var h = bounds.Top - bounds.Bottom;
        var size = c.FontSize;
        var (ascent, _) = FontMetrics.Vertical(FieldFont.Helvetica);
        var content = new MemoryStream();
        void Line(string text) => content.Write(Encoding.ASCII.GetBytes(text + "\n"));

        Line("q");
        Line($"BT /Helv {N(size)} Tf {Rgb(c.Color)} rg");
        var y = h - Inset - size * ascent;
        var first = true;
        foreach (var line in Lines(c))
        {
            Line(first ? $"{N(Inset)} {N(y)} Td" : $"0 {N(-size * LineSpacing)} Td");
            first = false;
            content.Write(FontMetrics.Literal(line));
            Line(" Tj");
        }

        Line("ET");
        Line("Q");

        var helvetica = new PdfDict().Name("Type", "Font").Name("Subtype", "Type1").Name("BaseFont", "Helvetica").Name("Encoding", "WinAnsiEncoding");
        var dict = new PdfDict()
            .Name("Type", "XObject")
            .Name("Subtype", "Form")
            .Set("BBox", PdfArray.Numbers(0, 0, w, h))
            .Set("Resources", new PdfDict().Set("Font", new PdfDict().Set("Helv", helvetica)));
        return new PdfStream(dict, content.ToArray());
    }

    /// <summary>The default appearance string other viewers use to redraw the box.</summary>
    internal static string DefaultAppearance(Comment c) => $"/Helv {N(c.FontSize)} Tf {Rgb(c.Color)} rg";

    private static string Rgb(uint color) =>
        $"{N(((color >> 16) & 0xFF) / 255.0)} {N(((color >> 8) & 0xFF) / 255.0)} {N((color & 0xFF) / 255.0)}";
}
