using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

public class PageFormatTests
{
    // Title in Helvetica-Bold, a 2x2 picture drawn 100 x 50 at (300, 400), a blue box with a
    // black outline, and a black rule.
    private static readonly string Content = string.Join((char)10,
        "BT /F2 18 Tf 72 700 Td (Annual report) Tj ET",
        "q 100 0 0 50 300 400 cm /Im1 Do Q",
        "0 0 1 rg 0 0 0 RG 72 300 80 40 re B",
        "0 0 0 RG 2 w 72 250 m 400 250 l S");

    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-format-" + Guid.NewGuid().ToString("N") + ".pdf");
        var image = string.Join((char)10,
            "<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 25 >>",
            "stream", "FF0000FF0000FF0000FF0000>", "endstream");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            content: _ => Content,
            extraObjects: ["<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>", image],
            fontsExtra: "/F2 6 0 R",
            resourcesExtra: "/XObject << /Im1 7 0 R >>"));
        return path;
    }

    private static async Task<T> Reopen<T>(string path, Func<DocumentSession, List<PageItem>, T> read)
    {
        await using var doc = await DocumentSession.OpenAsync(path);
        return read(doc, await doc.PageItemsAsync(0));
    }

    [Fact]
    public async Task Text_colour_alone_keeps_the_files_own_font()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var title = (await doc.TextLinesAsync(0))[0];
                doc.Edit(title, e => e with { Color = 0x1565C0 }, "Colour");
                await doc.SaveAsync();
            }

            var (color, objects) = await Reopen(path, (_, items) => (items.OfType<TextLine>().Single().Color, items.OfType<TextLine>().Single().Objects.Count));
            Assert.Equal(0x1565C0u, color);
            Assert.Equal(1, objects);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Text_font_and_size_change_redraws_it()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var title = (await doc.TextLinesAsync(0))[0];
                doc.Edit(title, e => e with { Family = FieldFont.Times, Size = 24, Bold = false, Italic = true }, "Font");
                Assert.True(doc.BoundsOf(title).Top > title.Bounds.Top + 3);
                await doc.SaveAsync();
            }

            var line = await Reopen(path, (_, items) => items.OfType<TextLine>().Single());
            Assert.Equal("Annual report", line.Text);
            Assert.Equal(24, line.Size, 0.1);
            Assert.Equal((FieldFont.Times, false, true), (line.Family, line.Bold, line.Italic));
            Assert.Equal(72, line.X, 0.5);
            Assert.Equal(700, line.Y, 0.5);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pictures_turn_flip_and_are_replaced()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var picture = (await doc.PageItemsAsync(0)).OfType<PagePicture>().Single();
                doc.Turn(picture, 1);
                var turned = doc.BoundsOf(picture);
                Assert.Equal((50.0, 100.0), (turned.Width, turned.Height));
                Assert.Equal(350, (turned.Left + turned.Right) / 2, 0.01);
                await doc.SaveAsync();
            }

            var bounds = await Reopen(path, (_, items) => items.OfType<PagePicture>().Single().Bounds);
            Assert.Equal(50, bounds.Width, 0.5);
            Assert.Equal(100, bounds.Height, 0.5);

            // A 4 x 1 replacement fits the 50 x 100 place at its own shape: 50 x 12.5.
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var picture = (await doc.PageItemsAsync(0)).OfType<PagePicture>().Single();
                var rgba = Enumerable.Range(0, 16).Select(i => (byte)(i % 4 == 3 ? 255 : 40)).ToArray();
                doc.ReplacePicture(picture, new ImageData(4, 1, rgba, null));
                await doc.SaveAsync();
            }

            bounds = await Reopen(path, (_, items) => items.OfType<PagePicture>().Single().Bounds);
            Assert.Equal(50, bounds.Width, 0.5);
            Assert.Equal(12.5, bounds.Height, 0.5);
            Assert.Equal(425, (bounds.Top + bounds.Bottom) / 2, 0.5);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Graphics_take_new_fill_line_colour_and_thickness()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                var box = items.OfType<PageGraphic>().Single(g => g.Fill == 0x0000FF);
                var rule = items.OfType<PageGraphic>().Single(g => g.Fill == null);
                doc.Edit(box, e => e with { Color = 0x2E7D32, Stroke = 0xC62828 }, "Colour");
                doc.Edit(rule, e => e with { StrokeWidth = 5 }, "Thickness");
                await doc.SaveAsync();
            }

            var (fill, stroke, width) = await Reopen(path, (_, items) =>
            {
                var graphics = items.OfType<PageGraphic>().ToList();
                var box = graphics.Single(g => g.Fill != null);
                return (box.Fill, box.Stroke, graphics.Single(g => g.Fill == null).StrokeWidth);
            });
            Assert.Equal(0x2E7D32u, fill);
            Assert.Equal(0xC62828u, stroke);
            Assert.Equal(5, width, 0.01);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
