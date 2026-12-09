using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

public class AddContentTests
{
    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-add-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        return path;
    }

    [Fact]
    public async Task Added_text_pictures_and_shapes_become_page_content()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var text = doc.AddText(0, 72, 600, 150, "Thank you for joining us this year", new TextStyle(FieldFont.Times, 14, true, false, 0x1565C0));
                Assert.Equal(2, doc.LinesOf(text).Count);
                var bounds = doc.BoundsOf(text);
                Assert.Equal(600, bounds.Top, 0.01);
                Assert.Equal(600 - 2 * 14 * 1.15, bounds.Bottom, 0.01);

                // Red and blue differ, so a swapped byte order (Skia's native order is RGBA on a
                // Mac, BGRA on Windows) shows up as a wrong colour instead of passing unseen.
                var rgba = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0xC0, 0x30, 0x20, 0xFF }).ToArray();
                doc.AddPicture(0, new ImageData(2, 2, rgba, null), new PdfRect(300, 300, 400, 400));
                doc.AddShape(0, CommentKind.Rectangle, new PdfRect(72, 200, 172, 250), 0x000000, 2);
                var arrow = doc.AddShape(0, CommentKind.Arrow, new PdfRect(300, 100, 450, 150), 0xC62828, 1.5);
                doc.Edit(arrow, e => e with { Bounds = doc.BoundsOf(arrow) with { Left = doc.BoundsOf(arrow).Left + 0 } }, "Same");
                Assert.Equal(4, doc.Added.Count);
                doc.Undo.Undo();
                doc.Undo.Undo();
                Assert.Equal(3, doc.Added.Count);
                doc.Undo.Redo();
                await doc.SaveAsync();
                Assert.Empty(doc.Added);
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                // Wrapped lines read back as one paragraph.
                var paragraph = Assert.Single(items.OfType<TextParagraph>(), p => p.First.Y < 650);
                Assert.Equal("Thank you for joining us this year", paragraph.Text);
                var lines = paragraph.Lines;
                Assert.Equal(["Thank you for joining us", "this year"], lines.Select(l => l.Text));
                Assert.Equal((FieldFont.Times, true, 14.0, 0x1565C0u), (lines[0].Family, lines[0].Bold, Math.Round(lines[0].Size, 1), lines[0].Color));
                Assert.Equal(72, lines[0].X, 0.5);

                var picture = Assert.Single(items.OfType<PagePicture>());
                Assert.Equal(300, picture.Bounds.Left, 0.5);
                Assert.Equal(400, picture.Bounds.Top, 0.5);

                var graphics = items.OfType<PageGraphic>().ToList();
                var box = Assert.Single(graphics, g => g.Bounds.Bottom < 260 && g.Bounds.Top > 190);
                Assert.Equal(0x000000u, box.Stroke);
                Assert.Equal(72, box.Bounds.Left, 1.5);
                Assert.Equal(172, box.Bounds.Right, 1.5);
                Assert.Equal(2, graphics.Count(g => g.Stroke == 0xC62828)); // the arrow's line and its head

                // The picture draws in its own colour: PDFium renders BGRA, page origin at the top.
                var pixels = new byte[612 * 792 * 4];
                await doc.Pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
                var at = ((792 - 350) * 612 + 350) * 4;
                Assert.Equal((0xC0, 0x30, 0x20), (pixels[at + 2] / 8 * 8, pixels[at + 1] / 8 * 8, pixels[at] / 8 * 8));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
