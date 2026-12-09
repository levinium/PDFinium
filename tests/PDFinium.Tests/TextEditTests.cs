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
                Assert.Single(doc.TextEdits);
                doc.Comments.Add(new Comment { Rect = new PdfRect(300, 600, 320, 620), Text = "Check this" });
                doc.Fields.Add(new FormField { Name = "name", Kind = FieldKind.Text, Rect = new PdfRect(72, 600, 250, 620) });
                await doc.SaveAsync();
                Assert.Empty(doc.TextEdits);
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
            Assert.Equal("Membership renewal", doc.TextEdits[title]);
            doc.Undo.Undo();
            Assert.Empty(doc.TextEdits);
            doc.Undo.Redo();
            Assert.Equal("Membership renewal", doc.TextEdits[title]);

            // Typing the line's own words back takes the edit away.
            doc.EditText(title, "Membership form");
            Assert.Empty(doc.TextEdits);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
