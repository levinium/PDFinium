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

    [Fact]
    public async Task Pages_resize_with_or_without_their_content_and_crop()
    {
        var path = Temp(SamplePdf.Create([0, 0, 90]));
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var line = new Comment { Kind = CommentKind.Line, PageIndex = 0, Rect = new PdfRect(100, 100, 200, 200), Ends = new PdfRect(100, 100, 200, 200) };
            doc.Comments.Add(line);

            // A4, scaled: the words and the line move with the content.
            await doc.ChangePagesAsync("Page size", [new PageStep.Resize([0], 595, 842, Scale: true)]);
            var g = doc.Pages[0].Geometry;
            Assert.Equal((595, 842), (Math.Round(g.Width), Math.Round(g.Height)));
            var k = Math.Min(595 / 612.0, 842 / 792.0);
            var words = (await doc.TextLinesAsync(0)).Single();
            Assert.Equal((Math.Round(72 * k), Math.Round(700 * k + (842 - 792 * k) / 2)), (Math.Round(words.X), Math.Round(words.Y)));
            Assert.Equal(24 * k, words.Size, 0.1);
            var ends = Assert.Single(doc.Comments).Ends;
            Assert.Equal(Math.Round(100 * k), Math.Round(ends.Left));
            Assert.Equal(Math.Round(200 * k + (842 - 792 * k) / 2), Math.Round(ends.Top));
            Assert.Single(doc.Comments);

            // Not scaled: bigger paper round content that stays where it is.
            await doc.ChangePagesAsync("Page size", [new PageStep.Resize([1], 792, 1224, Scale: false)]);
            g = doc.Pages[1].Geometry;
            Assert.Equal((792, 1224), (Math.Round(g.Width), Math.Round(g.Height)));
            words = (await doc.TextLinesAsync(1)).Single();
            Assert.Equal((72, 700, 24), (Math.Round(words.X), Math.Round(words.Y), Math.Round(words.Size)));

            // A turned page: the size is as it is shown, and so are the margins.
            await doc.ChangePagesAsync("Page size", [new PageStep.Resize([2], 842, 595, Scale: true)]);
            Assert.Equal((842, 595), (Math.Round(doc.Pages[2].Geometry.Width), Math.Round(doc.Pages[2].Geometry.Height)));
            await doc.ChangePagesAsync("Crop", [new PageStep.CropMargins([2], 10, 20, 30, 40)]);
            Assert.Equal((802, 535), (Math.Round(doc.Pages[2].Geometry.Width), Math.Round(doc.Pages[2].Geometry.Height)));

            await Assert.ThrowsAsync<PdfiumException>(() => doc.ChangePagesAsync("Crop", [new PageStep.CropMargins([0], 300, 0, 300, 0)]));

            doc.Undo.Undo();
            doc.Undo.Undo();
            doc.Undo.Undo();
            doc.Undo.Undo();
            Assert.Equal((612, 792), (doc.Pages[0].Geometry.Width, doc.Pages[0].Geometry.Height));
            Assert.Equal(new PdfRect(100, 100, 200, 200), Assert.Single(doc.Comments).Ends);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
