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
    public async Task Ink_drawn_into_the_page_becomes_smooth_round_ended_paths()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.AddInk(0, [[(100, 300), (150, 340), (200, 300), (250, 340)]], 0x1F3A93, 3, 1);
                doc.AddInk(0, [[(100, 200), (300, 200)]], 0xFFE14D, 12, 0.35);
                await doc.SaveAsync();
            }


            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var graphics = (await doc.PageItemsAsync(0)).OfType<PageGraphic>().ToList();
                var pen = Assert.Single(graphics, g => g.Stroke == 0x1F3A93);
                Assert.InRange(pen.Bounds.Left, 94, 100.5); // with its thickness
                Assert.InRange(pen.Bounds.Right, 249.5, 256);
                Assert.Single(graphics, g => g.Stroke == 0xFFE14D);

                // The highlighter is see-through: the page under its middle is a light yellow, not solid.
                var pixels = new byte[612 * 792 * 4];
                await doc.Pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
                var at = ((792 - 200) * 612 + 200) * 4;
                Assert.True(pixels[at] > 0x60 && pixels[at + 2] > 0xF0, $"highlighter colour {pixels[at + 2]:X2}{pixels[at + 1]:X2}{pixels[at]:X2}");
            }
        }
        finally
        {
            File.Delete(path);
        }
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
                // Wrapped lines read back as the added text they were: its words, look, place and width.
                var added = Assert.Single(items.OfType<AddedText>());
                Assert.Equal("Thank you for joining us this year", doc.TextOf(added));
                Assert.Equal(["Thank you for joining us", "this year"], doc.LinesOf(added));
                var look = doc.StyleOf(added);
                Assert.Equal((FieldFont.Times, true, 14.0, 0x1565C0u), (look.Family, look.Bold, Math.Round(look.Size, 1), look.Color));
                Assert.Equal(72, doc.BoundsOf(added).Left, 0.5);
                Assert.Equal(150, doc.BoundsOf(added).Width, 0.5);
                Assert.Equal(600, doc.BoundsOf(added).Top, 0.5);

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
