using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using Xunit;

namespace PDFinium.Tests;

public class BlankPdfTests
{
    [Fact]
    public async Task Blank_pages_open_and_take_a_form()
    {
        var bytes = BlankPdf.Create(BlankPdf.A4.Width, BlankPdf.A4.Height, pages: 3);
        await using var doc = await DocumentSession.OpenAsync(bytes, path: null);
        Assert.Equal(3, doc.Pages.Count);
        Assert.Equal("Untitled.pdf", doc.DisplayName);
        var (width, height) = (await doc.Pdfium.GetPageSizesAsync())[2];
        Assert.Equal(BlankPdf.A4.Width, width, 1);
        Assert.Equal(BlankPdf.A4.Height, height, 1);

        doc.Fields.Add(new FormField { Name = "name", Kind = FieldKind.Text, PageIndex = 2, Rect = new PdfRect(72, 700, 300, 722), Value = "Ada" });
        using var saved = PdfSource.Open(doc.Build());
        var field = Assert.Single(FormReader.Read(saved).Fields);
        Assert.Equal(("name", 2, "Ada"), (field.Name, field.PageIndex, field.Value));
    }
}
