using System.Text;
using System.Text.RegularExpressions;
using PDFinium.Core;
using PDFinium.Core.Ocr;
using PDFinium.Core.Pdf;
using SkiaSharp;

namespace PDFinium.Tests;

/// <summary>Recognize Text: a scanned page gets invisible words that search and sit over their pictures.</summary>
public class OcrTests
{
    private const int Dpi = 200;

    /// <summary>
    /// A letter-size page that is only a picture: three lines of large black words on white, as a
    /// scanner would give. The second page has real text.
    /// </summary>
    private static string ScannedPdf()
    {
        var (w, h) = (8 * Dpi + Dpi / 2, 11 * Dpi);
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        using (var font = new SKFont(SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default, 60))
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawText("INVOICE NUMBER 48213", Dpi, Dpi * 2, font, paint);
            canvas.DrawText("Shipped to Riverside Warehouse", Dpi, Dpi * 3, font, paint);
            canvas.DrawText("Total due within thirty days", Dpi, Dpi * 4, font, paint);
        }

        // Grey, as a scanner gives (Skia can't draw on grey pixels, so it draws in colour first).
        var colour = bitmap.Bytes;
        var grey = new byte[w * h];
        for (var i = 0; i < grey.Length; i++)
        {
            grey[i] = colour[i * 4 + 1];
        }

        var packed = PdfStreams.Compress(grey);
        var image = $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length {packed.Length} >>\nstream\n"
            + Encoding.Latin1.GetString(packed) + "\nendstream";
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-ocr-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0, 0],
            content: i => i == 0 ? "q 612 0 0 792 0 0 cm /Im1 Do Q" : "BT /F1 12 Tf 72 700 Td (This page already has plenty of real text on it.) Tj ET",
            // Catalog, pages and font, then two pages and their two contents: the picture is object 8.
            resourcesExtra: "/XObject << /Im1 8 0 R >>",
            extraObjects: [image]));
        return path;
    }

    /// <summary>The bundled engine everywhere; Apple's Vision (used on Intel Macs) on any Mac.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scanned_page_gets_searchable_words_over_their_pictures(bool vision)
    {
        if (vision && !OperatingSystem.IsMacOS())
        {
            Assert.Skip("Vision is Apple's: Macs only.");
        }

        OcrEngine.PreferVision = vision;
        var path = ScannedPdf();
        try
        {
            Assert.Null(OcrEngine.UnavailableReason);
            byte[] before;
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                before = await Render(doc);
                var report = await doc.RecognizeTextAsync([0, 1], cancel: TestContext.Current.CancellationToken);
                Assert.Equal(1, report.Pages);
                Assert.Equal(1, report.SkippedWithText);
                Assert.InRange(report.Words, 10, 16);
                await doc.SaveAsync();
            }

            await using var saved = await DocumentSession.OpenAsync(path);
            var found = await saved.Pdfium.FindPatternAsync(0, new Regex("Riverside", RegexOptions.IgnoreCase), cancel: TestContext.Current.CancellationToken);
            var box = Assert.Single(found).First();

            // Drawn at 200 dpi with its baseline 3 inches down from the top: 3 inches is 216 points,
            // so the baseline is at 792 - 216 = 576 and the word starts an inch (72 points) in.
            Assert.InRange(box.Bottom, 570, 582);
            Assert.InRange(box.Top, 585, 605);
            Assert.InRange(box.Left, 72 + TextWidthPoints("Shipped to ") - 8, 72 + TextWidthPoints("Shipped to ") + 8);
            Assert.NotEmpty(await saved.Pdfium.FindPatternAsync(0, new Regex(@"48213"), cancel: TestContext.Current.CancellationToken));
            Assert.NotEmpty(await saved.Pdfium.FindPatternAsync(0, new Regex("thirty", RegexOptions.IgnoreCase), cancel: TestContext.Current.CancellationToken));

            // Not drawn: the page looks exactly as it did.
            Assert.Equal(before, await Render(saved));
        }
        finally
        {
            OcrEngine.PreferVision = false;
            File.Delete(path);
        }
    }

    [Fact]
    public void Vision_helper_lines_become_words()
    {
        var words = OcrEngine.Parse("10.5\t20\t110\t44.5\tINVOICE\n12\t50\t60\t70\t48,213.00\r\nnot a word line\n1\t2\t3\t4\t \n");
        Assert.Equal(2, words.Count);
        Assert.Equal(new OcrWord("INVOICE", 10.5, 20, 110, 44.5), words[0]);
        Assert.Equal("48,213.00", words[1].Text);
    }

    private static double TextWidthPoints(string text)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default, 60);
        return font.MeasureText(text) * 72 / Dpi;
    }

    private static async Task<byte[]> Render(DocumentSession doc)
    {
        var pixels = new byte[306 * 396 * 4];
        await doc.Pdfium.RenderAsync(0, 306, 396, pixels, 306 * 4);
        return pixels;
    }
}
