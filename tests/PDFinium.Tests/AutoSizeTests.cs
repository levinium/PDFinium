using PDFinium.Core.Forms;

namespace PDFinium.Tests;

/// <summary>A text field's Auto size, as Acrobat and Chrome pick it.</summary>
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
