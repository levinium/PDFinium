using System.Globalization;
using System.Text;

namespace PDFinium.Tests;

/// <summary>Builds small test PDFs by hand, so tests depend on no sample files.</summary>
internal static class SamplePdf
{
    /// <summary>
    /// A PDF with one page per entry in <paramref name="rotations"/> (Letter size, a line of text
    /// each). <paramref name="extraObjects"/> are appended as-is and may be referenced from
    /// <paramref name="catalogExtra"/> or <paramref name="pageExtra"/>; numbering starts after the pages.
    /// </summary>
    public static byte[] Create(
        int[]? rotations = null,
        bool xrefStream = false,
        string catalogExtra = "",
        Func<int, string>? pageExtra = null,
        string[]? extraObjects = null,
        Func<int, string>? content = null,
        string fontsExtra = "",
        string resourcesExtra = "")
    {
        rotations ??= [0];
        var objects = new List<string>();
        var pageCount = rotations.Length;

        // 1 catalog, 2 pages, 3 font, 4.. pages, then contents, then extras.
        var firstPage = 4;
        var firstContent = firstPage + pageCount;
        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{firstPage + i} 0 R"));
        objects.Add($"<< /Type /Catalog /Pages 2 0 R {catalogExtra} >>");
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} /MediaBox [0 0 612 792] >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < pageCount; i++)
        {
            var rotate = rotations[i] == 0 ? "" : $"/Rotate {rotations[i]}";
            objects.Add($"<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R {fontsExtra} >> {resourcesExtra} >> /Contents {firstContent + i} 0 R {rotate} {pageExtra?.Invoke(i) ?? ""} >>");
        }

        for (var i = 0; i < pageCount; i++)
        {
            var text = content?.Invoke(i) ?? $"BT /F1 24 Tf 72 700 Td (Page {i + 1}) Tj ET";
            objects.Add($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        }

        objects.AddRange(extraObjects ?? []);

        var output = new MemoryStream();
        Write(output, "%PDF-1.7\n%âãÏÓ\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write(output, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var size = objects.Count + 1;
        if (!xrefStream)
        {
            var xref = output.Position;
            var sb = new StringBuilder($"xref\n0 {size}\n0000000000 65535 f\r\n");
            foreach (var o in offsets)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n\r\n");
            }

            sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} /Root 1 0 R /ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>] >>\nstartxref\n{xref}\n%%EOF\n");
            Write(output, sb.ToString());
        }
        else
        {
            var self = size;
            var xref = output.Position;
            offsets.Add(xref);
            var rows = new MemoryStream();
            rows.Write([0, 0, 0, 0, 0, 0xFF, 0xFF]);
            foreach (var o in offsets)
            {
                rows.Write([1, (byte)(o >> 24), (byte)(o >> 16), (byte)(o >> 8), (byte)o, 0, 0]);
            }

            var data = rows.ToArray();
            Write(output, $"{self} 0 obj\n<< /Type /XRef /Size {self + 1} /W [1 4 2] /Root 1 0 R /Length {data.Length} >>\nstream\n");
            output.Write(data);
            Write(output, $"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n");
        }

        return output.ToArray();
    }

    private static void Write(Stream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));
}
