using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;

namespace PDFinium.Tests;

/// <summary>Auto sizes of text, dropdown and list box fields, and a list box's scroll, as Acrobat and Chrome draw them.</summary>
public class AutoSizeTests
{
    private static FormField Field(bool multiline) => new() { Kind = FieldKind.Text, Font = FieldFont.Helvetica, Multiline = multiline };

    [Fact]
    public void A_single_line_is_as_large_as_the_field_is_tall_and_smaller_only_when_the_words_are_wider()
    {
        var field = Field(multiline: false);

        // A tall field gets large words: no 12 point ceiling.
        Assert.Equal(28 / 1.35, AppearanceBuilder.TextSize(field, "Hi", 300, 30), 0.01);
        Assert.Equal(18 / 1.35, AppearanceBuilder.TextSize(field, "Hi", 300, 20), 0.01);

        // Long words shrink to the field's width, but never below 4 points.
        var longWords = "A long answer that is wider than the field";
        var shrunk = AppearanceBuilder.TextSize(field, longWords, 120, 20);
        Assert.True(shrunk < 18 / 1.35);
        Assert.Equal(116, FontMetrics.Measure(FieldFont.Helvetica, longWords, shrunk), 0.01);
        Assert.Equal(4, AppearanceBuilder.TextSize(field, string.Concat(Enumerable.Repeat(longWords, 10)), 120, 20));
    }

    [Fact]
    public void A_dropdowns_words_fit_beside_its_arrow()
    {
        var field = new FormField { Kind = FieldKind.Dropdown, Font = FieldFont.Helvetica, Options = ["A long choice that needs to shrink"] };
        var words = "A long choice that needs to shrink";
        var size = AppearanceBuilder.DropdownTextSize(field, words, 120, 20);
        Assert.Equal(120 - AppearanceBuilder.ArrowRoom - 2 * AppearanceBuilder.Padding, FontMetrics.Measure(FieldFont.Helvetica, words, size), 0.01);
        Assert.Equal(18 / 1.35, AppearanceBuilder.DropdownTextSize(field, "S", 120, 20), 0.01);
    }

    [Fact]
    public void A_list_box_is_12_points_and_scrolls_to_show_its_choice_and_saves_where_it_starts()
    {
        var options = Enumerable.Range(1, 10).Select(i => $"Option {i}").ToList();
        var field = new FormField { Name = "pick", Kind = FieldKind.ListBox, PageIndex = 0, Rect = new(72, 200, 200, 240), Options = [.. options], Value = "Option 8" };
        Assert.Equal(12, AppearanceBuilder.ListSize(field));

        // Two rows fit in 40 points: the eighth option is the second row, the list starting at the seventh.
        Assert.Equal(6, AppearanceBuilder.ListTop(field, "Option 8", 40));
        Assert.Equal(0, AppearanceBuilder.ListTop(field, "Option 2", 40));
        var drawn = Encoding.Latin1.GetString(AppearanceBuilder.ListBox(field, "Option 8", 128, 40).Content);
        Assert.Contains("(Option 8)", drawn);
        Assert.DoesNotContain("(Option 1)", drawn);

        // Saved as /TI, so Acrobat and Chrome start the list there too.
        var pdf = SamplePdf.Create();
        using var source = PdfSource.Open(pdf);
        var saved = Encoding.Latin1.GetString(FormWriter.Save(source, FormReader.Read(source), [field]));
        Assert.Contains("/TI 6", saved);
    }

    [Fact]
    public void Several_lines_start_at_12_points_and_shrink_until_the_wrapped_lines_fit()
    {
        var field = Field(multiline: true);
        Assert.Equal(12, AppearanceBuilder.TextSize(field, "", 200, 300));
        Assert.Equal(12, AppearanceBuilder.TextSize(field, "Short", 200, 300));

        // More words than 12 points can hold: the size drops until every wrapped line fits, across and down.
        var text = string.Join(" ", Enumerable.Repeat("Several words that need to wrap.", 12));
        var size = AppearanceBuilder.TextSize(field, text, 200, 60);
        Assert.InRange(size, 4, 11.9);
        var lines = AppearanceBuilder.Wrap(FieldFont.Helvetica, text, size, 200 - 2 * AppearanceBuilder.Padding);
        Assert.True(2 * AppearanceBuilder.Padding + lines.Count * size * 1.15 <= 60);

        // A tenth of a point larger would not fit.
        var larger = AppearanceBuilder.Wrap(FieldFont.Helvetica, text, size + 0.1, 200 - 2 * AppearanceBuilder.Padding);
        Assert.True(2 * AppearanceBuilder.Padding + larger.Count * (size + 0.1) * 1.15 > 60
            || larger.Any(l => FontMetrics.Measure(FieldFont.Helvetica, l, size + 0.1) > 200 - 2 * AppearanceBuilder.Padding));
    }
}
