using PDFinium.Core;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Lines of a file's text that read as one block are edited as one paragraph.</summary>
public class ParagraphTests
{
    private const string Content =
        "BT /F1 12 Tf 72 700 Td (The quick brown fox jumps over the lazy dog and keeps) Tj ET\n"
        + "BT /F1 12 Tf 72 686 Td (running across the open field until it reaches) Tj ET\n"
        + "BT /F1 12 Tf 72 672 Td (the river.) Tj ET\n"
        + "BT /F1 12 Tf 72 658 Td (Then it rests.) Tj ET\n"
        + "BT /F1 12 Tf 72 620 Td (Total) Tj ET";

    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-para-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => Content));
        return path;
    }

    private static async Task<(TextParagraph Paragraph, List<PageItem> Items)> Read(DocumentSession doc)
    {
        var items = await doc.PageItemsAsync(0);
        return (Assert.Single(items.OfType<TextParagraph>()), items);
    }

    [Fact]
    public async Task Lines_one_under_another_are_one_paragraph()
    {
        var path = Pdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var (paragraph, items) = await Read(doc);

            // Full lines run on; the short line ends its own line; the far-off line stays apart.
            Assert.Equal("The quick brown fox jumps over the lazy dog and keeps running across the open field until it reaches the river.\nThen it rests.", paragraph.Text);
            Assert.Equal(4, paragraph.Lines.Count);
            Assert.Equal(14, paragraph.Step, 0.01);
            Assert.Contains(items.OfType<TextLine>(), l => l.Text == "Total");
            Assert.Equal(["The quick brown fox jumps over the lazy dog and keeps", "running across the open field until it reaches", "the river.", "Then it rests."], doc.LinesOf(paragraph));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Moving_a_paragraph_keeps_its_lines_and_font()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var (paragraph, _) = await Read(doc);
                var b = paragraph.Bounds;
                doc.MoveItem(paragraph, new PdfRect(b.Left + 30, b.Bottom - 20, b.Right + 30, b.Top - 20));
                Assert.False(doc.Rewraps(paragraph));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var (paragraph, _) = await Read(doc);
                Assert.Equal(102, paragraph.First.X, 0.5);
                Assert.Equal(680, paragraph.First.Y, 0.5);
                Assert.Equal(4, paragraph.Lines.Count);
                Assert.StartsWith("The quick brown fox", paragraph.Text, StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task New_words_and_a_new_width_rewrap_the_paragraph()
    {
        var path = Pdf();
        try
        {
            string[] expected;
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var (paragraph, _) = await Read(doc);
                doc.EditText(paragraph, "The slow red fox walks over the sleepy dog and keeps walking across the open field until it reaches the river.\nThen it rests.");
                var b = paragraph.Bounds;
                doc.MoveItem(paragraph, b with { Right = b.Left + 200 });
                Assert.True(doc.Rewraps(paragraph));
                expected = [.. doc.LinesOf(paragraph)];
                Assert.True(expected.Length > 4);
                Assert.True(doc.BoundsOf(paragraph).Top == b.Top, "it keeps its top edge as it grows");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var (paragraph, _) = await Read(doc);
                Assert.Equal(expected, paragraph.Lines.Select(l => l.Text));
                Assert.Equal(72, paragraph.First.X, 0.5);
                Assert.Equal(700, paragraph.First.Y, 0.5);
                Assert.Equal(14, paragraph.Step, 0.05);
                Assert.True(paragraph.Lines.All(l => l.Bounds.Right <= 272.5), "every line fits the new width");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
