using PDFinium.Core;
using PDFinium.Core.Navigation;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Bookmarks are read with every kind of target, edited, saved, and follow their pages.</summary>
public class BookmarkTests
{
    private static string Sample()
    {
        string[] extra =
        [
            "<< /Type /Outlines /First 11 0 R /Last 13 0 R /Count 3 >>",
            "<< /Title (Intro) /Parent 10 0 R /Next 12 0 R /Dest [4 0 R /XYZ 0 700 0] >>",
            "<< /Title (Named) /Parent 10 0 R /Prev 11 0 R /Next 13 0 R /Dest (chap) /First 14 0 R /Last 14 0 R /Count -1 /F 2 /C [1 0 0] >>",
            "<< /Title (Web) /Parent 10 0 R /Prev 12 0 R /A << /S /URI /URI (https://example.org) >> >>",
            "<< /Title (Child) /Parent 12 0 R /A << /S /GoTo /D [6 0 R /Fit] >> >>",
        ];
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-bookmarks-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0, 0, 0],
            catalogExtra: "/Outlines 10 0 R /Names << /Dests << /Names [(chap) [5 0 R /FitH 500]] >> >>",
            extraObjects: extra));
        return path;
    }

    [Fact]
    public async Task Bookmarks_are_read_edited_saved_and_follow_their_pages()
    {
        var path = Sample();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var o = doc.Outline;
                Assert.Equal(["Intro", "Named", "Web"], o.Select(b => b.Title));
                Assert.Equal((0, 700.0), (o[0].PageIndex, o[0].Top));
                Assert.Equal((1, 500.0, true, 0xFF0000u, false), (o[1].PageIndex, o[1].Top, o[1].Bold, o[1].Color, o[1].Open));
                Assert.Equal("https://example.org", o[2].Uri);
                Assert.Equal((2, (double?)null), (o[1].Children[0].PageIndex, o[1].Children[0].Top));

                // Rename, add one at the end, and put it under the one above it.
                var tree = Outline.Replace(o, [0], o[0] with { Title = "Introduction" });
                tree = Outline.Insert(tree, [3], new Bookmark("Appendix", 2, 300, []));
                (tree, var at) = Outline.Indent(tree, [3]);
                Assert.Equal([2, 0], at);
                doc.SetOutline(tree, "Add bookmark");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var o = doc.Outline;
                Assert.Equal(["Introduction", "Named", "Web"], o.Select(b => b.Title));
                Assert.Equal(("Appendix", 2, 300.0), (o[2].Children[0].Title, o[2].Children[0].PageIndex, o[2].Children[0].Top));
                Assert.True(o[2].Open);
                Assert.Equal("Child", Assert.Single(o[1].Children).Title);
                Assert.True(o[1].Bold);

                // Moving page 1 to the end: the bookmark goes with it. Deleting it: the bookmark has no page.
                await doc.ChangePagesAsync("Move page", [new PageStep.Move([0], 2)]);
                Assert.Equal(2, doc.Outline[0].PageIndex);
                Assert.Equal(0, doc.Outline[1].PageIndex);
                await doc.ChangePagesAsync("Delete page", [new PageStep.Delete([2])]);
                Assert.Equal(-1, doc.Outline[0].PageIndex);
                Assert.Equal("No page", doc.Outline[0].TargetText);
                doc.Undo.Undo();
                doc.Undo.Undo();
                Assert.Equal(0, doc.Outline[0].PageIndex);

                // Removing every bookmark leaves the file with none.
                doc.SetOutline([], "Delete bookmarks");
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Empty(doc.Outline);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Bookmarks_move_up_and_out()
    {
        IReadOnlyList<Bookmark> tree = [new("A", 0, null, [new("A1", 0, null, []), new("A2", 0, null, [])]), new("B", 1, null, [])];
        var (moved, at) = Outline.Move(tree, [0, 1], -1);
        Assert.Equal(["A2", "A1"], moved[0].Children.Select(b => b.Title));
        Assert.Equal([0, 0], at);
        (moved, at) = Outline.Outdent(moved, [0, 0]);
        Assert.Equal(["A", "A2", "B"], moved.Select(b => b.Title));
        Assert.Equal([1], at);
        Assert.Equal(4, Outline.Count(moved));
    }
}
