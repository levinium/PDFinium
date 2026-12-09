using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Shapes without a fill, and dashed or dotted lines.</summary>
public class LineStyleTests
{
    [Fact]
    public async Task No_fill_and_dashes_are_saved_for_added_and_existing_shapes()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-dash-" + Guid.NewGuid().ToString("N") + ".pdf");
        // The file's own box: filled grey with a black outline.
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => "0.5 g 0 G 2 w 300 300 100 50 re B"));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var own = Assert.Single((await doc.PageItemsAsync(0)).OfType<PageGraphic>());
                doc.Edit(own, e => e with { NoFill = true, Dash = LineDash.Dotted }, "Style");

                var box = doc.AddShape(0, CommentKind.Rectangle, new PdfRect(72, 200, 172, 250), 0xC62828, 2);
                doc.Edit(box, e => e with { Color = 0x1565C0 }, "Fill");
                doc.Edit(box, e => e with { NoFill = true, Color = null, Dash = LineDash.Dashed }, "Style");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var shapes = (await doc.Pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken)).Shapes;
                Assert.Equal(2, shapes.Count);
                Assert.All(shapes, s => Assert.Null(s.Fill));
                Assert.All(shapes, s => Assert.NotNull(s.Stroke));
                Assert.All(shapes, s => Assert.Equal(2, s.Dashes));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
