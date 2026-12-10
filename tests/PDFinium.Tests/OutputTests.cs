using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using SkiaSharp;

namespace PDFinium.Tests;

/// <summary>Flattening, pictures of pages, and printing.</summary>
public class OutputTests
{
    private static async Task<(string Path, DocumentSession Doc)> FilledAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-out-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        var doc = await DocumentSession.OpenAsync(path);
        doc.Fields.Add(new FormField { Name = "name", Kind = FieldKind.Text, Rect = new PdfRect(72, 600, 300, 624), Value = "Ada Lovelace" });
        doc.Comments.Add(new Comment { Kind = CommentKind.TextBox, Rect = new PdfRect(72, 400, 300, 440), Text = "Boxed words", Color = 0x000000 });
        await doc.SaveAsync();
        return (path, doc);
    }

    private static async Task<string> Words(DocumentSession doc) =>
        string.Join(" | ", (await doc.TextLinesAsync(0)).Select(l => l.Text.Trim()));

    [Fact]
    public async Task Flattening_draws_fields_and_comments_into_the_page()
    {
        var (path, doc) = await FilledAsync();
        try
        {
            Assert.DoesNotContain("Ada Lovelace", await Words(doc)); // A field's value isn't page text yet.
            var result = await doc.FlattenAsync(forms: true, comments: true);
            Assert.Equal((1, 1, 0), (result.Fields, result.Comments, result.Kept));
            Assert.Empty(doc.Fields);
            Assert.Empty(doc.Comments);
            var words = await Words(doc);
            Assert.Contains("Ada Lovelace", words);
            Assert.Contains("Boxed words", words);

            doc.Undo.Undo();
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Single(doc.Fields);
            doc.Undo.Redo();
            await Task.Delay(300, TestContext.Current.CancellationToken);
            await doc.SaveAsync();
            await doc.DisposeAsync();

            await using var again = await DocumentSession.OpenAsync(path);
            Assert.Empty(again.Fields);
            Assert.Contains("Ada Lovelace", await Words(again));
            using var source = PdfSource.Open(File.ReadAllBytes(path));
            Assert.False(source.Catalog.Data.ContainsKey("AcroForm"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Flattening_only_comments_keeps_the_form()
    {
        var (path, doc) = await FilledAsync();
        try
        {
            var result = await doc.FlattenAsync(forms: false, comments: true);
            Assert.Equal((0, 1), (result.Fields, result.Comments));
            Assert.Single(doc.Fields);
            Assert.Empty(doc.Comments);
        }
        finally
        {
            await doc.DisposeAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pages_are_saved_as_pictures_with_their_fields()
    {
        var (path, doc) = await FilledAsync();
        var folder = Directory.CreateTempSubdirectory("pdfinium-export").FullName;
        try
        {
            var files = await doc.ExportPagesAsync(folder, [0], new ExportOptions(ImageFormat.Png, 144), cancel: TestContext.Current.CancellationToken);
            var file = Assert.Single(files);
            Assert.EndsWith(" - page 1.png", file);
            using var bitmap = SKBitmap.Decode(file);
            Assert.Equal((1224, 1584), (bitmap.Width, bitmap.Height));

            // The field's words are drawn: dark pixels where its value sits (x 76-200, y 600-624 up from the bottom).
            var dark = 0;
            for (var y = (792 - 624) * 2; y < (792 - 600) * 2; y++)
            {
                for (var x = 76 * 2; x < 200 * 2; x++)
                {
                    dark += bitmap.GetPixel(x, y).Red < 100 ? 1 : 0;
                }
            }

            Assert.True(dark > 50, $"{dark} dark pixels");
        }
        finally
        {
            await doc.DisposeAsync();
            File.Delete(path);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Printing_to_the_pdf_printer_makes_the_pages()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("CI") == null, "Prints through Windows' own PDF printer, on a desktop only.");
        var hdc = WindowsPrinting.PrinterDc("Microsoft Print to PDF");
        Assert.SkipWhen(hdc == 0, "Microsoft Print to PDF isn't installed.");
        var (path, doc) = await FilledAsync();
        var printed = Path.Combine(Path.GetTempPath(), "pdfinium-printed-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await using (var output = await doc.OpenForOutputAsync())
            {
                await output.PrintAsync(hdc, [0], "PDFinium test", printed);
            }

            // The spooler writes the file after the job ends.
            for (var i = 0; i < 100 && !(File.Exists(printed) && new FileInfo(printed).Length > 0); i++)
            {
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(1, await PdfiumDocument.CountPagesAsync(File.ReadAllBytes(printed)));
        }
        finally
        {
            await doc.DisposeAsync();
            File.Delete(path);
            File.Delete(printed);
        }
    }
}
