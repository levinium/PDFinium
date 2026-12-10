using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Watermarks and backgrounds: drawn see-through, saved marked as such, and taken off again.</summary>
public class WatermarkTests
{
    private static string Pdf(Func<int, string>? content = null)
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-wm-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 90], content: content));
        return path;
    }

    /// <summary>The colour drawn at (x, y) in page points, as RRGGBB.</summary>
    private static async Task<uint> ColorAt(DocumentSession doc, int page, int x, int y)
    {
        var (w, h) = page == 0 ? (612, 792) : (792, 612);
        var pixels = new byte[w * h * 4];
        await doc.Pdfium.RenderAsync(page, w, h, pixels, w * 4, TestContext.Current.CancellationToken);
        var at = (y * w + x) * 4;
        return ((uint)pixels[at + 2] << 16) | ((uint)pixels[at + 1] << 8) | pixels[at];
    }

    private static bool Near(uint color, uint expected, int slack = 6) =>
        Enumerable.Range(0, 3).All(i => Math.Abs((int)((color >> (8 * i)) & 0xFF) - (int)((expected >> (8 * i)) & 0xFF)) <= slack);

    [Fact]
    public async Task Watermarks_and_backgrounds_are_drawn_saved_and_taken_off()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(2, doc.AddBackground(new PageBackground { Color = 0x0000FF, Opacity = 0.5 }, [0, 1]));
                var red = new byte[4 * 4 * 4];
                for (var i = 0; i < red.Length; i += 4)
                {
                    (red[i], red[i + 1], red[i + 2], red[i + 3]) = (255, 0, 0, 255);
                }

                Assert.Equal(1, doc.AddWatermark(new Watermark { Picture = new ImageData(4, 4, red, null), Opacity = 0.5, Angle = 0, PictureScale = 0.2 }, [0]));
                Assert.Equal(2, doc.AddWatermark(new Watermark { Text = "DRAFT", Opacity = 0.25, Behind = true }, [0, 1]));
                await doc.ShowContentAsync();

                // Half-blue background at a corner; half-red picture over it at the middle.
                Assert.True(Near(await ColorAt(doc, 0, 5, 5), 0x7F7FFF), (await ColorAt(doc, 0, 5, 5)).ToString("X6"));
                Assert.True(Near(await ColorAt(doc, 0, 356, 446), 0xBF3F7F, 10), (await ColorAt(doc, 0, 356, 446)).ToString("X6"));

                doc.Undo.Undo();
                doc.Undo.Undo();
                doc.Undo.Undo();
                Assert.False(doc.HasContentChanges);
                doc.Undo.Redo();
                doc.Undo.Redo();
                doc.Undo.Redo();
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var found = await PdfiumDocument.FindArtifactsAsync(File.ReadAllBytes(path));
                Assert.Equal(2, found.Count(a => a.Type == "Background"));
                Assert.Equal(3, found.Count(a => a.Subtype == "Watermark"));

                // The words are turned the same way on the turned page as on the upright one.
                var upright = (await doc.TextLinesAsync(0)).Single(l => l.Text.Trim() == "DRAFT");
                var turned = (await doc.TextLinesAsync(1)).Single(l => l.Text.Trim() == "DRAFT");
                Assert.InRange(upright.Angle, 44, 46);
                Assert.InRange(turned.Angle, 134, 136);
                Assert.Contains(await doc.TextLinesAsync(0), l => l.Text.Trim() == "Page 1");

                Assert.Equal(1, await doc.RemoveWatermarksAsync([0]));
                await doc.SaveAsync();
            }

            var left = await PdfiumDocument.FindArtifactsAsync(File.ReadAllBytes(path));
            Assert.Equal(2, left.Count);
            Assert.All(left, a => Assert.Equal(1, a.PageIndex));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Watermarks_other_editors_mark_are_found()
    {
        var path = Pdf(i => "/Artifact <</Type /Pagination /Subtype /Watermark>> BDC BT /F1 48 Tf 100 400 Td (SAMPLE) Tj ET EMC BT /F1 24 Tf 72 700 Td (Page) Tj ET");
        try
        {
            var found = await PdfiumDocument.FindArtifactsAsync(File.ReadAllBytes(path));
            Assert.Equal(2, found.Count);
            await using var doc = await DocumentSession.OpenAsync(path);
            Assert.Equal(2, await doc.RemoveWatermarksAsync([0, 1]));
            await doc.SaveAsync();
            Assert.Empty(await PdfiumDocument.FindArtifactsAsync(File.ReadAllBytes(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
