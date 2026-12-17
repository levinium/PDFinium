using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>
/// How a text box is sized (as wide as its words, a set width, or a set width and height), and
/// the looks Word's Home tab adds: underline, strikethrough, superscript and subscript.
/// </summary>
public class TextBoxSizingTests
{
    private static readonly TextStyle Plain = new(FieldFont.Helvetica, 12, false, false, 0);

    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-size-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => "BT /F1 12 Tf 72 650 Td (Please write clearly.) Tj ET"));
        return path;
    }

    [Fact]
    public async Task Auto_width_text_grows_with_its_words_and_an_indent_moves_them_inside_the_box()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 40, "Words that never wrap however long they get", Plain, TextSizing.AutoWidth);
                var box = doc.BoundsOf(added);
                Assert.Single(doc.LayOut(added));
                Assert.Equal(FontMetrics.Measure(FieldFont.Helvetica, false, false, doc.TextOf(added), 12), box.Width, 0.5);

                doc.SetParagraphs(added, 0, 0, p => p with { LeftIndent = 24 }, "Indent");
                var indented = doc.BoundsOf(added);
                Assert.Equal(box.Left, indented.Left, 0.01);
                Assert.Equal(box.Width + 24, indented.Width, 0.5);
                Assert.Equal(72 + 24, doc.PlacedPieces(added)[0].X, 0.01);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal(TextSizing.AutoWidth, doc.SizingOf(added));
                Assert.Equal(72, doc.BoundsOf(added).Left, 0.5);
                Assert.Single(doc.LayOut(added));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_line_of_the_files_text_given_a_width_wraps_in_it_and_keeps_its_first_baseline()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var line = Assert.Single(await doc.TextLinesAsync(0));
                var (x, baseline) = doc.OriginOf(line);
                var was = doc.BoundsOf(line);

                // An indent on a line of the file's text moves the words, not the line's box.
                doc.SetParagraphs(line, 0, 0, p => p with { LeftIndent = 12 }, "Indent");
                Assert.Equal(was.Left, doc.BoundsOf(line).Left, 0.01);
                Assert.Equal(x + 12, doc.PlacedPieces(line)[0].X, 0.01);
                doc.SetParagraphs(line, 0, 0, p => p with { LeftIndent = 0 }, "Indent");

                // Its right side dragged in: a set width the words wrap to, the left edge and first baseline kept.
                var now = doc.BoundsOf(line);
                doc.ResizeText(line, now with { Right = now.Left + 60 }, TextSizing.AutoHeight);
                Assert.True(doc.Wraps(line));
                Assert.True(doc.LayOut(line).Count > 1);
                var (x2, baseline2) = doc.OriginOf(line);
                Assert.Equal(x, x2, 0.01);
                Assert.Equal(baseline, baseline2, 0.01);
                Assert.Equal(60, doc.BoundsOf(line).Width, 1);

                // Centred in its width: the alignment now means something.
                doc.SetParagraphs(line, 0, 0, p => p with { Align = ParagraphAlign.Center }, "Centre");
                var lines = doc.LayOut(line);
                Assert.All(lines, l => Assert.Equal(doc.BoundsOf(line).Width - l.Width, 2 * l.Left, 0.5));

                // Back to as wide as its words: one line again, its first baseline where it was.
                doc.SetSizing(line, TextSizing.AutoWidth);
                Assert.False(doc.Wraps(line));
                Assert.Single(doc.LayOut(line));
                Assert.Equal(baseline, doc.OriginOf(line).Baseline, 0.01);
                Assert.Equal(x, doc.OriginOf(line).X, 0.01);

                doc.SetSizing(line, TextSizing.AutoHeight);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var text = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal(TextSizing.AutoHeight, doc.SizingOf(text));
                Assert.Equal("Please write clearly.", doc.TextOf(text));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_fixed_box_keeps_its_height_and_grows_only_when_its_words_need_more_room()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 200, "Short", Plain);
                var box = doc.BoundsOf(added);
                doc.ResizeText(added, box with { Bottom = box.Top - 120 }, TextSizing.Fixed);
                Assert.Equal(120, doc.BoundsOf(added).Height, 0.01);

                doc.EditText(added, string.Join(" ", Enumerable.Repeat("many words that fill the box", 20)));
                Assert.True(doc.BoundsOf(added).Height > 120);
                doc.EditText(added, "Short");
                Assert.Equal(120, doc.BoundsOf(added).Height, 0.01);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal(TextSizing.Fixed, doc.SizingOf(added));
                Assert.Equal(120, doc.BoundsOf(added).Height, 0.5);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Words_sit_at_the_middle_or_bottom_of_a_set_height_and_overflow_grows_the_box_away_from_that_edge()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 200, "Short", Plain);
                var fit = doc.BoundsOf(added);
                var topBaseline = doc.OriginOf(added).Baseline;
                doc.ResizeText(added, fit with { Bottom = fit.Top - 100 }, TextSizing.Fixed);
                var set = doc.BoundsOf(added);
                var spare = 100 - fit.Height;

                doc.SetVAlign(added, TextVAlign.Middle);
                Assert.Equal(topBaseline - spare / 2, doc.OriginOf(added).Baseline, 0.05);
                Assert.Equal(set, doc.BoundsOf(added));
                doc.SetVAlign(added, TextVAlign.Bottom);
                Assert.Equal(topBaseline - spare, doc.OriginOf(added).Baseline, 0.05);
                Assert.Equal(topBaseline - spare, doc.PlacedPieces(added)[0].Y, 0.05);

                // Words that need more room grow the box up from its bottom, which stays put.
                doc.EditText(added, string.Join(" ", Enumerable.Repeat("many words that fill the box", 20)));
                var grown = doc.BoundsOf(added);
                Assert.True(grown.Height > 100);
                Assert.Equal(set.Bottom, grown.Bottom, 0.01);
                doc.SetVAlign(added, TextVAlign.Middle);
                Assert.Equal((set.Top + set.Bottom) / 2, (doc.BoundsOf(added).Top + doc.BoundsOf(added).Bottom) / 2, 0.01);
                doc.EditText(added, "Short");

                // Moved, it keeps the height it was given.
                doc.MoveItem(added, set with { Left = set.Left + 10, Right = set.Right + 10 });
                Assert.Equal(100, doc.BoundsOf(added).Height, 0.01);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal(TextVAlign.Middle, doc.VAlignOf(added));
                Assert.Equal(100, doc.BoundsOf(added).Height, 0.5);
                var middleBaseline = doc.OriginOf(added).Baseline;

                // As tall as its words again: they stay where they are.
                doc.SetSizing(added, TextSizing.AutoHeight);
                Assert.Equal(middleBaseline, doc.OriginOf(added).Baseline, 0.05);
                Assert.True(doc.BoundsOf(added).Height < 30);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_box_as_tall_as_its_words_aligned_to_the_bottom_grows_up_and_reopens_where_it_was()
    {
        var path = TempPdf();
        try
        {
            double bottom;
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 200, "One line", Plain);
                doc.EditText(added, "One line");
                doc.SetVAlign(added, TextVAlign.Bottom);
                var before = doc.BoundsOf(added);
                bottom = before.Bottom;

                doc.EditText(added, "One line\nTwo lines\nThree lines");
                var after = doc.BoundsOf(added);
                Assert.Equal(bottom, after.Bottom, 0.01);
                Assert.True(after.Top > before.Top + 20);
                Assert.Equal(doc.OriginOf(added).Baseline, doc.PlacedPieces(added)[0].Y, 0.01);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = Assert.Single((await doc.PageItemsAsync(0)).OfType<AddedText>());
                Assert.Equal(TextVAlign.Bottom, doc.VAlignOf(added));
                Assert.Equal(TextSizing.AutoHeight, doc.SizingOf(added));
                Assert.Equal(bottom, doc.BoundsOf(added).Bottom, 0.5);
                doc.EditText(added, "One line");
                Assert.Equal(bottom, doc.BoundsOf(added).Bottom, 0.5);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_text_box_comment_fits_its_words_or_keeps_a_set_size_and_aligns_them_and_keeps_both_when_saved()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                // As wide and as tall as its words: one line per line typed, kept at its top.
                var fit = new Comment { Kind = CommentKind.TextBox, Rect = new PdfRect(72, 600, 272, 620), Text = "One line\nTwo", Sizing = TextSizing.AutoWidth };
                var fitBox = TextBoxLayout.Bounds(fit);
                Assert.Equal(2, TextBoxLayout.Lines(fit).Count);
                Assert.Equal(620, fitBox.Top, 0.01);
                Assert.Equal(TextBoxLayout.Height(fit), fitBox.Height, 0.01);
                Assert.True(fitBox.Width < 80, $"as wide as its words: {fitBox.Width}");

                // A set height with the words at its bottom; the box grows up once they need more room.
                var low = new Comment { Kind = CommentKind.TextBox, Rect = new PdfRect(72, 400, 200, 500), Text = "Low", Sizing = TextSizing.Fixed, VAlign = TextVAlign.Bottom };
                Assert.Equal(100, TextBoxLayout.Bounds(low).Height, 0.01);
                Assert.Equal(400, TextBoxLayout.WordsTop(low) - TextBoxLayout.Height(low), 0.01);
                low.Text = string.Join("\n", Enumerable.Repeat("Line", 10));
                Assert.Equal(400, TextBoxLayout.Bounds(low).Bottom, 0.01);
                Assert.True(TextBoxLayout.Bounds(low).Top > 500);
                low.Text = "Low";

                // A height that fits its words, aligned to the middle, keeps its middle.
                var middle = new Comment { Kind = CommentKind.TextBox, Rect = new PdfRect(300, 300, 400, 340), Text = "Mid", Sizing = TextSizing.AutoHeight, VAlign = TextVAlign.Middle };
                var middleBox = TextBoxLayout.Bounds(middle);
                Assert.Equal(320, (middleBox.Top + middleBox.Bottom) / 2, 0.01);

                doc.Comments.Add(fit);
                doc.Comments.Add(low);
                doc.Comments.Add(middle);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var boxes = doc.Comments.Where(c => c.IsTextBox).ToList();
                Assert.Equal(3, boxes.Count);
                Assert.Contains(boxes, c => c.Sizing == TextSizing.AutoWidth && c.Text == "One line\nTwo" && TextBoxLayout.Lines(c).Count == 2);
                Assert.Contains(boxes, c => c is { Sizing: TextSizing.Fixed, VAlign: TextVAlign.Bottom } && Math.Abs(TextBoxLayout.Bounds(c).Height - 100) < 0.01);
                Assert.Contains(boxes, c => c is { Sizing: TextSizing.AutoHeight, VAlign: TextVAlign.Middle } && Math.Abs((TextBoxLayout.Bounds(c).Top + TextBoxLayout.Bounds(c).Bottom) / 2 - 320) < 0.01);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Width_and_height_are_each_their_own_and_a_line_of_the_files_text_can_be_aligned()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                // A line of the file's text aligned to its bottom: its words stay where they are.
                var line = Assert.Single(await doc.TextLinesAsync(0));
                var (x, baseline) = doc.OriginOf(line);
                doc.SetVAlign(line, TextVAlign.Bottom);
                Assert.Equal(TextVAlign.Bottom, doc.VAlignOf(line));
                Assert.Equal(x, doc.OriginOf(line).X, 0.05);
                Assert.Equal(baseline, doc.OriginOf(line).Baseline, 0.05);

                // The width fitting the words with a height of its own: one line, the words at the bottom.
                var added = doc.AddText(0, 72, 400, 40, "Fits its words", Plain, TextSizing.AutoWidth);
                var fit = doc.BoundsOf(added);
                doc.SetSizing(added, DocumentSession.SizingFor(fitWidth: true, fitHeight: false));
                doc.ResizeText(added, fit with { Bottom = fit.Top - 60 }, TextSizing.FixedHeight);
                doc.SetVAlign(added, TextVAlign.Bottom);
                Assert.Equal(TextSizing.FixedHeight, doc.SizingOf(added));
                Assert.Single(doc.LayOut(added));
                Assert.Equal(60, doc.BoundsOf(added).Height, 0.01);
                Assert.Equal(fit.Width, doc.BoundsOf(added).Width, 0.5);
                Assert.True(doc.OriginOf(added).Baseline < fit.Top - 40);

                // Fitting the height again leaves the width fitting the words.
                doc.SetSizing(added, DocumentSession.SizingFor(fitWidth: true, fitHeight: true));
                Assert.Equal(TextSizing.AutoWidth, doc.SizingOf(added));
                doc.SetSizing(added, TextSizing.FixedHeight);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = (await doc.PageItemsAsync(0)).OfType<AddedText>().ToList();
                Assert.Equal(2, items.Count);
                Assert.Contains(items, i => doc.SizingOf(i) == TextSizing.FixedHeight && doc.TextOf(i) == "Fits its words");
                Assert.Contains(items, i => doc.VAlignOf(i) == TextVAlign.Bottom && doc.TextOf(i) == "Please write clearly.");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Underlined_and_struck_words_are_written_with_their_lines_and_read_back_as_one_text()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 300, "Underlined and struck", Plain);
                doc.StyleRange(added, 0, 10, s => s with { Underline = true }, "Underline");
                doc.StyleRange(added, 15, 21, s => s with { Strike = true }, "Strikethrough");
                await doc.SaveAsync();
            }

            await using (var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path)))
            {
                var objects = await pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken);
                var group = objects.Text.First(r => r.Text.Contains("Underlined")).Group;
                Assert.NotNull(group);
                Assert.Equal(2, objects.Shapes.Count(s => s.Group == group));
                var under = objects.Shapes.Where(s => s.Group == group).MinBy(s => s.Bounds.Bottom)!;
                Assert.True(under.Bounds.Top < 500 - 12 * 0.75 + 0.1); // Below the first baseline.
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var items = await doc.PageItemsAsync(0);
                var added = Assert.Single(items.OfType<AddedText>());
                Assert.DoesNotContain(items, i => i is PageGraphic);
                var runs = doc.RunsOf(added);
                Assert.True(runs.First(r => r.Text.StartsWith("Underlined")).Style.Underline);
                Assert.True(runs.First(r => r.Text.Contains("struck")).Style.Strike);

                // Edited again, the old lines go with the old words.
                doc.StyleRange(added, 0, 21, s => s with { Underline = false, Strike = false }, "Plain");
                await doc.SaveAsync();
            }

            await using (var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path)))
            {
                var objects = await pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken);
                Assert.Empty(objects.Shapes);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Superscript_is_written_smaller_and_raised()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                var added = doc.AddText(0, 72, 500, 300, "E = mc2", Plain);
                doc.StyleRange(added, 6, 7, s => s with { Script = TextScript.Super }, "Superscript");
                var pieces = doc.PlacedPieces(added);
                Assert.Equal(TextScript.Super, pieces[^1].Style.Script);
                await doc.SaveAsync();
            }

            await using var pdfium = await PdfiumDocument.OpenAsync(File.ReadAllBytes(path));
            var runs = (await pdfium.ReadPageObjectsAsync(0, TestContext.Current.CancellationToken)).Text.Where(r => r.Group != null).ToList();
            var body = runs.Single(r => r.Text.Contains("mc"));
            var raised = runs.Single(r => r.Text == "2");
            Assert.Equal(12 * 0.65, raised.Size, 0.1);
            Assert.Equal(body.Y + 12 * 0.35, raised.Y, 0.1);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
