using PDFinium.Core;
using PDFinium.Core.Navigation;

namespace PDFinium.Tests;

/// <summary>Split by page count, bookmarks, or the words after a label.</summary>
public class SplitByTests
{
    /// <summary>Six pages of invoices; page 4 has no number, page 6 puts it under the label.</summary>
    private static string Pdf()
    {
        string[] numbers = ["INV-001", "INV-001", "INV-002", "", "INV-003", "below"];
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-splitby-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            new int[numbers.Length],
            content: i => numbers[i] switch
            {
                "" => "BT /F1 12 Tf 72 700 Td (Continued from the page before) Tj ET",
                "below" => "BT /F1 12 Tf 72 700 Td (Invoice No:) Tj ET BT /F1 12 Tf 72 684 Td (INV-004) Tj ET",
                var n => $"BT /F1 12 Tf 72 700 Td (Invoice No: {n}) Tj ET BT /F1 12 Tf 400 700 Td (Date: 12/10/2026) Tj ET",
            }));
        return path;
    }

    [Fact]
    public async Task Pages_split_where_the_number_changes_by_count_and_by_bookmark()
    {
        var path = Pdf();
        var folder = Directory.CreateTempSubdirectory("pdfinium-splitby-").FullName;
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var stem = Path.GetFileNameWithoutExtension(path);
            var cancel = TestContext.Current.CancellationToken;

            var byNumber = await doc.PlanSplitAsync(new SplitRule.WhereTextChanges("invoice no"), cancel: cancel);
            Assert.Equal([("INV-001", "0 1"), ("INV-002", "2 3"), ("INV-003", "4"), ("INV-004", "5")], byNumber.Select(p => (p.Name, string.Join(" ", p.Pages))));

            var byCount = await doc.PlanSplitAsync(new SplitRule.EveryPages(4), cancel: cancel);
            Assert.Equal([$"{stem} pages 1-4", $"{stem} pages 5-6"], byCount.Select(p => p.Name));

            doc.SetOutline([new Bookmark("Intro", 1, null, []), new Bookmark("Second", 3, null, [new Bookmark("Inner", 4, null, [])])], "Bookmarks");
            var byBookmark = await doc.PlanSplitAsync(new SplitRule.AtBookmarks(), cancel: cancel);
            Assert.Equal([($"{stem} page 1", "0"), ("Intro", "1 2"), ("Second", "3 4 5")], byBookmark.Select(p => (p.Name, string.Join(" ", p.Pages))));

            // Only the picked pages, in order.
            var picked = await doc.PlanSplitAsync(new SplitRule.EveryPages(1), [4, 5], cancel);
            Assert.Equal([$"{stem} page 5", $"{stem} page 6"], picked.Select(p => p.Name));

            var files = await doc.SaveSplitAsync([.. byNumber, byNumber[0]], folder, cancel: cancel);
            Assert.Equal(["INV-001.pdf", "INV-002.pdf", "INV-003.pdf", "INV-004.pdf", "INV-001 (2).pdf"], files.Select(Path.GetFileName));
            await using var first = await DocumentSession.OpenAsync(files[0]);
            Assert.Equal(2, (await first.Pdfium.GetPageSizesAsync()).Length);
            Assert.Contains("INV-001", string.Join(" ", (await first.TextLinesAsync(1)).Select(l => l.Text)), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(folder, true);
        }
    }
}
