using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Paragraphs, line breaks, alignment, spacing and indents, set as Word sets them.</summary>
public class ParagraphStyleTests
{
    private const string LineBreak = "\u2028";

    private static readonly TextStyle Plain = new(FieldFont.Helvetica, 12, false, false, 0);

    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-para-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => "BT /F1 12 Tf 72 650 Td (Please write clearly.) Tj ET"));
        return path;
    }

    private static async Task<List<TextRun>> Runs(string path)
    {
        await using var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path));
        return [.. (await pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken)).Text];
    }

    [Fact]
    public async Task Enter_starts_a_paragraph_and_shift_enter_a_line_within_one()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var added = doc.AddText(0, 72, 500, 300, "First paragraph\nSecond" + LineBreak + "line", Plain);
            var lines = doc.LayOut(added);
            Assert.Equal(["First paragraph", "Second", "line"], lines.Select(l => l.Text));
            Assert.Equal([0, 1, 1], lines.Select(l => l.Paragraph));
            Assert.Equal([true, true, false], lines.Select(l => l.FirstInParagraph));
            Assert.Equal(2, doc.ParagraphsOf(added).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_editor_lays_out_typed_words_where_the_page_puts_them()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var spaced = Plain with { LetterSpacing = 1.5 };
            var added = doc.AddText(0, 72, 500, 220, "Intro words that wrap round onto more lines here\nSecond" + LineBreak + "line", Plain);
            doc.StyleRange(added, 0, 5, _ => spaced, "Space");
            doc.SetParagraphs(added, 0, 0, p => p with { LeftIndent = 18, FirstIndent = 12, RightIndent = 10, After = 6, Align = ParagraphAlign.Justify }, "Indent");
            doc.SetParagraphs(added, 60, 60, p => p with { Before = 9, Spacing = 1.5, Align = ParagraphAlign.Center }, "Spacing");

            var box = doc.BoundsOf(added);
            var typed = doc.LayOutTyped(added, doc.RunsOf(added), doc.ParagraphsOf(added), box.Width);
            var (x, top) = doc.TypingOrigin(added, box, typed);
            var fromEditor = typed.Lines.SelectMany(l => l.Pieces.Select(p => (p.Text, X: x + l.Carets[p.Start - l.Start], Y: top - l.Baseline))).ToList();
            var onPage = doc.PlacedPieces(added);
            Assert.Equal(onPage.Select(p => p.Text), fromEditor.Select(p => p.Text));
            for (var i = 0; i < onPage.Count; i++)
            {
                Assert.Equal(onPage[i].X, fromEditor[i].X, 0.01);
                Assert.Equal(onPage[i].Y, fromEditor[i].Y, 0.01);
            }

            // The editor is as tall as the text on the page, and every place in the words has a caret.
            Assert.Equal(box.Height, typed.Height, 0.01);
            var text = doc.TextOf(added);
            for (var at = 0; at <= text.Length; at++)
            {
                Assert.Contains(typed.Lines, l => at >= l.Start && at <= l.End);
            }

            // A line ends where its last letter's caret is: letter spacing and the first indent are in the carets.
            var first = typed.Lines[0];
            Assert.Equal(18 + 12, first.Carets[0], 0.01);
            Assert.Equal(first.Pieces[^1].X + first.Pieces[^1].Width, first.Carets[^1], 0.01);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Each_paragraph_has_its_own_alignment_and_justified_lines_fill_the_width()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 200, "Centred\nRight\nJustified words run on and on across the whole of the width here", Plain);
                doc.SetParagraphs(added, 0, 0, p => p with { Align = ParagraphAlign.Center }, "Centre");
                doc.SetParagraphs(added, 8, 8, p => p with { Align = ParagraphAlign.Right }, "Right");
                doc.SetParagraphs(added, 14, 14, p => p with { Align = ParagraphAlign.Justify }, "Justify");
                var lines = doc.LayOut(added);
                Assert.Equal((200 - lines[0].Width) / 2, lines[0].Left, 0.01);
                Assert.Equal(200, lines[1].Right, 0.01);
                var justified = lines.Where(l => l.Paragraph == 2).ToList();
                Assert.True(justified.Count >= 2);
                Assert.All(justified.SkipLast(1), l => Assert.Equal(200, l.Right, 0.01));
                Assert.True(justified[^1].Right < 199); // The paragraph's last line isn't spread.
                await doc.SaveAsync();
            }

            var runs = await Runs(path);
            var centred = Assert.Single(runs, r => r.Text.Trim() == "Centred");
            var right = Assert.Single(runs, r => r.Text.Trim() == "Right");
            Assert.Equal(72 + 100, (centred.Bounds.Left + centred.Bounds.Right) / 2, 1.5);
            Assert.Equal(272, right.Bounds.Right, 1.5);

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal([ParagraphAlign.Center, ParagraphAlign.Right, ParagraphAlign.Justify], doc.ParagraphsOf(added).Select(p => p.Align));
                Assert.Equal("Centred\nRight\nJustified words run on and on across the whole of the width here", doc.TextOf(added));
                Assert.Equal(200, doc.BoundsOf(added).Width, 0.5);
                Assert.Equal(72, doc.BoundsOf(added).Left, 0.5);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Line_spacing_and_space_between_paragraphs_move_the_lines_down()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var added = doc.AddText(0, 72, 500, 300, "One\nTwo\nThree", Plain);
            var single = doc.BoundsOf(added).Height;
            Assert.Equal(3 * 12 * 1.15, single, 0.01);

            doc.SetParagraphs(added, 0, 13, p => p with { Spacing = 2 }, "Double");
            Assert.Equal(3 * 12 * 1.15 * 2, doc.BoundsOf(added).Height, 0.01);

            doc.SetParagraphs(added, 4, 4, p => p with { Before = 10, After = 6 }, "Spacing");
            Assert.Equal(3 * 12 * 1.15 * 2 + 16, doc.BoundsOf(added).Height, 0.01);

            doc.SetParagraphs(added, 0, 13, p => p with { Exactly = 20 }, "Exactly");
            Assert.Equal(3 * 20 + 16, doc.BoundsOf(added).Height, 0.01);

            doc.Undo.Undo();
            doc.Undo.Undo();
            doc.Undo.Undo();
            Assert.Equal(single, doc.BoundsOf(added).Height, 0.01);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Indents_narrow_the_lines_and_a_first_line_indent_moves_only_the_first()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var added = doc.AddText(0, 72, 500, 200, "Words that wrap onto a second line and then a third one too", Plain);
            doc.SetParagraphs(added, 0, 0, p => p with { LeftIndent = 20, FirstIndent = 15, RightIndent = 10 }, "Indent");
            var lines = doc.LayOut(added);
            Assert.Equal(35, lines[0].Left, 0.01);
            Assert.All(lines.Skip(1), l => Assert.Equal(20, l.Left, 0.01));
            Assert.All(lines, l => Assert.True(l.Right <= 190.01));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Letter_and_word_spacing_widen_the_words_and_survive_saving()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = (await doc.TextLinesAsync(0)).Single();
                var plain = doc.MeasureIn(line, "Please write clearly.", doc.StyleOf(line));
                doc.StyleRange(line, 0, 6, s => s with { LetterSpacing = 3 }, "Spacing");
                Assert.Equal(plain + 6 * 3, doc.BoundsOf(line).Width, 0.5);
                doc.StyleRange(line, 7, 21, s => s with { WordSpacing = 10 }, "Word spacing");
                Assert.Equal(plain + 6 * 3 + 10, doc.BoundsOf(line).Width, 0.5);
                await doc.SaveAsync();
            }

            // Spaced letters are written one by one, in their places.
            var runs = await Runs(path);
            var p = Assert.Single(runs, r => r.Text.Trim() == "P");
            var l = Assert.Single(runs, r => r.Text.Trim() == "l");
            Assert.True(l.Bounds.Left - p.Bounds.Right > 3);

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var item = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal("Please write clearly.", doc.TextOf(item));
                var spaced = doc.RunsOf(item);
                Assert.Equal(3, Assert.Single(spaced, r => r.Text == "Please").Style.LetterSpacing);
                Assert.Equal(10, Assert.Single(spaced, r => r.Text.Contains("clearly", StringComparison.Ordinal)).Style.WordSpacing);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Enter_in_a_line_of_the_file_makes_it_two_paragraphs_that_reopen_as_typed()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = (await doc.TextLinesAsync(0)).Single();
                doc.EditText(line, "Please write\nclearly.");
                Assert.Equal(["Please write", "clearly."], doc.LayOut(line).Select(l => l.Text));
                var bounds = doc.BoundsOf(line);
                Assert.True(bounds.Height > 2 * 12);
                Assert.Equal(line.Bounds.Top, bounds.Top, 0.5);
                await doc.SaveAsync();
            }

            var runs = await Runs(path);
            var first = Assert.Single(runs, r => r.Text.Trim() == "Please write");
            var second = Assert.Single(runs, r => r.Text.Trim() == "clearly.");
            Assert.Equal(650, first.Y, 0.5);
            Assert.Equal(650 - 12 * 1.15, second.Y, 0.5);
            Assert.Equal(first.X, second.X, 0.5);

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var item = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal("Please write\nclearly.", doc.TextOf(item));
                Assert.Equal(["Please write", "clearly."], doc.LinesOf(item));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
