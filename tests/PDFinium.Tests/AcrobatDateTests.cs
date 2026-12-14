using PDFinium.Core.Forms;
using Xunit;

namespace PDFinium.Tests;

public class AcrobatDateTests
{
    [Theory]
    [InlineData("mm/dd/yyyy", "03/05/2026")]
    [InlineData("m/d/yyyy", "3/5/2026")]
    [InlineData("dd/mm/yyyy", "05/03/2026")]
    [InlineData("yyyy-mm-dd", "2026-03-05")]
    [InlineData("mmm d, yyyy", "Mar 5, 2026")]
    [InlineData("d mmm yyyy", "5 Mar 2026")]
    [InlineData("mmmm d, yyyy", "March 5, 2026")]
    [InlineData("mm/yy", "03/26")]
    public void Dates_are_written_in_the_fields_format_and_read_back(string format, string text)
    {
        var day = new DateTime(2026, 3, 5);
        Assert.Equal(text, AcrobatDate.Format(day, format));
        var back = AcrobatDate.Parse(text, format);
        Assert.NotNull(back);
        Assert.Equal(format == "mm/yy" ? new DateTime(2026, 3, 1) : day, back.Value);
    }

    [Fact]
    public void Nothing_typed_or_not_a_date_is_no_date()
    {
        Assert.Null(AcrobatDate.Parse("", "mm/dd/yyyy"));
        Assert.Null(AcrobatDate.Parse("soon", "mm/dd/yyyy"));
    }
}
