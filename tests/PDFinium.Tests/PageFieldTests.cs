using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Fields on copied and inserted pages become fields of the form, filled in apart from the originals.</summary>
public class PageFieldTests
{
    private static async Task<byte[]> FormPdf(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-pagefields-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 0]));
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            doc.Fields.Add(new FormField { Name = name, Kind = FieldKind.Text, PageIndex = 0, Rect = new PdfRect(100, 600, 300, 620), Value = "Ana" });
            doc.Fields.Add(new FormField { Name = "plan", Kind = FieldKind.Radio, PageIndex = 0, Rect = new PdfRect(100, 500, 112, 512), ExportValue = "Basic", Value = "Basic" });
            doc.Fields.Add(new FormField { Name = "plan", Kind = FieldKind.Radio, PageIndex = 0, Rect = new PdfRect(150, 500, 162, 512), ExportValue = "Plus" });
            await doc.SaveAsync();
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        File.Delete(path);
        return bytes;
    }

    [Fact]
    public async Task A_copied_page_brings_its_fields_under_new_names()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-pagefields-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, await FormPdf("name"));
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                await doc.ChangePagesAsync("Duplicate page", [new PageStep.Copy([0], 1)]);
                var copies = doc.Fields.Where(f => f.PageIndex == 1).ToList();
                Assert.Equal(["name2", "plan2", "plan2"], copies.Select(f => f.Name).Order());
                Assert.Equal(["name", "plan", "plan"], doc.Fields.Where(f => f.PageIndex == 0).Select(f => f.Name).Order());

                // The copy keeps what was filled in, and changes apart from the original.
                var name2 = copies.Single(f => f.Name == "name2");
                Assert.Equal("Ana", name2.Value);
                name2.Value = "Ben";
                Assert.Equal("Basic", copies.First(f => f.Kind == FieldKind.Radio && f.ExportValue == "Basic").Value);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(6, doc.Fields.Count);
                Assert.Equal("Ana", doc.Fields.Single(f => f.Name == "name").Value);
                Assert.Equal("Ben", doc.Fields.Single(f => f.Name == "name2").Value);
                Assert.Equal(2, doc.Fields.Count(f => f.Name == "plan2"));
            }

            // PDFium's own form engine sees them as fields too.
            await using var pdfium = await PdfiumDocument.OpenAsync(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
            var engine = await pdfium.ReadFormFieldsAsync();
            Assert.Contains(engine, f => f.Name == "name2" && f.Page == 1 && f.Value == "Ben");
            Assert.Equal(2, engine.Count(f => f.Name == "plan2" && f.Page == 1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pages_from_another_form_bring_their_fields_and_undo_takes_them_away()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-pagefields-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            doc.Fields.Add(new FormField { Name = "email", Kind = FieldKind.Text, PageIndex = 0, Rect = new PdfRect(100, 600, 300, 620) });
            await doc.ChangePagesAsync("Insert pages", [new PageStep.Insert(1, await FormPdf("email"), [0])]);
            Assert.Equal(["email2@1", "email@0", "plan@1", "plan@1"], doc.Fields.Select(f => f.Name + "@" + f.PageIndex).Order(StringComparer.Ordinal));
            Assert.All(doc.Fields.Where(f => f.Name != "email"), f => Assert.Equal(1, f.PageIndex));

            doc.Undo.Undo();
            Assert.Equal("email", Assert.Single(doc.Fields).Name);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
