using PDFinium.Core;

namespace PDFinium.Tests;

/// <summary>Headers, footers, page numbers and Bates numbers go on the page as text and are saved.</summary>
public class HeaderFooterTests
{
    [Fact]
    public async Task Page_numbers_and_Bates_numbers_are_stamped_and_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-hf-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 0, 90]));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var spec = new HeaderFooter { BottomCenter = "Page {page} of {pages}", TopRight = "{bates}", BatesPrefix = "ACME-", BatesStart = 7, BatesDigits = 4 };
                Assert.Equal(2, doc.AddHeaderFooter(spec, [0, 1, 2], new DateTime(2026, 12, 9))); // The turned page is left out.
                Assert.Equal(4, doc.Added.Count);
                doc.Undo.Undo();
                Assert.Empty(doc.Added);
                doc.Undo.Redo();
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var first = (await doc.TextLinesAsync(0)).Select(l => l.Text.Trim()).ToList();
                var second = (await doc.TextLinesAsync(1)).Select(l => l.Text.Trim()).ToList();
                Assert.Contains("Page 1 of 3", first);
                Assert.Contains("ACME-0007", first);
                Assert.Contains("Page 2 of 3", second);
                Assert.Contains("ACME-0008", second);

                var right = (await doc.TextLinesAsync(0)).Single(l => l.Text.Trim() == "ACME-0007");
                Assert.InRange(right.Bounds.Right, 612 - 36 - 3, 612 - 36 + 3);
                Assert.InRange(right.Bounds.Top, 792 - 36 - 3, 792 - 36 + 1);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
