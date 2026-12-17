using System.Globalization;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// Words for the top and bottom of pages: left, centre and right at each edge. They can hold
/// {page}, {pages}, {date} and {bates}, filled in for each page.
/// </summary>
public sealed record HeaderFooter
{
    public string TopLeft { get; init; } = "";
    public string TopCenter { get; init; } = "";
    public string TopRight { get; init; } = "";
    public string BottomLeft { get; init; } = "";
    public string BottomCenter { get; init; } = "";
    public string BottomRight { get; init; } = "";

    public TextStyle Style { get; init; } = new(FieldFont.Helvetica, 10, false, false, 0);

    /// <summary>From the page's edge to the words, in points.</summary>
    public double Margin { get; init; } = 36;

    /// <summary>The {page} number the first of the pages gets.</summary>
    public int FirstNumber { get; init; } = 1;

    public string BatesPrefix { get; init; } = "";
    public long BatesStart { get; init; } = 1;
    public int BatesDigits { get; init; } = 6;
    public string BatesSuffix { get; init; } = "";

    public bool IsEmpty => new[] { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight }.All(string.IsNullOrWhiteSpace);

    public bool UsesBates => new[] { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight }.Any(s => s.Contains("{bates}", StringComparison.OrdinalIgnoreCase));

    /// <summary>A slot's words for the <paramref name="nth"/> of the pages (from 0), of <paramref name="total"/> in the document.</summary>
    public string Fill(string slot, int nth, int total, DateTime date) => slot
        .Replace("{page}", (FirstNumber + nth).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{pages}", (FirstNumber - 1 + total).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{date}", date.ToString("d", CultureInfo.CurrentCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{bates}", Bates(nth), StringComparison.OrdinalIgnoreCase);

    public string Bates(int nth) =>
        BatesPrefix + (BatesStart + nth).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(BatesDigits, 1, 12), '0') + BatesSuffix;
}

public sealed partial class DocumentSession
{
    /// <summary>
    /// Puts a header and footer on <paramref name="pages"/> (in order: {page} and {bates} count
    /// along them) as added text, one undo step. Turned pages are left out.
    /// </summary>
    /// <returns>How many pages got them.</returns>
    public int AddHeaderFooter(HeaderFooter spec, IReadOnlyList<int> pages, DateTime date)
    {
        var upright = pages.Where(p => p >= 0 && p < Pages.Count && Pages[p].Geometry.Rotate == 0).ToList();
        if (spec.IsEmpty || upright.Count == 0)
        {
            return 0;
        }

        var style = spec.Style;
        using var group = Undo.Group(spec.UsesBates && spec.TopLeft + spec.TopCenter + spec.TopRight + spec.BottomLeft + spec.BottomCenter + spec.BottomRight == "{bates}"
            ? "Add Bates numbers" : "Add header and footer");
        for (var nth = 0; nth < upright.Count; nth++)
        {
            var page = upright[nth];
            var box = Pages[page].Geometry.CropBox;
            var top = box.Top - spec.Margin;
            var bottom = box.Bottom + spec.Margin + style.Size;
            (string Slot, double Y, int Align)[] slots =
            [
                (spec.TopLeft, top, -1), (spec.TopCenter, top, 0), (spec.TopRight, top, 1),
                (spec.BottomLeft, bottom, -1), (spec.BottomCenter, bottom, 0), (spec.BottomRight, bottom, 1),
            ];
            foreach (var (slot, y, align) in slots)
            {
                var text = spec.Fill(slot, nth, Pages.Count, date).Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                // A little wider than the words, so they never wrap.
                var measured = FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, style.Size);
                var x = align switch
                {
                    < 0 => box.Left + spec.Margin,
                    0 => (box.Left + box.Right - measured) / 2,
                    _ => box.Right - spec.Margin - measured,
                };
                AddText(page, x, y, measured + style.Size * 0.5, text, style, TextSizing.AutoWidth);
            }
        }

        return upright.Count;
    }
}
