using PDFinium.Core;
using PDFinium.Core.Annotations;

namespace PDFinium.Tests;

/// <summary>Links to pages and web addresses are read, changed, added and saved; others are left alone.</summary>
public class LinkTests
{
    [Fact]
    public async Task Links_are_read_changed_added_and_saved()
    {
        string[] extra =
        [
            "<< /Type /Annot /Subtype /Link /Rect [72 700 200 720] /Border [0 0 0] /Dest [5 0 R /XYZ null 400 null] >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 650 200 670] /A << /S /URI /URI (https://example.org) >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /A << /S /JavaScript /JS (app.alert(1)) >> >>",
        ];
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-links-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 0], pageExtra: i => i == 0 ? "/Annots [8 0 R 9 0 R 10 0 R]" : "", extraObjects: extra));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var links = doc.Comments.Where(c => c.IsLink).ToList();
                Assert.Equal(2, links.Count); // The script link isn't edited.
                Assert.Equal(LinkTarget.ToPage(1, 400), links[0].Link);
                Assert.Equal("https://example.org", links[1].Link!.Uri);

                links[0].Link = LinkTarget.ToWeb("https://example.com/a");
                links[1].Rect = new(80, 640, 220, 660);
                doc.Comments.Add(new Comment { Kind = CommentKind.Link, PageIndex = 1, Rect = new(10, 10, 60, 30), Link = LinkTarget.ToPage(0) });
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var links = doc.Comments.Where(c => c.IsLink).ToList();
                Assert.Equal(3, links.Count);
                Assert.Equal("https://example.com/a", links[0].Link!.Uri);
                Assert.Equal(80, links[1].Rect.Left, 3);
                Assert.Equal((1, 0, (double?)null), (links[2].PageIndex, links[2].Link!.Page, links[2].Link!.Top));
                Assert.DoesNotContain(doc.Comments, c => c.IsLink && c.Link?.Uri?.StartsWith("javascript", StringComparison.Ordinal) == true);

                // Deleting the page a link goes to leaves it pointing nowhere; undo puts it back.
                await doc.ChangePagesAsync("Delete page", [new Pdfium.PageStep.Delete([0])]);
                Assert.Equal(-1, Assert.Single(doc.Comments, c => c.IsLink).Link!.Page);
                doc.Undo.Undo();
                Assert.Equal(0, doc.Comments.Last(c => c.IsLink).Link!.Page);
            }

            Assert.True(LinkTarget.IsSafeUri("mailto:a@b.org"));
            Assert.False(LinkTarget.IsSafeUri("file:///c:/windows/system32/calc.exe"));
            Assert.False(LinkTarget.IsSafeUri("javascript:alert(1)"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Linked_words_keep_their_lines_and_underline()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-linked-words-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        try
        {
            Pdfium.PdfRect[] lines = [new(300, 700, 500, 714), new(72, 680, 160, 694)];
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var link = new Comment { Kind = CommentKind.Link, PageIndex = 0, Rect = new(72, 680, 500, 714), Quads = lines, Link = LinkTarget.ToWeb("https://example.org/a"), Color = Comment.LinkBlue };
                var mark = new Comment { Kind = CommentKind.Underline, PageIndex = 0, Rect = link.Rect, Quads = lines, Color = Comment.LinkBlue, MarkOf = link };
                link.LinkMark = mark;
                doc.Comments.Add(link);
                doc.Comments.Add(mark);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var link = Assert.Single(doc.Comments, c => c.IsLink);
                Assert.Equal(2, link.Quads.Count);
                Assert.Equal(300, link.Quads[0].Left, 3);
                Assert.Equal("https://example.org/a", link.Link!.Uri);
                var mark = Assert.Single(doc.Comments, c => c.Kind == CommentKind.Underline);
                Assert.Same(mark, link.LinkMark);
                Assert.Same(link, mark.MarkOf);
                Assert.Equal(Comment.LinkBlue, mark.Color);

                // Moved: its lines go with it, and stay saved.
                link.Quads = [.. lines.Select(q => new Pdfium.PdfRect(q.Left, q.Bottom - 100, q.Right, q.Top - 100))];
                link.Rect = new(72, 580, 500, 614);
                mark.Quads = link.Quads;
                mark.Rect = link.Rect;
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var link = Assert.Single(doc.Comments, c => c.IsLink);
                Assert.Equal(600, link.Quads[0].Bottom, 3);
                Assert.Equal(600, link.LinkMark!.Quads[0].Bottom, 3);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
