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

    [Fact]
    public async Task Highlights_underlines_and_strikeouts_survive_saving()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                PdfRect[] lines = [new(72, 700, 300, 714), new(72, 684, 180, 698)];
                doc.Comments.Add(new Comment { Kind = CommentKind.Highlight, Quads = lines, Rect = new PdfRect(72, 684, 300, 714), Color = 0xFFE14D, Text = "Key point" });
                doc.Comments.Add(new Comment { Kind = CommentKind.StrikeOut, Quads = [new(72, 600, 150, 612)], Rect = new PdfRect(72, 600, 150, 612), Color = 0xC62828 });
                await doc.SaveAsync();
            }

            var annots = PageAnnots(path, 0);
            Assert.Equal(["Highlight", "StrikeOut"], annots.Select(d => ((NameToken)d.Data["Subtype"]).Data));
            Assert.All(annots, d => Assert.True(d.Data.ContainsKey("AP") && d.Data.ContainsKey("QuadPoints")));

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var highlight = doc.Comments[0];
                Assert.Equal(CommentKind.Highlight, highlight.Kind);
                Assert.Equal(2, highlight.Quads.Count);
                Assert.Equal(new PdfRect(72, 684, 180, 698), highlight.Quads[1]);
                Assert.Equal("Key point", highlight.Text);
                Assert.Equal(0xFFE14Du, highlight.Color);
                Assert.Equal(CommentKind.StrikeOut, doc.Comments[1].Kind);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Text_boxes_survive_saving_and_editing()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Comments.Add(new Comment
                {
                    Kind = CommentKind.TextBox,
                    Rect = new PdfRect(100, 600, 220, 620),
                    Text = "Approved by the board (see minutes)",
                    FontSize = 14,
                    Color = 0x1565C0,
                });
                await doc.SaveAsync();
            }

            var annot = Assert.Single(PageAnnots(path, 0));
            Assert.Equal("FreeText", ((NameToken)annot.Data["Subtype"]).Data);
            Assert.Equal("/Helv 14 Tf 0.082 0.396 0.753 rg", ((StringToken)annot.Data["DA"]).Data);
            Assert.True(annot.Data.ContainsKey("AP"));

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var box = Assert.Single(doc.Comments);
                Assert.Equal(CommentKind.TextBox, box.Kind);
                Assert.Equal("Approved by the board (see minutes)", box.Text);
                Assert.Equal(14, box.FontSize);
                Assert.Equal(0x1565C0u, box.Color);
                Assert.Equal(100, box.Rect.Left);
                Assert.Equal(620, box.Rect.Top);

                // Wrapped to its 120pt width: three lines, so the saved box is three lines tall.
                Assert.Equal(["Approved by the", "board (see", "minutes)"], TextBoxLayout.Lines(box));
                Assert.Equal(2 * TextBoxLayout.Inset + 3 * 14 * TextBoxLayout.LineSpacing, box.Rect.Top - box.Rect.Bottom, 3);

                box.Text = "Approved";
                box.FontSize = 10;
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var box = Assert.Single(doc.Comments);
                Assert.Equal("Approved", box.Text);
                Assert.Equal(10, box.FontSize);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Shapes_survive_saving_and_editing()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Comments.Add(new Comment { Kind = CommentKind.Rectangle, Rect = new PdfRect(50, 500, 200, 560), Color = 0x1565C0, LineWidth = 3 });
                doc.Comments.Add(new Comment { Kind = CommentKind.Ellipse, Rect = new PdfRect(250, 500, 330, 560), Color = 0xC62828 });
                var ends = new PdfRect(400, 400, 300, 450);
                doc.Comments.Add(new Comment { Kind = CommentKind.Arrow, Ends = ends, Rect = Comment.LineBounds(ends, 2, true), Color = 0x2E7D32 });
                doc.Comments.Add(new Comment { Kind = CommentKind.Whiteout, Rect = new PdfRect(60, 300, 160, 320), Color = 0xFFFFFF, LineWidth = 0 });
                await doc.SaveAsync();
            }

            var annots = PageAnnots(path, 0);
            Assert.Equal(["Square", "Circle", "Line", "Square"], annots.Select(d => ((NameToken)d.Data["Subtype"]).Data));
            Assert.All(annots, d => Assert.True(d.Data.ContainsKey("AP")));

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal([CommentKind.Rectangle, CommentKind.Ellipse, CommentKind.Arrow, CommentKind.Whiteout], doc.Comments.Select(c => c.Kind));
                var rectangle = doc.Comments[0];
                Assert.Equal(new PdfRect(50, 500, 200, 560), rectangle.Rect);
                Assert.Equal(3, rectangle.LineWidth);
                Assert.Equal(0x1565C0u, rectangle.Color);
                var arrow = doc.Comments[2];
                Assert.Equal(new PdfRect(400, 400, 300, 450), arrow.Ends);
                Assert.Equal(0xFFFFFFu, doc.Comments[3].Color);

                arrow.Ends = new PdfRect(400, 400, 500, 350);
                arrow.Rect = Comment.LineBounds(arrow.Ends, arrow.LineWidth, true);
                rectangle.LineWidth = 1;
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(new PdfRect(400, 400, 500, 350), doc.Comments[2].Ends);
                Assert.Equal(1, doc.Comments[0].LineWidth);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Ink_survives_saving_moving_and_a_see_through_highlighter()
    {
        var path = TempPdf();
        try
        {
            IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes = [[(100, 500), (120, 520), (140, 505)], [(150, 500)]];
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var frame = Ink.Bounds(strokes, 2);
                doc.Comments.Add(new Comment { Kind = CommentKind.Ink, InkStrokes = strokes, InkFrame = frame, Rect = frame, LineWidth = 2, Color = 0x1F3A93 });
                IReadOnlyList<IReadOnlyList<(double X, double Y)>> marker = [[(100, 400), (300, 400)]];
                var markerFrame = Ink.Bounds(marker, 12);
                doc.Comments.Add(new Comment { Kind = CommentKind.Ink, InkStrokes = marker, InkFrame = markerFrame, Rect = markerFrame, LineWidth = 12, Color = 0xFFE14D, Opacity = 0.35 });
                await doc.SaveAsync();
            }

            var annots = PageAnnots(path, 0);
            Assert.Equal(["Ink", "Ink"], annots.Select(d => ((NameToken)d.Data["Subtype"]).Data));
            Assert.All(annots, d => Assert.True(d.Data.ContainsKey("AP") && d.Data.ContainsKey("InkList")));

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var pen = doc.Comments[0];
                Assert.Equal(CommentKind.Ink, pen.Kind);
                Assert.Equal(2, pen.LineWidth);
                Assert.Equal([(100.0, 500.0), (120.0, 520.0), (140.0, 505.0)], pen.InkPaths()[0].Select(p => (Math.Round(p.X, 2), Math.Round(p.Y, 2))));
                Assert.Single(pen.InkPaths()[1]);
                Assert.Equal(0.35, doc.Comments[1].Opacity, 2);

                // Moving the comment moves its strokes.
                pen.Rect = pen.Rect with { Left = pen.Rect.Left + 50, Right = pen.Rect.Right + 50 };
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(150, doc.Comments[0].InkPaths()[0][0].X, 1);
                Assert.Equal(1, doc.Comments[0].Opacity);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pictures_survive_saving_and_moving()
    {
        var path = TempPdf();
        try
        {
            // 2 x 2 pixels: red, green, blue, and a see-through white.
            byte[] rgba = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 0];
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Comments.Add(new Comment { Kind = CommentKind.Image, Image = new ImageData(2, 2, rgba, null), Rect = new PdfRect(100, 100, 200, 200) });
                await doc.SaveAsync();
            }

            var stamp = Assert.Single(PageAnnots(path, 0));
            Assert.Equal("Stamp", ((NameToken)stamp.Data["Subtype"]).Data);

            // PDFium leaves PDFinium's own pictures to the app (which draws them where they are now):
            // the page it renders is white where the red pixel would be.
            await using (var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path)))
            {
                var pixels = new byte[612 * 792 * 4];
                await pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
                var at = ((792 - 175) * 612 + 125) * 4;
                Assert.Equal((255, 255, 255), (pixels[at + 2], pixels[at + 1], pixels[at]));
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var picture = Assert.Single(doc.Comments);
                Assert.Equal(CommentKind.Image, picture.Kind);
                Assert.Equal(rgba, picture.Image!.Rgba);
                picture.Rect = new PdfRect(300, 300, 350, 350);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var picture = Assert.Single(doc.Comments);
                Assert.Equal(new PdfRect(300, 300, 350, 350), picture.Rect);
                Assert.Equal(rgba, picture.Image!.Rgba);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Reading_a_jpeg_frame()
    {
        // SOI, an APP0 segment, then a baseline frame: 8 bits, 480 high, 640 wide, 3 channels.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0xE0, 0x02, 0x80, 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal((640, 480, 3), ImageData.JpegFrame(jpeg));
        Assert.Null(ImageData.JpegFrame([0x89, 0x50, 0x4E, 0x47]));
    }

    private static PageChar Ch(char c, double left, double bottom, double width = 6, double height = 10) =>
        new(c, new PdfRect(left, bottom, left + width, bottom + height), 10, false);

    [Fact]
    public void Picking_text_by_line()
    {
        // "Hello world" on one line, "Next" on the line below, as PDFium orders them.
        List<PageChar> chars = [];
        var x = 100.0;
        foreach (var c in "Hello world")
        {
            chars.Add(Ch(c, x, 700));
            x += 6;
        }

        chars.Add(new PageChar(13, default, 10, true)); // PDFium's generated line break.
        chars.Add(new PageChar(10, default, 10, true));
        x = 100;
        foreach (var c in "Next")
        {
            chars.Add(Ch(c, x, 685));
            x += 6;
        }

        Assert.Equal(0, TextSelection.CharAt(chars, 101, 705));
        Assert.Equal(10, TextSelection.CharAt(chars, 400, 705)); // Past the end of the line: its last letter.
        Assert.Equal(-1, TextSelection.CharAt(chars, 400, 300));

        var lines = TextSelection.Lines(chars, 6, 14);
        Assert.Equal(2, lines.Count);
        Assert.Equal(new PdfRect(136, 700, 166, 710), lines[0]);
        Assert.Equal(new PdfRect(100, 685, 112, 695), lines[1]);
        Assert.Equal("world Ne", TextSelection.Text(chars, 14, 6));
        Assert.Equal("world Ne", TextSelection.TextIn(chars, lines));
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
