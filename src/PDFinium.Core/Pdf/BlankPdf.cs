using System.Globalization;
using System.Text;

namespace PDFinium.Core.Pdf;

/// <summary>A new, empty PDF: one blank page to build a form on.</summary>
public static class BlankPdf
{
    /// <summary>US Letter, 8.5 x 11 inches.</summary>
    public static readonly (double Width, double Height) Letter = (612, 792);

    /// <summary>ISO A4, 210 x 297 mm.</summary>
    public static readonly (double Width, double Height) A4 = (595.28, 841.89);

    /// <summary>The usual paper where the user is: Letter in the US and Canada, A4 elsewhere.</summary>
    public static (double Width, double Height) LocalPaper()
    {
        var region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        return region is "US" or "CA" or "MX" or "PH" or "CL" or "CO" or "VE" ? Letter : A4;
    }

    public static byte[] Create(double width, double height, int pages = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pages, 1);
        var w = width.ToString("0.##", CultureInfo.InvariantCulture);
        var h = height.ToString("0.##", CultureInfo.InvariantCulture);
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{i + 3} 0 R"));
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{kids}] /Count {pages} >>",
        };
        for (var i = 0; i < pages; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << >> >>");
        }

        var sb = new StringBuilder("%PDF-1.7\n%âãÏÓ\n");
        var offsets = new List<int>();
        foreach (var (body, n) in objects.Select((b, n) => (b, n + 1)))
        {
            offsets.Add(Encoding.Latin1.GetByteCount(sb.ToString()));
            sb.Append(CultureInfo.InvariantCulture, $"{n} 0 obj\n{body}\nendobj\n");
        }

        var xref = Encoding.Latin1.GetByteCount(sb.ToString());
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f\r\n");
        foreach (var o in offsets)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n\r\n");
        }

        var id = Convert.ToHexString(Guid.NewGuid().ToByteArray());
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
