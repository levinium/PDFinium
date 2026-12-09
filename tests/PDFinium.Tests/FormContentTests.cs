using PDFinium.Core;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Text inside reusable content (a Form XObject) is edited where it shows on the page.</summary>
public class FormContentTests
{
    private static string Pdf()
    {
        const string inner = "BT /F1 12 Tf 10 50 Td (Inside the form) Tj ET BT /F1 12 Tf 10 20 Td (Second line far below) Tj ET";
        var form = $"<< /Type /XObject /Subtype /Form /BBox [0 0 300 100] /Resources << /Font << /F1 3 0 R >> >> /Length {inner.Length} >>\nstream\n{inner}\nendstream";
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-form-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            resourcesExtra: "/XObject << /X1 6 0 R >>",
            extraObjects: [form],
            content: _ => "q 1 0 0 1 100 500 cm /X1 Do Q BT /F1 12 Tf 72 700 Td (Outside) Tj ET"));
        return path;
    }

    private static async Task<List<TextLine>> Lines(string path)
    {
        await using var doc = await DocumentSession.OpenAsync(path);
        return await doc.TextLinesAsync(0);
    }

    [Fact]
    public async Task Text_inside_a_form_is_read_where_it_shows()
    {
        var path = Pdf();
        try
        {
            var lines = await Lines(path);
            var inside = Assert.Single(lines, l => l.Text == "Inside the form");
            Assert.Equal((0, 110, 550), (inside.Container, Math.Round(inside.X), Math.Round(inside.Y)));
            Assert.Null(Assert.Single(lines, l => l.Text == "Outside").Container);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task Changes_to_text_inside_a_form_are_saved(string change)
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var inside = (await doc.TextLinesAsync(0)).Single(l => l.Text == "Inside the form");
                var b = inside.Bounds;
                switch (change)
                {
                    case "edit":
                        doc.EditText(inside, "Inside the box");
                        break;
                    case "move":
                        doc.MoveItem(inside, new PdfRect(b.Left + 30, b.Bottom + 10, b.Right + 30, b.Top + 10));
                        break;
                    default:
                        doc.DeleteItem(inside);
                        break;
                }

                await doc.SaveAsync();
            }

            var lines = await Lines(path);
            Assert.DoesNotContain(lines, l => l.Text == "Inside the form" && Math.Round(l.X) == 110);
            // The rest of the form is still drawn, now on the page itself.
            Assert.Contains(lines, l => l.Text == "Second line far below" && Math.Round(l.X) == 110 && Math.Round(l.Y) == 520);
            switch (change)
            {
                case "edit":
                    var edited = Assert.Single(lines, l => l.Text == "Inside the box");
                    Assert.Equal((110, 550), (Math.Round(edited.X), Math.Round(edited.Y)));
                    break;
                case "move":
                    var moved = Assert.Single(lines, l => l.Text == "Inside the form");
                    Assert.Equal((140, 560), (Math.Round(moved.X), Math.Round(moved.Y)));
                    break;
                default:
                    Assert.DoesNotContain(lines, l => l.Text.StartsWith("Inside", StringComparison.Ordinal));
                    break;
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
