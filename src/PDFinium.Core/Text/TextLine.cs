using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.Core.Text;

/// <summary>
/// A line of text on a page that can be edited as one: neighbouring text objects on the same
/// baseline in the same font, size and colour.
/// </summary>
/// <param name="Objects">The text objects it is made of, by their index on the page.</param>
/// <param name="X">Where its baseline starts.</param>
/// <param name="Family">The standard font closest to its own: Helvetica, Times or Courier.</param>
public sealed record TextLine(
    int PageIndex, IReadOnlyList<int> Objects, string Text, PdfRect Bounds, double X, double Y, double Size,
    FieldFont Family, bool Bold, bool Italic, uint Color)
{
    /// <summary>The standard PDF font the edited words are drawn in.</summary>
    public string StandardFont => (Family, Bold, Italic) switch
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
        var lines = new List<TextLine>();
        List<TextRun> current = [];
        foreach (var run in runs.Where(r => r.Upright && r.RenderMode == 0 && r.Size > 0.5 && r.Text.Trim().Length > 0))
        {
            if (current.Count > 0 && !Continues(current[^1], run))
            {
                lines.Add(Make(pageIndex, current));
                current = [];
            }

            current.Add(run);
        }

        if (current.Count > 0)
        {
            lines.Add(Make(pageIndex, current));
        }

        return lines;
    }

    private static bool Continues(TextRun last, TextRun next) =>
        next.FontName == last.FontName && next.Color == last.Color
        && Math.Abs(next.Size - last.Size) < 0.05 * last.Size
        && Math.Abs(next.Y - last.Y) < 0.2 * last.Size
        && next.Bounds.Left >= last.Bounds.Left
        && next.Bounds.Left - last.Bounds.Right < 1.5 * last.Size;

    private static TextLine Make(int pageIndex, List<TextRun> runs)
    {
        var text = new System.Text.StringBuilder(runs[0].Text);
        for (var i = 1; i < runs.Count; i++)
        {
            var gap = runs[i].Bounds.Left - runs[i - 1].Bounds.Right;
            if (gap > 0.15 * runs[i].Size && !char.IsWhiteSpace(text[^1]) && !char.IsWhiteSpace(runs[i].Text[0]))
            {
                text.Append(' ');
            }

            text.Append(runs[i].Text);
        }

        var first = runs[0];
        var name = first.FontName;
        var lower = name.ToLowerInvariant();

        // PDF font flags: 1 fixed pitch, 2 serif, 64 italic.
        var family = lower.Contains("courier") || lower.Contains("mono") || lower.Contains("consola") || (first.FontFlags & 1) != 0 ? FieldFont.Courier
            : lower.Contains("times") || lower.Contains("serif") && !lower.Contains("sans") || lower.Contains("georgia") || lower.Contains("garamond")
              || lower.Contains("cambria") || lower.Contains("book") || ((first.FontFlags & 2) != 0 && !lower.Contains("sans")) ? FieldFont.Times
            : FieldFont.Helvetica;
        var bold = first.FontWeight >= 600 || lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") || lower.Contains("semibold");
        var italic = first.ItalicAngle != 0 || (first.FontFlags & 64) != 0 || lower.Contains("italic") || lower.Contains("oblique");
        var bounds = new PdfRect(runs.Min(r => r.Bounds.Left), runs.Min(r => r.Bounds.Bottom), runs.Max(r => r.Bounds.Right), runs.Max(r => r.Bounds.Top));
        return new TextLine(pageIndex, [.. runs.Select(r => r.Index)], text.ToString().TrimEnd(), bounds, first.X, first.Y, first.Size, family, bold, italic, first.Color);
    }
}
