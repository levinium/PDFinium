using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Moving, removing, turning, adding and copying pages, saved and undone.</summary>
public class PageChangeTests
{
    private static async Task<string[]> FirstWords(DocumentSession doc)
    {
        var words = new string[doc.Pages.Count];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = (await doc.TextLinesAsync(i)).FirstOrDefault()?.Text ?? "";
        }

        return words;
    }

    private static string Temp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-pages-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Pages_change_save_and_undo_with_their_comments()
    {
        var path = Temp(SamplePdf.Create([0, 0, 0]));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Comments.Add(new Comment { PageIndex = 2, Rect = new PdfRect(100, 600, 120, 620), Text = "On page three" });

                await doc.ChangePagesAsync("Move page", [new PageStep.Move([2], 0)]);
                Assert.Equal(["Page 3", "Page 1", "Page 2"], await FirstWords(doc));
                Assert.Equal(0, Assert.Single(doc.Comments).PageIndex);

                await doc.ChangePagesAsync("Delete page", [new PageStep.Delete([1])]);
                Assert.Equal(["Page 3", "Page 2"], await FirstWords(doc));

                await doc.ChangePagesAsync("Rotate page", [new PageStep.Rotate([1], 1)]);
                Assert.Equal(90, doc.Pages[1].Geometry.Rotate);

                await doc.ChangePagesAsync("Add page", [new PageStep.Blank(2, 300, 400)]);
                Assert.Equal((300, 400), (doc.Pages[2].Geometry.Width, doc.Pages[2].Geometry.Height));

                await doc.ChangePagesAsync("Duplicate page", [new PageStep.Copy([0], 1)]);
                Assert.Equal(["Page 3", "Page 3", "Page 2", ""], await FirstWords(doc));

                // Undo goes back one page change at a time, then takes the comment away.
                doc.Undo.Undo();
                Assert.Equal(3, doc.Pages.Count);
                doc.Undo.Undo();
                doc.Undo.Undo();
                doc.Undo.Undo();
                doc.Undo.Undo();
                Assert.Equal(["Page 1", "Page 2", "Page 3"], await FirstWords(doc));
                Assert.Equal(2, Assert.Single(doc.Comments).PageIndex);
                doc.Undo.Undo();
                Assert.Empty(doc.Comments);

                // Redo all of it, then save.
                while (doc.Undo.CanRedo)
                {
                    doc.Undo.Redo();
                }

                Assert.Equal(4, doc.Pages.Count);
                await doc.SaveAsync();
                Assert.False(doc.Undo.CanUndo);
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(["Page 3", "Page 3", "Page 2", ""], await FirstWords(doc));
                Assert.Equal(90, doc.Pages[2].Geometry.Rotate);
                // The copied page brought its comment with it.
                Assert.All(doc.Comments, c => Assert.Equal("On page three", c.Text));
                Assert.Equal([0, 1], doc.Comments.Select(c => c.PageIndex).Order());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pages_from_another_file_go_in_and_pages_come_out_as_a_new_file()
    {
        var path = Temp(SamplePdf.Create([0, 0]));
        var other = SamplePdf.Create([0, 0, 0], content: i => $"BT /F1 24 Tf 72 700 Td (Other {i + 1}) Tj ET");
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            Assert.Equal(3, await PdfiumDocument.CountPagesAsync(other));
            await doc.ChangePagesAsync("Insert pages", [new PageStep.Insert(1, other, [2, 0])]);
            Assert.Equal(["Page 1", "Other 3", "Other 1", "Page 2"], await FirstWords(doc));

            var extracted = await doc.ExtractPagesAsync([3, 1]);
            var outPath = Temp(extracted);
            try
            {
                await using var part = await DocumentSession.OpenAsync(outPath);
                Assert.Equal(["Page 2", "Other 3"], await FirstWords(part));
            }
            finally
            {
                File.Delete(outPath);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
