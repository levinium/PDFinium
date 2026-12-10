using System.Text;
using PDFinium.Core;
using PDFinium.Core.Document;
using PDFinium.Core.Pdf;

namespace PDFinium.Tests;

/// <summary>Sanitized copies: what the file carries out of sight is gone from its bytes.</summary>
public class SanitizeTests
{
    /// <summary>
    /// One page carrying a script that runs on opening, a document script, an attached file,
    /// a comment, a web link, a link that runs a script and private data from another program.
    /// </summary>
    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-sanitize-" + Guid.NewGuid().ToString("N") + ".pdf");
        const string attached = "secret attachment text";
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            catalogExtra: "/OpenAction 6 0 R /PieceInfo << /Other << /Private (app private data) >> >> "
                + "/Names << /EmbeddedFiles << /Names [(notes.txt) << /Type /Filespec /F (notes.txt) /EF << /F 7 0 R >> >>] >> /JavaScript << /Names [(init) 6 0 R] >> >>",
            pageExtra: _ => "/Annots [8 0 R 9 0 R 10 0 R]",
            extraObjects:
            [
                "<< /S /JavaScript /JS (var hiddenScript = 1;) >>",
                $"<< /Type /EmbeddedFile /Length {attached.Length} >>\nstream\n{attached}\nendstream",
                "<< /Type /Annot /Subtype /Text /Rect [72 700 92 720] /Contents (private comment) >>",
                "<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /A << /S /URI /URI (https://example.com/) >> >>",
                "<< /Type /Annot /Subtype /Link /Rect [72 560 200 580] /A 6 0 R >>",
            ]));
        return path;
    }

    private static string Text(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    [Fact]
    public async Task Hidden_data_is_gone_and_the_page_stays()
    {
        var path = Pdf();
        var copy = path + ".clean.pdf";
        var some = path + ".some.pdf";
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                // Two saves: the first title is only in an earlier version of the file.
                doc.SetInfo(doc.Info with { Title = "Budget draft secret" });
                await doc.SaveAsync();
                doc.SetInfo(doc.Info with { Title = "Final" });
                await doc.SaveAsync();
                Assert.Contains("Budget draft secret", Text(path));

                var removed = await doc.SaveSanitizedCopyAsync(copy, SanitizeParts.All);
                Assert.Equal(
                    ["Attached files", "Comments", "Earlier saved versions", "Private data left by other programs", "Scripts and risky actions", "Title, author and other properties"],
                    removed.Order(StringComparer.Ordinal));

                var partly = await doc.SaveSanitizedCopyAsync(some, SanitizeParts.Scripts);
                Assert.DoesNotContain("Comments", partly);
                Assert.Equal(path, doc.Path);
            }

            var clean = Text(copy);
            foreach (var hidden in (string[])["hiddenScript", "secret attachment", "private comment", "app private data", "Budget draft secret", "Final", "notes.txt"])
            {
                Assert.DoesNotContain(hidden, clean);
            }

            Assert.Contains("https://example.com/", clean); // Web links stay.
            await using (var cleaned = await DocumentSession.OpenAsync(copy))
            {
                Assert.Single(await cleaned.Pdfium.GetPageSizesAsync());
                Assert.Empty(cleaned.Attachments);
                Assert.Equal("", cleaned.Info.Title);
                Assert.Contains("Page 1", string.Join(" ", (await cleaned.TextLinesAsync(0)).Select(l => l.Text)), StringComparison.Ordinal);
            }

            // Only scripts asked for: the rest stays, earlier versions still go.
            var partial = Text(some);
            Assert.DoesNotContain("hiddenScript", partial);
            Assert.DoesNotContain("Budget draft secret", partial);
            Assert.Contains("Final", partial);
            Assert.Contains("private comment", partial);
            Assert.Contains("secret attachment", partial);
        }
        finally
        {
            File.Delete(path);
            File.Delete(copy);
            File.Delete(some);
        }
    }
}
