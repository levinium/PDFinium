using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using UglyToad.PdfPig.Tokens;
using Xunit;

namespace PDFinium.Tests;

public class CommentTests
{
    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-test-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 0]));
        return path;
    }

    private static List<DictionaryToken> PageAnnots(string path, int page)
    {
        using var source = PdfSource.Open(File.ReadAllBytes(path));
        return [.. (source.Get<ArrayToken>(source.Pages[page].Dict, "Annots")?.Data ?? []).Select(t => (DictionaryToken)source.Resolve(t)!)];
    }

    [Fact]
    public async Task Notes_replies_and_resolved_state_survive_saving()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var note = new Comment { PageIndex = 1, Rect = new PdfRect(100, 600, 120, 620), Author = "Ana", Text = "Café prices: check ✓" };
                doc.Comments.Add(note);
                doc.Comments.Add(new Comment { InReplyTo = note, PageIndex = 1, Rect = note.Rect, Author = "Ben", Text = "Done" });
                note.Resolved = true;
                await doc.SaveAsync();
            }

            // Note, its popup, the reply and the review state, on page 2 only.
            Assert.Empty(PageAnnots(path, 0));
            var annots = PageAnnots(path, 1);
            Assert.Equal(4, annots.Count);
            Assert.Single(annots, d => ((NameToken)d.Data["Subtype"]).Data == "Popup");
            Assert.Single(annots, d => d.Data.ContainsKey("StateModel"));
            Assert.Single(annots, d => d.Data.ContainsKey("IRT") && !d.Data.ContainsKey("StateModel"));

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(2, doc.Comments.Count);
                var note = doc.Comments[0];
                var reply = doc.Comments[1];
                Assert.Equal("Café prices: check ✓", note.Text);
                Assert.Equal("Ana", note.Author);
                Assert.True(note.Resolved);
                Assert.Equal(1, note.PageIndex);
                Assert.Same(note, reply.InReplyTo);
                Assert.Equal("Done", reply.Text);
                Assert.False(doc.Undo.IsDirty);

                // Edit, reopen and delete the reply; only those changes are written.
                note.Text = "Café prices: checked";
                note.Rect = new PdfRect(200, 500, 220, 520);
                note.Resolved = false;
                doc.Comments.Remove(reply);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var note = Assert.Single(doc.Comments);
                Assert.Equal("Café prices: checked", note.Text);
                Assert.Equal(new PdfRect(200, 500, 220, 520), note.Rect);
                Assert.False(note.Resolved);
                doc.Comments.Remove(note);
                await doc.SaveAsync();
            }

            // Deleting the note takes its popup and review states with it.
            Assert.Empty(PageAnnots(path, 1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Adding_and_deleting_comments_undo()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var note = new Comment { Rect = new PdfRect(10, 10, 30, 30), Text = "a" };
            doc.Comments.Add(note);
            note.Text = "ab";
            note.Text = "abc";
            Assert.Equal("Edit comment", doc.Undo.UndoName);
            doc.Undo.Undo();
            Assert.Equal("a", note.Text);
            doc.Undo.Undo();
            Assert.Empty(doc.Comments);
            Assert.False(doc.Undo.IsDirty);
            doc.Undo.Redo();
            Assert.Same(note, Assert.Single(doc.Comments));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("D:20261209143005-05'00'", 2026, 12, 9, 14, 30, 5, -5)]
    [InlineData("D:20261209", 2026, 12, 9, 0, 0, 0, 0)]
    [InlineData("D:20261209143005Z", 2026, 12, 9, 14, 30, 5, 0)]
    public void Pdf_dates_parse(string text, int y, int mo, int d, int h, int mi, int s, int offset)
    {
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.FromHours(offset)), CommentReader.ParseDate(text));
        Assert.Equal(CommentReader.ParseDate(text), CommentReader.ParseDate(CommentReader.FormatDate(CommentReader.ParseDate(text)!.Value)));
    }
}
