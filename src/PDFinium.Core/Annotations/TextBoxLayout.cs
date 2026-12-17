using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
using PDFinium.Pdfium;
using static PDFinium.Core.Forms.AppearanceBuilder;

namespace PDFinium.Core.Annotations;

/// <summary>
/// How a text box's words sit: in Helvetica, one line every 1.15 sizes, wrapped to a set width or
/// as wide as they are; in a set height or one as tall as they are, as page text is sized
/// (<see cref="Comment.Sizing"/>, <see cref="Comment.VAlign"/>). The page view and the saved
/// appearance both use this, so what is typed is what prints.
/// </summary>
public static class TextBoxLayout
{
    public const double Inset = 2;
    public const double DefaultWidth = 200;
    public const double DefaultSize = 12;
    public const double LineSpacing = 1.15;

    /// <summary>PDFinium's own entries: how the box is sized and aligned, which other viewers ignore.</summary>
    public const string SizingKey = "PDFiniumSizing";

    public const string VAlignKey = "PDFiniumVAlign";

    /// <summary>The lines: wrapped to a set width, or broken only where a new line was typed.</summary>
    public static List<string> Lines(Comment c) =>
        AppearanceBuilder.Wrap(FieldFont.Helvetica, c.Text, c.FontSize, DocumentSession.FitsWidth(c.Sizing) ? double.MaxValue : Math.Max(1, c.Rect.Right - c.Rect.Left - 2 * Inset));

    /// <summary>How tall the words are, with the box's inset.</summary>
    public static double Height(Comment c) => 2 * Inset + Math.Max(1, Lines(c).Count) * c.FontSize * LineSpacing;

    /// <summary>How wide the words are, with the box's inset: never less than a size, so an empty box can be seen.</summary>
    public static double Width(Comment c) =>
        2 * Inset + Math.Max(c.FontSize, Lines(c).Select(l => FontMetrics.Measure(FieldFont.Helvetica, l, c.FontSize)).DefaultIfEmpty(0).Max());

    /// <summary>
    /// The box on the page, from its left edge as placed: a set width or the words', a set height
    /// (taller if the words need more room, growing away from the aligned edge) or the words'
    /// (kept on the aligned edge of <see cref="Comment.Rect"/>).
    /// </summary>
    public static PdfRect Bounds(Comment c)
    {
        var area = DocumentSession.FitsWidth(c.Sizing) ? c.Rect with { Right = c.Rect.Left + Width(c) } : c.Rect;
        var height = Height(c);
        if (DocumentSession.FitsHeight(c.Sizing))
        {
            var top = DocumentSession.AnchoredTop(area, height, c.VAlign);
            return area with { Top = top, Bottom = top - height };
        }

        return DocumentSession.SetHeightBox(area, height, c.VAlign).Box;
    }

    /// <summary>Where the words' top is: the box's own, or lower in a set height with room to spare.</summary>
    public static double WordsTop(Comment c) =>
        DocumentSession.FitsHeight(c.Sizing) ? Bounds(c).Top : DocumentSession.SetHeightBox(DocumentSession.FitsWidth(c.Sizing) ? c.Rect with { Right = c.Rect.Left + Width(c) } : c.Rect, Height(c), c.VAlign).WordsTop;

    /// <summary>A box as tall as its words, where the words are now: fitting its height again keeps them in place.</summary>
    public static PdfRect WordsBox(Comment c)
    {
        var top = WordsTop(c);
        return Bounds(c) with { Top = top, Bottom = top - Height(c) };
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
        var y = WordsTop(c) - bounds.Bottom - Inset - size * ascent;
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
