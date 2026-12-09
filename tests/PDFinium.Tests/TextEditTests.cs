using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

public class TextEditTests
{
    // A title in Helvetica-Bold drawn the way Word draws text (Tf 1, sized by the text matrix),
    // and a sentence in plain Helvetica split into two text objects.
    private const string Content =
        "BT /F2 1 Tf 24 0 0 24 72 700 Tm 0.8 0 0 rg (Membership form) Tj ET\n" +
        "BT /F1 12 Tf 72 650 Td (Please write) Tj ET\n" +
        "BT /F1 12 Tf 145 650 Td (clearly.) Tj ET";

    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-text-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            pageExtra: _ => "",
            content: _ => Content,
            extraObjects: ["<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"],
            fontsExtra: "/F2 6 0 R"));
        return path;
    }

    private static async Task<string> PageText(string path)
    {
        await using var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path));
        var content = await pdfium.ReadPageContentAsync(0, TestContext.Current.CancellationToken);
        return string.Concat(content.Chars.Select(c => (char)c.CodePoint));
    }

    [Fact]
    public async Task Lines_are_read_with_their_font_size_and_colour()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var lines = await doc.TextLinesAsync(0);
            Assert.Equal(["Membership form", "Please write clearly."], lines.Select(l => l.Text));
            var title = lines[0];
            Assert.Equal(24, title.Size, 1);
            Assert.Equal((72.0, 700.0), (Math.Round(title.X, 1), Math.Round(title.Y, 1)));
            Assert.True(title.Bold);
            Assert.Equal("Helvetica-Bold", title.StandardFont);
            Assert.Equal(0xCC0000u, title.Color);
            Assert.Equal(2, lines[1].Objects.Count);
            Assert.Equal("Helvetica", lines[1].StandardFont);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Edited_text_is_saved_with_fields_and_comments_in_the_same_save()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var lines = await doc.TextLinesAsync(0);
                doc.EditText(lines[1], "Please print clearly.");
                Assert.Single(doc.Edits);
                doc.Comments.Add(new Comment { Rect = new PdfRect(300, 600, 320, 620), Text = "Check this" });
                doc.Fields.Add(new FormField { Name = "name", Kind = FieldKind.Text, Rect = new PdfRect(72, 600, 250, 620) });
                await doc.SaveAsync();
                Assert.Empty(doc.Edits);
                Assert.False(doc.Undo.CanUndo);
            }

            var text = await PageText(path);
            Assert.Contains("Please print clearly.", text);
            Assert.DoesNotContain("Please write", text);
            Assert.Contains("Membership form", text);

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Contains(doc.Comments, c => c.Text == "Check this");
                Assert.Contains(doc.Fields, f => f.Name == "name");

                // The edited line is a line like any other now, and can be edited again.
                var lines = await doc.TextLinesAsync(0);
                var edited = Assert.Single(lines, l => l.Text == "Please print clearly.");
                Assert.Equal(12, edited.Size, 1);
                Assert.Equal(650, edited.Y, 1);
                doc.EditText(edited, "Print clearly, please.");
                await doc.SaveAsync();
            }

            Assert.Contains("Print clearly, please.", await PageText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Text_edits_undo()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var title = (await doc.TextLinesAsync(0))[0];
            doc.EditText(title, "Membership renewal");
            Assert.Equal("Membership renewal", doc.Edits[title].Text);
            doc.Undo.Undo();
            Assert.Empty(doc.Edits);
            doc.Undo.Redo();
            Assert.Equal("Membership renewal", doc.Edits[title].Text);

            // Typing the line's own words back takes the edit away.
            doc.EditText(title, "Membership form");
            Assert.Empty(doc.Edits);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A 2x2 red picture drawn 100 x 50 at (300, 400), a blue filled box and a black rule.
    private const string Drawing =
        "BT /F1 12 Tf 72 700 Td (Logo) Tj ET\n" +
        "q 100 0 0 50 300 400 cm /Im1 Do Q\n" +
        "0 0 1 rg 72 300 80 40 re f\n" +
        "0 0 0 RG 2 w 72 250 m 400 250 l S";

    private static string DrawingPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-items-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            content: _ => Drawing,
            extraObjects: ["<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 25 >>\nstream\nFF0000FF0000FF0000FF0000>\nendstream"],
            resourcesExtra: "/XObject << /Im1 6 0 R >>"));
        return path;
    }

    private static void Near(PdfRect expected, PdfRect actual)
    {
        Assert.Equal(expected.Left, actual.Left, 0.6);
        Assert.Equal(expected.Bottom, actual.Bottom, 0.6);
        Assert.Equal(expected.Right, actual.Right, 0.6);
        Assert.Equal(expected.Top, actual.Top, 0.6);
    }

    [Fact]
    public async Task Pictures_and_graphics_are_items_that_move_resize_and_delete()
    {
        var path = DrawingPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                var picture = Assert.Single(items.OfType<PagePicture>());
                Near(new PdfRect(300, 400, 400, 450), picture.Bounds);
                var box = Assert.Single(items.OfType<PageGraphic>(), g => g.Fill == 0x0000FF);
                var rule = Assert.Single(items.OfType<PageGraphic>(), g => g.Stroke == 0x000000);
                Assert.Equal(2, rule.StrokeWidth, 0.01);
                var logo = Assert.Single(items.OfType<TextLine>());

                doc.MoveItem(picture, new PdfRect(100, 500, 300, 600));
                doc.MoveItem(box, new PdfRect(300, 100, 380, 140));
                doc.DeleteItem(rule);
                doc.MoveItem(logo, logo.Bounds with { Left = logo.Bounds.Left + 100, Right = logo.Bounds.Right + 100 });
                Assert.Equal(4, doc.Edits.Count);
                Near(new PdfRect(100, 500, 300, 600), doc.BoundsOf(picture));
                doc.Undo.Undo();
                Assert.Equal(3, doc.Edits.Count);
                doc.Undo.Redo();
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                Near(new PdfRect(100, 500, 300, 600), Assert.Single(items.OfType<PagePicture>()).Bounds);
                Near(new PdfRect(300, 100, 380, 140), Assert.Single(items.OfType<PageGraphic>()).Bounds);
                var logo = Assert.Single(items.OfType<TextLine>());
                Assert.Equal(172, logo.X, 0.5);
                Assert.Equal("Logo", logo.Text);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
