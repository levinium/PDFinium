using System.Text;
using PDFinium.Core;
using PDFinium.Core.Document;

namespace PDFinium.Tests;

/// <summary>The document's title, author, subject and keywords, and its attached files.</summary>
public class DocumentInfoTests
{
    private const string Xmp = "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
        + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" pdfaid:part=\"2\">"
        + "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Old Title</rdf:li></rdf:Alt></dc:title></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";

    private static string Pdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-info-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            catalogExtra: "/Metadata 6 0 R",
            extraObjects: [$"<< /Type /Metadata /Subtype /XML /Length {Encoding.UTF8.GetByteCount(Xmp)} >>\nstream\n{Xmp}\nendstream"]));
        return path;
    }

    [Fact]
    public async Task Properties_and_attachments_are_saved_and_read_back()
    {
        var path = Pdf();
        var data = Encoding.UTF8.GetBytes("name,amount\nA,1\n");
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal("Old Title", doc.Info.Title); // From the XMP, the file having no /Info.
                doc.SetInfo(doc.Info with { Title = "Budget Ünïcode", Author = "Finance", Keywords = "budget, 2027" });
                doc.Attach("totals.csv", data);
                doc.Attach("totals.csv", [1, 2, 3]);
                Assert.Equal(["totals.csv", "totals (2).csv"], doc.Attachments.Select(a => a.Name));
                doc.Undo.Undo();
                Assert.Single(doc.Attachments);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal("Budget Ünïcode", doc.Info.Title);
                Assert.Equal("Finance", doc.Info.Author);
                Assert.Equal("budget, 2027", doc.Info.Keywords);
                Assert.NotNull(doc.Info.Modified);
                var file = Assert.Single(doc.Attachments);
                Assert.Equal("totals.csv", file.Name);
                Assert.Equal(data.Length, file.Size);
                Assert.Equal(data, doc.AttachmentBytes(file));

                // The XMP says the same, and keeps what PDFinium doesn't change.
                var all = Encoding.UTF8.GetString(File.ReadAllBytes(path));
                Assert.Contains("Budget Ünïcode</rdf:li>", all);
                Assert.Contains("pdfaid", all);

                doc.Detach(file);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Empty(doc.Attachments);
                Assert.Equal("Budget Ünïcode", doc.Info.Title);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("D:20261209143005-05'00'", 2026, 12, 9, 14, -5)]
    [InlineData("D:2026", 2026, 1, 1, 0, 0)]
    [InlineData("D:20260231", 2026, 2, 28, 0, 0)]
    public void Pdf_dates_are_read(string text, int year, int month, int day, int hour, int offset)
    {
        var date = DocumentInfoIO.ParseDate(text)!.Value;
        Assert.Equal((year, month, day, hour, offset), (date.Year, date.Month, date.Day, date.Hour, date.Offset.Hours));
    }
}
