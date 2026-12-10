using System.IO.Compression;
using System.Xml.Linq;
using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>PDF to Word: text in reading order with its style, pictures, and page breaks.</summary>
public class WordTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [Fact]
    public async Task A_pdf_becomes_an_editable_word_document()
    {
        // Page 1: a centred bold title, a paragraph, and two pieces side by side; page 2: one line.
        var pdf = SamplePdf.Create([0, 0], content: i => i == 0
            ? "BT /F2 20 Tf 236 720 Td (Annual Report) Tj ET " +
              "BT /F1 12 Tf 72 680 Td (The first line of a paragraph that runs) Tj 0 -14 Td (on to a second line here.) Tj ET " +
              "BT /F1 12 Tf 72 600 Td (Name) Tj ET BT /F1 12 Tf 300 600 Td (Amount) Tj ET " +
              "BT /F1 12 Tf 72 500 Td (This has a ) Tj ET BT /F2 12 Tf 130.7 500 Td (bold) Tj ET BT /F1 12 Tf 156 500 Td ( word in it, and) Tj ET " +
              "BT /F1 12 Tf 72 486 Td (the sentence goes on for longer.) Tj ET"
            : "BT /F1 24 Tf 72 700 Td (Second page) Tj ET",
            fontsExtra: "/F2 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>");
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-word-" + Guid.NewGuid().ToString("N") + ".pdf");
        var docx = Path.ChangeExtension(path, ".docx");
        File.WriteAllBytes(path, pdf);
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Fields.Add(new FormField { Name = "who", Kind = FieldKind.Text, PageIndex = 1, Rect = new PdfRect(72, 500, 300, 524), Value = "Filled value" });
                var rgba = Enumerable.Repeat((byte)200, 40 * 20 * 4).ToArray();
                doc.AddPicture(1, new ImageData(40, 20, rgba, null), new PdfRect(72, 300, 272, 400));
                var result = await doc.SaveAsWordAsync(docx, cancel: TestContext.Current.CancellationToken);
                Assert.Equal((2, 1), (result.Pages, result.Pictures));
            }

            using var zip = ZipFile.OpenRead(docx);
            Assert.NotNull(zip.GetEntry("word/media/image1.png"));
            var xml = XDocument.Load(zip.GetEntry("word/document.xml")!.Open());
            var paragraphs = xml.Descendants(W + "p").ToList();
            string TextOf(XElement p) => string.Concat(p.Descendants().Select(e => e.Name == W + "t" ? e.Value : e.Name == W + "tab" && e.Parent?.Name == W + "r" ? "\t" : e.Name == W + "br" && e.Attribute(W + "type") == null ? "\n" : ""));
            var texts = paragraphs.Select(TextOf).Where(t => t.Length > 0).ToList();
            Assert.Equal(["Annual Report", "The first line of a paragraph that runs on to a second line here.", "Name\tAmount", "This has a bold word in it, and the sentence goes on for longer.", "Second page", "Filled value"], texts);

            // The bold word keeps its weight inside the sentence.
            var mixed = paragraphs.First(p => TextOf(p).StartsWith("This has"));
            var boldRuns = mixed.Descendants(W + "r").Where(r => r.Descendants(W + "b").Any()).Select(r => string.Concat(r.Descendants(W + "t").Select(t => t.Value))).ToList();
            Assert.Equal(["bold"], boldRuns);

            var title = paragraphs.First(p => TextOf(p) == "Annual Report");
            Assert.Equal("center", title.Descendants(W + "jc").Single().Attribute(W + "val")!.Value);
            Assert.NotEmpty(title.Descendants(W + "b"));
            Assert.Equal("40", title.Descendants(W + "sz").First().Attribute(W + "val")!.Value);
            Assert.Single(xml.Descendants(W + "br"), b => b.Attribute(W + "type")?.Value == "page");
            Assert.Single(xml.Descendants(XName.Get("inline", "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing")));
        }
        finally
        {
            File.Delete(path);
            File.Delete(docx);
        }
    }
}
