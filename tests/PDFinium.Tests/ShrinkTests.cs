using System.Text;
using PDFinium.Core;
using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Tests;

/// <summary>Smaller copies: tight packing, and pictures scaled to the size they are shown at.</summary>
public class ShrinkTests
{
    private const int Side = 800;

    /// <summary>One page with an 800-pixel photo-like picture shown one inch wide, and long plain text.</summary>
    private static string Pdf()
    {
        var pixels = new byte[Side * Side * 3];
        var random = new Random(7);
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var i = (y * Side + x) * 3;
                pixels[i] = (byte)Math.Clamp(200 + random.Next(-12, 12), 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(x * 255 / Side + random.Next(-12, 12), 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(40 + random.Next(-12, 12), 0, 255);
            }
        }

        var packed = PdfStreams.Compress(pixels);
        var image = $"<< /Type /XObject /Subtype /Image /Width {Side} /Height {Side} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {packed.Length} >>\nstream\n"
            + Encoding.Latin1.GetString(packed) + "\nendstream";
        var text = string.Concat(Enumerable.Range(0, 300).Select(i => $"BT /F1 6 Tf 72 {100 + (i % 80) * 7} Td (Line {i} of the plain text that is stored without any compression) Tj ET\n"));
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-shrink-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            content: _ => "q 72 0 0 72 300 600 cm /Im1 Do Q\n" + text,
            resourcesExtra: "/XObject << /Im1 6 0 R >>",
            extraObjects: [image]));
        return path;
    }

    private static (int Width, string Filter) Picture(string path)
    {
        using var source = PdfSource.Open(File.ReadAllBytes(path));
        var xobjects = source.Get<DictionaryToken>(source.Get<DictionaryToken>(source.Pages[0].Dict, "Resources")!, "XObject")!;
        var stream = source.Get<StreamToken>(xobjects, "Im1")!;
        return (((NumericToken)stream.StreamDictionary.Data["Width"]).Int, ((NameToken)stream.StreamDictionary.Data["Filter"]).Data);
    }

    [Fact]
    public async Task Pictures_are_scaled_to_the_size_they_are_shown_at()
    {
        var path = Pdf();
        var copy = path + ".small.pdf";
        try
        {
            Assert.Equal((Side, "FlateDecode"), Picture(path));
            await using var doc = await DocumentSession.OpenAsync(path);
            var report = await doc.SaveSmallerCopyAsync(copy, new ShrinkOptions(150));
            Assert.Equal(1, report.Pictures);
            Assert.True(report.After < report.Before / 4, $"{report.Before} -> {report.After}");
            Assert.Equal(new FileInfo(copy).Length, report.After);
            Assert.Equal((150, "DCTDecode"), Picture(copy));
            Assert.Equal(path, doc.Path);

            // PDFium draws the smaller picture in the same colours.
            await using var small = await DocumentSession.OpenAsync(copy);
            var (width, height) = (612, 792);
            var pixels = new byte[width * height * 4];
            await small.Pdfium.RenderAsync(0, width, height, pixels, width * 4, TestContext.Current.CancellationToken);
            var at = ((792 - 636) * width + 336) * 4; // The picture's middle: x 336, y 636 from the bottom.
            Assert.InRange(pixels[at + 2], 175, 225); // Red (BGRA).
            Assert.InRange(pixels[at + 1], 100, 160); // Green, halfway across.
            Assert.InRange(pixels[at], 15, 70); // Blue.
            Assert.Contains("Line 299", string.Join(" ", (await small.TextLinesAsync(0)).Select(l => l.Text)));
        }
        finally
        {
            File.Delete(path);
            File.Delete(copy);
        }
    }

    [Fact]
    public async Task Keeping_pictures_still_packs_the_rest()
    {
        var path = Pdf();
        var copy = path + ".small.pdf";
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var report = await doc.SaveSmallerCopyAsync(copy, new ShrinkOptions(null));
            Assert.Equal(0, report.Pictures);
            Assert.True(report.After < report.Before, $"{report.Before} -> {report.After}");
            Assert.Equal((Side, "FlateDecode"), Picture(copy));
        }
        finally
        {
            File.Delete(path);
            File.Delete(copy);
        }
    }
}
