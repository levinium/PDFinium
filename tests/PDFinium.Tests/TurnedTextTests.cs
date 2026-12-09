using PDFinium.Core;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Text drawn at an angle is edited like upright text and keeps its angle.</summary>
public class TurnedTextTests
{
    private const string Content =
        "BT /F1 14 Tf 0 1 -1 0 100 300 Tm (Turned words) Tj ET\n"
        + "BT /F1 12 Tf 0.8660254 0.5 -0.5 0.8660254 300 400 Tm (Hello) Tj ( world) Tj ET";

    [Fact]
    public async Task Turned_text_is_read_edited_and_saved_at_its_angle()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-turned-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => Content));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var lines = await doc.TextLinesAsync(0);
                var up = Assert.Single(lines, l => l.Text == "Turned words");
                var slanted = Assert.Single(lines, l => l.Text == "Hello world");
                Assert.Equal(90, up.Angle, 0.1);
                Assert.Equal(30, slanted.Angle, 0.1);

                doc.EditText(slanted, "Hello there");
                var b = up.Bounds;
                doc.MoveItem(up, new PdfRect(b.Left + 20, b.Bottom, b.Right + 20, b.Top));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var lines = await doc.TextLinesAsync(0);
                var up = Assert.Single(lines, l => l.Text == "Turned words");
                var slanted = Assert.Single(lines, l => l.Text == "Hello there");
                Assert.Equal((90, 120, 300), (Math.Round(up.Angle), Math.Round(up.X), Math.Round(up.Y)));
                Assert.Equal((30, 300, 400), (Math.Round(slanted.Angle), Math.Round(slanted.X), Math.Round(slanted.Y)));
                Assert.Equal(12, slanted.Size, 0.1);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
