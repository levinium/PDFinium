using PDFinium.Core;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Push buttons, which PDFinium keeps as the file has them: on paper only when set to print, as Acrobat and Chrome print.</summary>
public class PushButtonTests
{
    private const string Look = "1 0 0 rg 0 0 100 30 re f";

    /// <summary>A red button at (300,100), set to print or not; a second, set to show only on paper, at (300,300).</summary>
    private static string Pdf(int flags)
    {
        string Button(int number, string name, int y, int f) =>
            $"<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T ({name}) /Rect [300 {y} 400 {y + 30}] /P 4 0 R /F {f} /AP << /N {number} 0 R >> >>";
        string Stream() => $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 30] /Length {Look.Length} >>\nstream\n{Look}\nendstream";
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-button-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], catalogExtra: "/AcroForm << /Fields [6 0 R 8 0 R] >>", pageExtra: _ => "/Annots [6 0 R 8 0 R]",
            extraObjects: [Button(7, "Print", 100, flags), Stream(), Button(9, "PaperOnly", 300, 4 | 32), Stream()]));
        return path;
    }

    private static async Task<(bool Button, bool PaperOnly)> Drawn(DocumentSession doc, bool printing)
    {
        await using var output = await doc.OpenForOutputAsync(printing);
        var pixels = new byte[612 * 792 * 4];
        await output.RenderOutputAsync(0, 612, 792, pixels, 612 * 4, printing, TestContext.Current.CancellationToken);
        bool Red(int y) => pixels[((792 - y) * 612 + 350) * 4 + 2] > 200 && pixels[((792 - y) * 612 + 350) * 4] < 60;
        return (Red(115), Red(315));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(0, false)]
    public async Task A_button_prints_only_when_set_to_print_and_always_shows_in_pictures(int flags, bool printed)
    {
        var path = Pdf(flags);
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            Assert.Equal((printed, true), await Drawn(doc, printing: true));
            Assert.Equal((true, false), await Drawn(doc, printing: false));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
