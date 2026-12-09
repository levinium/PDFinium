using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Bringing things in front of others on a page, and sending them behind.</summary>
public class LayerTests
{
    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-layer-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        return path;
    }

    /// <summary>The colour drawn where the two boxes overlap, as RRGGBB.</summary>
    private static async Task<uint> OverlapColor(DocumentSession doc)
    {
        var pixels = new byte[612 * 792 * 4];
        await doc.Pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
        var at = ((792 - 225) * 612 + 225) * 4;
        return ((uint)pixels[at + 2] << 16) | ((uint)pixels[at + 1] << 8) | pixels[at];
    }

    private static AddedShape FilledBox(DocumentSession doc, PdfRect at, uint fill)
    {
        var box = doc.AddShape(0, CommentKind.Rectangle, at, fill, 1);
        doc.Edit(box, e => e with { Color = fill }, "Fill");
        return box;
    }

    [Fact]
    public async Task Items_move_in_front_of_and_behind_each_other()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var red = FilledBox(doc, new PdfRect(150, 150, 250, 250), 0xC62828);
                FilledBox(doc, new PdfRect(200, 200, 300, 300), 0x1565C0);
                await doc.ShowContentAsync();
                Assert.Equal(0x1565C0u, await OverlapColor(doc)); // added later, so in front

                Assert.True(await doc.ArrangeAsync(red, Arrange.Front));
                Assert.False(await doc.ArrangeAsync(red, Arrange.Front)); // already there
                await doc.ShowContentAsync();
                Assert.Equal(0xC62828u, await OverlapColor(doc));

                doc.Undo.Undo();
                await doc.ShowContentAsync();
                Assert.Equal(0x1565C0u, await OverlapColor(doc));
                doc.Undo.Redo();
                await doc.SaveAsync();
            }

            // Saved, they are the file's own: the red box is in front, and steps back behind the blue.
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(0xC62828u, await OverlapColor(doc));
                var items = await doc.PageItemsAsync(0);
                var red = items.OfType<PageGraphic>().Single(g => g.Fill == 0xC62828);
                var blue = items.OfType<PageGraphic>().Single(g => g.Fill == 0x1565C0);
                Assert.True(doc.LayerOf(red) > doc.LayerOf(blue));

                Assert.True(await doc.ArrangeAsync(red, Arrange.Backward));
                await doc.ShowContentAsync();
                Assert.Equal(0x1565C0u, await OverlapColor(doc));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(0x1565C0u, await OverlapColor(doc));
                var items = await doc.PageItemsAsync(0);

                // Sending the blue box to the back keeps it above the page's own white background.
                var blue = items.OfType<PageGraphic>().Single(g => g.Fill == 0x1565C0);
                Assert.True(await doc.ArrangeAsync(blue, Arrange.Back));
                await doc.ShowContentAsync();
                Assert.Equal(0xC62828u, await OverlapColor(doc));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_redrawn_line_of_text_keeps_its_place()
    {
        var path = Pdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var line = (await doc.TextLinesAsync(0)).First();
            var before = doc.LayerOf(line);
            doc.Edit(line, e => e with { Size = 20 }, "Size");
            await doc.ShowContentAsync();
            await doc.SaveAsync();
            await using var reopened = await DocumentSession.OpenAsync(path);
            var all = await reopened.PageItemsAsync(0);
            var redrawn = all.OfType<TextLine>().Single(l => Math.Abs(l.Size - 20) < 0.1);
            Assert.Equal(before, reopened.LayerOf(redrawn), 0.01);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Comments_keep_the_order_they_are_arranged_in()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Comments.Add(new Comment { Kind = CommentKind.Rectangle, Rect = new PdfRect(100, 100, 300, 300), Color = 0x1565C0, Text = "A" });
                doc.Comments.Add(new Comment { Kind = CommentKind.Ellipse, Rect = new PdfRect(200, 200, 400, 400), Color = 0xC62828, Text = "B" });
                doc.Comments.Add(new Comment { Kind = CommentKind.Rectangle, Rect = new PdfRect(500, 500, 550, 550), Color = 0x2E7D32, Text = "C" });
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                string Order() => string.Concat(doc.Comments.Where(DocumentSession.IsLayered).Select(c => c.Text));
                Assert.Equal("ABC", Order());
                var a = doc.Comments.Single(c => c.Text == "A");
                Assert.False(doc.CanArrange(a, Arrange.Back));

                // Forward steps past the next one it overlaps: B, not the far-off C.
                doc.ArrangeComment(a, Arrange.Forward);
                Assert.Equal("BAC", Order());
                doc.Undo.Undo();
                Assert.Equal("ABC", Order());
                doc.ArrangeComment(a, Arrange.Front);
                Assert.Equal("BCA", Order());
                Assert.False(doc.CanArrange(a, Arrange.Front));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal("BCA", string.Concat(doc.Comments.Where(DocumentSession.IsLayered).Select(c => c.Text)));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
