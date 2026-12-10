using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PDFinium.Core;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Redaction takes what is under the marked areas out of the saved file, not just out of sight.</summary>
public partial class RedactTests
{
    /// <summary>Every stream of the file, inflated where it can be, with the file's own bytes: everything a reader could dig out.</summary>
    private static string Everything(byte[] file)
    {
        var all = new StringBuilder(Encoding.Latin1.GetString(file));
        foreach (Match m in StreamData().Matches(Encoding.Latin1.GetString(file)))
        {
            try
            {
                using var input = new ZLibStream(new MemoryStream(Encoding.Latin1.GetBytes(m.Groups[1].Value)), CompressionMode.Decompress);
                using var output = new MemoryStream();
                input.CopyTo(output);
                all.Append(Encoding.Latin1.GetString(output.ToArray()));
            }
            catch (InvalidDataException)
            {
            }
        }

        return all.ToString();
    }

    /// <summary>Whether the words are anywhere in the file, as plain or hex string bytes.</summary>
    private static bool Holds(byte[] file, string words)
    {
        var everything = Everything(file);
        return everything.Contains(words, StringComparison.Ordinal)
            || everything.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes(words)), StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"stream\r?\n(.*?)endstream", RegexOptions.Singleline)]
    private static partial Regex StreamData();

    private static string Pdf(Func<int, string> content, string[]? extra = null, string resources = "")
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-redact-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: content, extraObjects: extra, resourcesExtra: resources));
        return path;
    }

    private static async Task<uint> ColorAt(DocumentSession doc, int x, int y)
    {
        var pixels = new byte[612 * 792 * 4];
        await doc.Pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
        var at = ((792 - y) * 612 + x) * 4;
        return ((uint)pixels[at + 2] << 16) | ((uint)pixels[at + 1] << 8) | pixels[at];
    }

    [Fact]
    public async Task Words_under_a_mark_are_taken_out_of_the_saved_file()
    {
        var path = Pdf(_ => "BT /F1 24 Tf 72 700 Td (Secret 12345 Public) Tj ET");
        try
        {
            Assert.True(Holds(File.ReadAllBytes(path), "12345")); // The search finds it before.
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.SetRedactionMarks([new RedactionMark(0, new PdfRect(150, 690, 212, 725))], "Mark");
                Assert.Equal(1, await doc.ApplyRedactionsAsync());
                var words = string.Join(" ", (await doc.TextLinesAsync(0)).Select(l => l.Text.Trim()));
                Assert.Contains("Secret", words);
                Assert.Contains("Public", words);
                Assert.DoesNotContain("123", words);
                Assert.Equal(0x000000u, await ColorAt(doc, 180, 705));

                doc.Undo.Undo();
                await Task.Delay(200, TestContext.Current.CancellationToken);
                Assert.Contains(await doc.TextLinesAsync(0), l => l.Text.Contains("12345"));
                doc.Undo.Redo();
                await Task.Delay(200, TestContext.Current.CancellationToken);
                await doc.SaveAsync();
            }

            var saved = File.ReadAllBytes(path);
            Assert.False(Holds(saved, "12345"));
            Assert.True(Holds(saved, "Public"));
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = (await doc.TextLinesAsync(0)).Single(l => l.Text.Contains("Public"));
                Assert.InRange(line.Bounds.Left, 212, 230); // Still where it was.
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Picture_pixels_under_a_mark_are_blacked_out_and_the_old_picture_is_gone()
    {
        // A 10 x 10 red picture (no compression), drawn 100 points square.
        var pixels = string.Concat(Enumerable.Repeat("C12233", 100));
        var image = $"<< /Type /XObject /Subtype /Image /Width 10 /Height 10 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length {pixels.Length + 1} >>\nstream\n{pixels}>\nendstream";
        var path = Pdf(_ => "q 100 0 0 100 100 100 cm /Im1 Do Q BT /F1 12 Tf 300 300 Td (Elsewhere) Tj ET", [image], "/XObject << /Im1 6 0 R >>");
        try
        {
            Assert.Contains(pixels[..120], Encoding.Latin1.GetString(File.ReadAllBytes(path)), StringComparison.OrdinalIgnoreCase);
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(0xC12233u, await ColorAt(doc, 120, 150));
                doc.SetRedactionMarks([new RedactionMark(0, new PdfRect(90, 90, 150, 210))], "Mark");
                await doc.ApplyRedactionsAsync();
                Assert.Equal(0x000000u, await ColorAt(doc, 120, 150));
                Assert.Equal(0xC12233u, await ColorAt(doc, 180, 150));
                await doc.SaveAsync();
            }

            var saved = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            Assert.DoesNotContain(pixels[..120], saved, StringComparison.OrdinalIgnoreCase);
            Assert.True(Holds(File.ReadAllBytes(path), "Elsewhere"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Words_inside_a_form_object_are_taken_out_too()
    {
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 400 100] /Resources << /Font << /F1 3 0 R >> >> /Length 42 >>\nstream\nBT /F1 18 Tf 10 40 Td (Account 9876) Tj ET\nendstream";
        var path = Pdf(_ => "q 1 0 0 1 72 500 cm /Fm1 Do Q", [form], "/XObject << /Fm1 6 0 R >>");
        try
        {
            Assert.True(Holds(File.ReadAllBytes(path), "9876"));
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.SetRedactionMarks([new RedactionMark(0, new PdfRect(72, 500, 472, 600))], "Mark");
                await doc.ApplyRedactionsAsync();
                await doc.SaveAsync();
            }

            var saved = File.ReadAllBytes(path);
            Assert.False(Holds(saved, "9876"));
            Assert.False(Holds(saved, "Account"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
