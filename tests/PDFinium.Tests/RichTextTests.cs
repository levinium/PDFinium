using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

public class RichTextTests
{
    private const string Content =
        "BT /F1 12 Tf 72 650 Td (Please write clearly.) Tj ET\n" +
        "BT /F1 12 Tf 72 500 Td (Second line) Tj ET";

    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-rich-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => Content));
        return path;
    }

    private static async Task<List<TextRun>> Runs(string path)
    {
        await using var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path));
        return [.. (await pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken)).Text];
    }

    [Fact]
    public async Task One_word_of_a_line_is_saved_in_its_own_style()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = (await doc.TextLinesAsync(0)).Single(l => l.Text == "Please write clearly.");
                doc.StyleRange(line, 7, 12, s => s with { Bold = true, Color = 0xCC0000 }, "Bold");
                Assert.True(doc.IsMixed(line));
                Assert.Equal(["Please ", "write", " clearly."], doc.RunsOf(line).Select(r => r.Text));
                Assert.Equal("Please write clearly.", doc.TextOf(line));

                // Wider than before: "write" is bold now.
                Assert.True(doc.BoundsOf(line).Width > line.Bounds.Width);
                await doc.SaveAsync();
            }

            var runs = await Runs(path);
            var bold = Assert.Single(runs, r => r.Text.Trim() == "write");
            Assert.Contains("Bold", bold.FontName, StringComparison.Ordinal);
            Assert.Equal(0xCC0000u, bold.Color);
            Assert.Equal(650, bold.Y, 0.5);
            var before = Assert.Single(runs, r => r.Text.Trim() == "Please");
            var after = Assert.Single(runs, r => r.Text.Trim() == "clearly.");
            Assert.DoesNotContain("Bold", before.FontName, StringComparison.Ordinal);
            Assert.Equal(0u, after.Color);

            // Side by side, in order, without overlapping.
            Assert.True(before.Bounds.Right <= bold.Bounds.Left + 0.5 && bold.Bounds.Right <= after.Bounds.Left + 0.5);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Styling_back_to_one_look_keeps_plain_words_and_undo_brings_the_styles_back()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var line = (await doc.TextLinesAsync(0)).Single(l => l.Text == "Please write clearly.");
            doc.StyleRange(line, 7, 12, s => s with { Italic = true }, "Italic");
            Assert.True(doc.IsMixed(line));
            doc.StyleRange(line, 7, 12, s => s with { Italic = false }, "Not italic");
            Assert.False(doc.IsMixed(line));
            Assert.Null(doc.EditOf(line).Italic);
            Assert.Null(doc.EditOf(line).Family);

            doc.Undo.Undo();
            Assert.True(doc.IsMixed(line));
            doc.Undo.Undo();
            Assert.False(doc.IsMixed(line));
            Assert.True(doc.EditOf(line).IsEmpty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_whole_item_change_reaches_every_run_and_keeps_the_rest_of_their_look()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var line = (await doc.TextLinesAsync(0)).Single(l => l.Text == "Please write clearly.");
            doc.StyleRange(line, 0, 6, s => s with { Color = 0x0000FF }, "Colour");
            doc.Edit(line, e => e with { Bold = true }, "Bold");
            var runs = doc.RunsOf(line);
            Assert.All(runs, r => Assert.True(r.Style.Bold));
            Assert.Equal([0x0000FFu, 0u], runs.Select(r => r.Style.Color));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Added_text_in_several_sizes_wraps_and_grows_with_its_largest_words()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var style = new TextStyle(FieldFont.Helvetica, 12, false, false, 0);
                var added = doc.AddText(0, 72, 400, 120, "Small words then BIG words at the end", style);
                var plain = doc.BoundsOf(added);
                doc.StyleRange(added, 17, 20, s => s with { Size = 30 }, "Bigger");
                var lines = doc.LayOut(added);
                Assert.True(lines.Count >= 2);
                Assert.Equal("Small words then BIG words at the end", string.Join(" ", lines.Select(l => l.Text)));
                Assert.Contains(lines, l => l.Size == 30);
                Assert.True(doc.BoundsOf(added).Height > plain.Height);
                await doc.SaveAsync();
            }

            var runs = await Runs(path);
            var big = Assert.Single(runs, r => r.Text.Trim() == "BIG");
            Assert.Equal(30, big.Size, 0.5);
            Assert.All(runs.Where(r => r.Text.Contains("Small", StringComparison.Ordinal)), r => Assert.Equal(12, r.Size, 0.5));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_line_saved_in_several_styles_opens_again_as_one_line_with_them()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = (await doc.TextLinesAsync(0)).Single(l => l.Text == "Please write clearly.");
                doc.StyleRange(line, 7, 12, s => s with { Bold = true, Color = 0xCC0000 }, "Bold");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                var line = Assert.Single(items.OfType<TextLine>(), l => l.Text.Contains("write", StringComparison.Ordinal));
                Assert.Equal("Please write clearly.", line.Text);
                Assert.True(doc.IsMixed(line));
                var runs = doc.RunsOf(line);
                Assert.Equal(["Please", "write", "clearly."], runs.Select(r => r.Text.Trim()));
                Assert.True(runs[1].Style.Bold);
                Assert.Equal(0xCC0000u, runs[1].Style.Color);
                Assert.False(runs[0].Style.Bold);

                // Edited again, it keeps every look.
                doc.StyleRange(line, 0, 6, s => s with { Italic = true }, "Italic");
                Assert.Equal("Please", Assert.Single(doc.RunsOf(line), r => r.Style.Italic).Text);
                Assert.Equal("write", Assert.Single(doc.RunsOf(line), r => r.Style.Bold).Text.Trim());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_bold_word_in_a_sentence_from_elsewhere_is_one_line()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-rich-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            pageExtra: _ => "",
            content: _ => "BT /F1 12 Tf 72 650 Td (Please ) Tj /F2 12 Tf (write) Tj /F1 12 Tf ( clearly.) Tj ET\n" +
                          "BT /F2 12 Tf 72 600 Td (Name:) Tj ET BT /F1 12 Tf 300 600 Td (Ada) Tj ET",
            extraObjects: ["<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"],
            fontsExtra: "/F2 6 0 R"));
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var lines = await doc.TextLinesAsync(0);
            var sentence = Assert.Single(lines, l => l.Text.Contains("write", StringComparison.Ordinal));
            Assert.Equal("Please write clearly.", sentence.Text);
            Assert.Equal([false, true, false], doc.RunsOf(sentence).Select(r => r.Style.Bold));

            // Far apart on one baseline: still two pieces.
            Assert.Contains(lines, l => l.Text == "Name:");
            Assert.Contains(lines, l => l.Text == "Ada");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Added_text_on_several_lines_opens_again_as_one_piece()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var style = new TextStyle(FieldFont.Helvetica, 12, false, false, 0);
                var added = doc.AddText(0, 72, 400, 120, "Small words then BIG words at the end", style);
                doc.StyleRange(added, 17, 20, s => s with { Bold = true }, "Bold");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                var piece = Assert.Single(items, i => doc.TextOf(i).Contains("BIG", StringComparison.Ordinal));
                Assert.IsType<AddedText>(piece); // As it was typed: added text that wraps to its width.
                Assert.Equal(120, doc.BoundsOf(piece).Width, 0.5);
                Assert.Equal("Small words then BIG words at the end", doc.TextOf(piece));
                Assert.Equal("BIG", Assert.Single(doc.RunsOf(piece), r => r.Style.Bold).Text.Trim());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Wrapping_breaks_at_spaces_and_newlines_like_plain_text()
    {
        const string text = "one two three\nfour five";
        var ranges = DocumentSession.WrapRanges(text, (a, b) => (b - a) * 10.0, 80);
        var lines = ranges.Select(r => text[r.Start..r.End]).ToList();
        Assert.Equal(AppearanceBuilder.Wrap(t => t.Length * 10.0, text, 80), lines);
    }
}
