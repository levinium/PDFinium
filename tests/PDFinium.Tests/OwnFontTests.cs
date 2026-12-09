using PDFinium.Core;
using PDFinium.Core.Text;

namespace PDFinium.Tests;

/// <summary>Edited words stay in the file's own font when it has every character typed.</summary>
public class OwnFontTests
{
    // Every character 0.6 wide: nothing like Times, so measuring in the wrong font shows.
    private static readonly string Georgia =
        "/F2 << /Type /Font /Subtype /TrueType /BaseFont /Georgia /FirstChar 32 /LastChar 122 /Encoding /WinAnsiEncoding /Widths ["
        + string.Join(" ", Enumerable.Repeat("600", 91)) + "] >>";

    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-font-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], fontsExtra: Georgia, content: _ => "BT /F2 20 Tf 72 700 Td (Hello world) Tj ET"));
        return path;
    }

    private static async Task<string> SavedFont(string path)
    {
        await using var doc = await DocumentSession.OpenAsync(path);
        var line = Assert.Single(await doc.TextLinesAsync(0));
        return line.OwnFont + " | " + line.Text;
    }

    [Theory]
    [InlineData("Hello low", true)]
    [InlineData("Hello Zed", false)]
    public async Task Words_keep_the_font_when_it_has_their_characters(string words, bool keeps)
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = Assert.Single(await doc.TextLinesAsync(0));
                Assert.Equal(0.6, line.Advances['o'], 0.001);
                doc.EditText(line, words);
                Assert.Equal(keeps, doc.OwnFontOf(line) != null);
                if (keeps)
                {
                    Assert.Equal(words.Length * 0.6 * 20, doc.BoundsOf(line).Width, 0.5);
                }

                await doc.SaveAsync();
            }

            var saved = await SavedFont(path);
            Assert.EndsWith(" | " + words, saved, StringComparison.Ordinal);
            Assert.Equal(keeps, saved.StartsWith("Georgia", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_new_weight_draws_the_words_in_a_standard_font()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = Assert.Single(await doc.TextLinesAsync(0));
                doc.Edit(line, e => e with { Bold = true }, "Bold");
                Assert.Null(doc.OwnFontOf(line));
                await doc.SaveAsync();
            }

            // Equal widths read as fixed pitch, so the closest standard font is Courier.
            Assert.StartsWith("Courier-Bold |", await SavedFont(path), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
