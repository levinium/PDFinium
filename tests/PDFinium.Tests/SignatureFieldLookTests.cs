using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>An unsigned signature field's own look, which Acrobat, Chrome and Firefox show as the file draws it.</summary>
public class SignatureFieldLookTests
{
    private const string Look = "0 0 1 rg 0 0 200 60 re f";

    private static byte[] Pdf() => SamplePdf.Create([0], catalogExtra: "/AcroForm << /Fields [6 0 R] >>", pageExtra: _ => "/Annots [6 0 R]",
        extraObjects:
        [
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (Approval) /Rect [300 100 500 160] /P 4 0 R /AP << /N 7 0 R >> >>",
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 200 60] /Length {Look.Length} >>\nstream\n{Look}\nendstream",
        ]);

    [Fact]
    public async Task Saving_keeps_an_unsigned_signature_fields_own_look()
    {
        var pdf = Pdf();
        using var source = PdfSource.Open(pdf);
        var read = FormReader.Read(source);
        var bytes = FormWriter.Save(source, read, read.Fields);
        var update = Encoding.Latin1.GetString(bytes)[pdf.Length..];
        Assert.Contains("/N 7 0 R", update);

        // Drawn by PDFium's form layer, as Chrome draws it: still the file's blue box.
        await using (var pdfium = await PdfiumDocument.OpenAsync(bytes))
        {
            pdfium.KeptWidgets = [(0, new PdfRect(300, 100, 500, 160))];
            var pixels = new byte[612 * 792 * 4];
            await pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
            var at = ((792 - 130) * 612 + 400) * 4;
            Assert.True(pixels[at] > 200 && pixels[at + 1] < 60 && pixels[at + 2] < 60, $"{pixels[at]} {pixels[at + 1]} {pixels[at + 2]}");
        }

        // Moved, it keeps its look; saved again on top, still the same.
        read.Fields[0].Rect = new(320, 90, 520, 150);
        Assert.True(read.Fields[0].KeepsFileLook);
    }

    [Fact]
    public void A_resized_signed_or_reframed_field_is_drawn_again()
    {
        var pdf = Pdf();
        using var source = PdfSource.Open(pdf);
        var read = FormReader.Read(source);
        var field = read.Fields.Single();
        Assert.True(field.KeepsFileLook);

        field.Rect = new(300, 100, 520, 160);
        Assert.False(field.KeepsFileLook);
        var update = Encoding.Latin1.GetString(FormWriter.Save(source, read, read.Fields))[pdf.Length..];
        Assert.DoesNotContain("/N 7 0 R", update);

        field.Rect = new(300, 100, 500, 160);
        field.ShowBorder = !field.ShowBorder;
        Assert.False(field.KeepsFileLook);

        field.ShowBorder = !field.ShowBorder;
        field.SignatureImage = new PDFinium.Core.Annotations.ImageData(1, 1, [0, 0, 0, 255], null);
        Assert.False(field.KeepsFileLook);

        // A copy, which may go to another file, is drawn afresh.
        Assert.Null(field.Clone().FileLook);
    }
}
