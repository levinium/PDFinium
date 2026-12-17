using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;

namespace PDFinium.Tests;

/// <summary>A check box's or radio button's style (/MK /CA): read, drawn and kept as Acrobat and Chrome do.</summary>
public class ButtonStyleTests
{
    [Fact]
    public void A_cross_check_box_and_a_star_radio_button_keep_their_style_when_saved()
    {
        List<FormField> fields =
        [
            new() { Name = "agree", Kind = FieldKind.CheckBox, PageIndex = 0, Rect = new(72, 400, 86, 414), Mark = '8', Value = "Yes" },
            new() { Name = "plain", Kind = FieldKind.CheckBox, PageIndex = 0, Rect = new(100, 400, 114, 414), Value = "Yes" },
            new() { Name = "pick", Kind = FieldKind.Radio, PageIndex = 0, Rect = new(72, 360, 86, 374), ExportValue = "A", Mark = 'H', Value = "A" },
            new() { Name = "pick", Kind = FieldKind.Radio, PageIndex = 0, Rect = new(100, 360, 114, 374), ExportValue = "B", Mark = 'H' },
        ];

        var pdf = SamplePdf.Create();
        byte[] saved;
        using (var source = PdfSource.Open(pdf))
        {
            saved = FormWriter.Save(source, FormReader.Read(source), fields);
        }

        var text = Encoding.Latin1.GetString(saved);
        Assert.Contains("/CA (8)", text);
        Assert.Contains("/CA (H)", text);
        Assert.Contains("/CA (4)", text);

        using var reopened = PdfSource.Open(saved);
        var read = FormReader.Read(reopened).Fields;
        Assert.Equal('8', read.Single(f => f.Name == "agree").OnMark);
        Assert.Equal('4', read.Single(f => f.Name == "plain").OnMark);
        Assert.All(read.Where(f => f.Name == "pick"), f => Assert.Equal('H', f.OnMark));
    }

    [Fact]
    public void Each_style_draws_its_own_mark_and_off_draws_none()
    {
        string Drawn(FieldKind kind, char mark, bool on)
        {
            var field = new FormField { Kind = kind, Mark = mark };
            var appearance = kind == FieldKind.Radio ? AppearanceBuilder.Radio(field, on, 14, 14) : AppearanceBuilder.CheckBox(field, on, 14, 14);
            return Encoding.Latin1.GetString(appearance.Content);
        }

        Assert.Contains("(4) Tj", Drawn(FieldKind.CheckBox, '\0', true));
        Assert.Contains(" l S", Drawn(FieldKind.CheckBox, '8', true));
        Assert.Contains("h f", Drawn(FieldKind.CheckBox, 'n', true));
        Assert.Contains("h f", Drawn(FieldKind.Radio, 'u', true));
        Assert.Contains("(4) Tj", Drawn(FieldKind.Radio, '4', true));
        Assert.DoesNotContain("Tj", Drawn(FieldKind.CheckBox, '\0', false));
        Assert.DoesNotContain("h f", Drawn(FieldKind.CheckBox, 'H', false));

        // A star has five points and five inner corners.
        Assert.Equal(10, AppearanceBuilder.MarkPoints('H', 7, 7, 8).Length);
    }
}
