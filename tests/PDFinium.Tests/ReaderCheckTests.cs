using System.Diagnostics;
using System.Text.Json;
using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Navigation;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>
/// Files saved by PDFinium, read back by other tools: pdf.js (Firefox's PDF engine) and
/// qpdf --check. Runs where both are present (CI installs them on Linux; locally, run
/// npm install in tools/readcheck and install qpdf); skipped elsewhere.
/// </summary>
public class ReaderCheckTests
{
    private static readonly string Root = FindRoot();
    private static readonly string Script = Path.Combine(Root, "tools", "readcheck", "readback.mjs");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PDFinium.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? "";
    }

    private static bool HasPdfJs => File.Exists(Script) && Directory.Exists(Path.Combine(Root, "tools", "readcheck", "node_modules", "pdfjs-dist"));

    private static string? Qpdf()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "qpdf.exe" } : ["qpdf"];
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).ToList();
        if (OperatingSystem.IsWindows())
        {
            dirs.AddRange(Directory.Exists(@"C:\Program Files") ? Directory.GetDirectories(@"C:\Program Files", "qpdf*").Select(d => Path.Combine(d, "bin")) : []);
        }

        return dirs.SelectMany(d => names.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists);
    }

    private static (int Code, string Output) Run(string program, params string[] args)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            throw new TimeoutException($"{program} took over a minute");
        }

        return (process.ExitCode, output.Result + error.Result);
    }

    private sealed record Annot(string Subtype, string? Field, JsonElement Value, string Contents, bool Appearance);

    private sealed record ReadBack(int Pages, List<string> Text, List<List<Annot>> Annotations, Dictionary<string, List<JsonElement>> Fields,
        Dictionary<string, JsonElement> Info, List<string> Attachments, string? Error);

    private static ReadBack PdfJs(string file, string? password = null)
    {
        var (code, output) = password == null ? Run("node", Script, file) : Run("node", Script, file, password);
        Assert.True(code == 0, output);
        return JsonSerializer.Deserialize<ReadBack>(output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private static void QpdfCheck(string qpdf, string file, string? password = null)
    {
        var (code, output) = password == null ? Run(qpdf, "--check", file) : Run(qpdf, "--password=" + password, "--check", file);
        Assert.True(code == 0, $"qpdf --check {Path.GetFileName(file)} exited {code}:\n{output}");
    }

    private static List<FormField> AllKinds() =>
    [
        new() { Name = "name", Kind = FieldKind.Text, Rect = new(72, 600, 300, 620), Value = "Ada Lovelace" },
        new() { Name = "notes", Kind = FieldKind.Text, Rect = new(72, 400, 300, 540), Multiline = true, Value = "Line one\nLine two" },
        new() { Name = "agree", Kind = FieldKind.CheckBox, Rect = new(72, 360, 86, 374), Value = "Yes" },
        new() { Name = "color", Kind = FieldKind.Radio, Rect = new(72, 320, 86, 334), ExportValue = "Red" },
        new() { Name = "color", Kind = FieldKind.Radio, Rect = new(100, 320, 114, 334), ExportValue = "Blue", Value = "Blue" },
        new() { Name = "size", Kind = FieldKind.Dropdown, Rect = new(72, 280, 200, 300), Options = ["Small", "Medium", "Large"], Value = "Medium" },
        new() { Name = "pick", Kind = FieldKind.ListBox, Rect = new(72, 200, 200, 270), Options = ["One", "Two"], Value = "Two" },
        new() { Name = "when", Kind = FieldKind.Date, Rect = new(72, 160, 200, 180), DateFormat = "dd/mm/yyyy", Value = "08/12/2026" },
        new() { Name = "sign", Kind = FieldKind.Signature, Rect = new(72, 100, 300, 140) },
    ];

    private static void AddComments(DocumentSession doc)
    {
        doc.Comments.Add(new Comment { PageIndex = 0, Rect = new PdfRect(400, 700, 420, 720), Author = "Ana", Text = "Check the total" });
        doc.Comments.Add(new Comment { Kind = CommentKind.Highlight, Quads = [new(72, 696, 200, 714)], Rect = new PdfRect(72, 696, 200, 714), Color = 0xFFE14D, Text = "Key point" });
        doc.Comments.Add(new Comment { Kind = CommentKind.TextBox, Rect = new PdfRect(320, 600, 540, 624), Text = "Approved by the board", FontSize = 12, Color = 0x1565C0 });
        doc.Comments.Add(new Comment { Kind = CommentKind.Rectangle, Rect = new PdfRect(320, 500, 420, 560), Color = 0xC62828 });
        var ink = Enumerable.Range(0, 60 * 20).SelectMany(i => new byte[] { 20, 30, 140, (byte)(i % 60 > 10 && i % 60 < 50 ? 255 : 0) }).ToArray();
        doc.Comments.Add(new Comment { Kind = CommentKind.Image, Image = new ImageData(60, 20, ink, null), Rect = new PdfRect(320, 420, 500, 480), Color = 0 });
    }

    [Fact]
    public async Task Saved_files_read_back_in_pdf_js_and_pass_qpdf()
    {
        Assert.SkipUnless(HasPdfJs, "pdf.js isn't installed (npm install in tools/readcheck).");
        var qpdf = Qpdf();
        Assert.SkipWhen(qpdf == null && Environment.GetEnvironmentVariable("CI") != null, "qpdf isn't installed.");
        var folder = Directory.CreateTempSubdirectory("pdfinium-readcheck").FullName;
        try
        {
            string Fresh(string name, Func<int, string>? content = null, int pages = 1)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllBytes(path, SamplePdf.Create([.. Enumerable.Repeat(0, pages)], content: content ?? (i => $"BT /F1 24 Tf 72 700 Td (Page {i + 1} Secret 12345 Public) Tj ET")));
                return path;
            }

            // 1. Every field type, filled.
            var form = Fresh("form.pdf");
            await using (var doc = await DocumentSession.OpenAsync(form))
            {
                AllKinds().ForEach(doc.Fields.Add);
                await doc.SaveAsync();
            }

            // 2. Comments of each kind, saved over the form (a second incremental save).
            var commented = Path.Combine(folder, "commented.pdf");
            File.Copy(form, commented);
            await using (var doc = await DocumentSession.OpenAsync(commented))
            {
                AddComments(doc);
                doc.Fields.First(f => f.Name == "name").Value = "Grace Hopper";
                await doc.SaveAsync();
            }

            // 3. Protected: an open password and limits, with a filled field.
            var locked = Path.Combine(folder, "protected.pdf");
            File.Copy(commented, locked);
            await using (var doc = await DocumentSession.OpenAsync(locked))
            {
                doc.SetProtection(new Protection("open me", "owner pass", PdfPermissions.Print | PdfPermissions.FillForms));
                await doc.SaveAsync();
            }

            // 4. Flattened: fields and comments drawn into the page.
            var flat = Path.Combine(folder, "flattened.pdf");
            File.Copy(commented, flat);
            await using (var doc = await DocumentSession.OpenAsync(flat))
            {
                await doc.FlattenAsync(forms: true, comments: true);
                await doc.SaveAsync();
            }

            // 5. Redacted, watermarked, numbered, edited, bookmarked, with info and an attachment, pages changed.
            var worked = Fresh("worked.pdf", pages: 3);
            await using (var doc = await DocumentSession.OpenAsync(worked))
            {
                doc.SetRedactionMarks([new RedactionMark(0, new PdfRect(225, 690, 300, 725))], "Mark");
                await doc.ApplyRedactionsAsync();
                doc.AddWatermark(new Watermark { Text = "DRAFT", Opacity = 0.25, Behind = true }, [0, 1, 2]);
                doc.AddHeaderFooter(new HeaderFooter { BottomCenter = "Page {page} of {pages}" }, [0, 1, 2], new DateTime(2026, 12, 10));
                doc.AddText(1, 72, 600, 300, "Added words on page two", new TextStyle(FieldFont.Times, 14, true, false, 0x1565C0));
                doc.SetOutline([new Bookmark("Start", 0, null, []), new Bookmark("End", 2, null, [])], "Bookmarks");
                doc.SetInfo(doc.Info with { Title = "Reader check", Author = "PDFinium tests" });
                doc.Attach("totals.csv", "a,b\n1,2"u8.ToArray());
                await doc.ChangePagesAsync("Rotate", [new PageStep.Rotate([2], 1)]);
                await doc.SaveAsync();
            }

            // 6. A smaller copy of the commented form.
            var small = Path.Combine(folder, "smaller.pdf");
            await using (var doc = await DocumentSession.OpenAsync(commented))
            {
                await doc.SaveSmallerCopyAsync(small, new ShrinkOptions(100));
            }

            // 7. A sanitized copy of the worked file.
            var clean = Path.Combine(folder, "sanitized.pdf");
            await using (var doc = await DocumentSession.OpenAsync(worked))
            {
                await doc.SaveSanitizedCopyAsync(clean, SanitizeParts.All);
            }

            // 8. The commented form signed with a certificate, a visible box on page 1.
            var signedCopy = Path.Combine(folder, "signed.pdf");
            File.Copy(commented, signedCopy);
            await using (var doc = await DocumentSession.OpenAsync(signedCopy))
            {
                using var key = System.Security.Cryptography.RSA.Create(2048);
                var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Reader Check", key,
                    System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
                await doc.SignWithCertificateAsync(new PDFinium.Core.Signatures.SignRequest(certificate,
                    new PDFinium.Core.Signatures.SignPlacement.OnPage(0, new PdfRect(330, 40, 560, 100))) { Reason = "Reader check" });
            }

            if (qpdf != null)
            {
                foreach (var file in new[] { form, commented, flat, worked, small, clean, signedCopy })
                {
                    QpdfCheck(qpdf, file);
                }

                QpdfCheck(qpdf, locked, "open me");
            }

            var f = PdfJs(form);
            Assert.Null(f.Error);
            Assert.Equal("Ada Lovelace", f.Fields["name"][0].GetString());
            Assert.Equal("Line one\nLine two", f.Fields["notes"][0].GetString());
            Assert.Equal("Medium", Text(f.Fields["size"][0]));
            Assert.Equal("Two", Text(f.Fields["pick"][0]));
            Assert.Equal("08/12/2026", f.Fields["when"][0].GetString());
            Assert.Contains(f.Annotations[0], a => a.Field == "color" && a.Subtype == "Widget");
            Assert.Contains("Blue", f.Fields["color"].Select(Text));
            Assert.Contains("Yes", f.Fields["agree"].Select(Text));
            Assert.All(f.Annotations[0], a => Assert.True(a.Appearance, $"{a.Field} has no appearance"));

            var c = PdfJs(commented);
            Assert.Null(c.Error);
            Assert.Equal("Grace Hopper", c.Fields["name"][0].GetString());
            var kinds = c.Annotations[0].Where(a => a.Subtype != "Widget" && a.Subtype != "Popup").Select(a => a.Subtype).Order().ToList();
            Assert.Equal(["FreeText", "Highlight", "Square", "Stamp", "Text"], kinds);
            Assert.Contains(c.Annotations[0], a => a.Subtype == "Text" && a.Contents == "Check the total");
            Assert.Contains(c.Annotations[0], a => a.Subtype == "FreeText" && a.Contents == "Approved by the board");

            var noPassword = PdfJs(locked);
            Assert.StartsWith("PasswordException", noPassword.Error);
            var p = PdfJs(locked, "open me");
            Assert.Null(p.Error);
            Assert.Equal("Grace Hopper", p.Fields["name"][0].GetString());
            Assert.Equal(5, p.Annotations[0].Count(a => a.Subtype is not "Widget" and not "Popup"));

            var fl = PdfJs(flat);
            Assert.Null(fl.Error);
            Assert.Empty(fl.Fields);
            Assert.True(!fl.Annotations[0].Any(a => a.Subtype is "Widget" or "Text" or "FreeText" or "Stamp" or "Square" or "Highlight"),
                string.Join(", ", fl.Annotations[0].Select(a => $"{a.Subtype} {a.Field}")));
            Assert.Contains("Grace Hopper", fl.Text[0]);
            Assert.Contains("Approved by the board", fl.Text[0]);

            var sg = PdfJs(signedCopy);
            Assert.Null(sg.Error);
            Assert.Equal("Grace Hopper", sg.Fields["name"][0].GetString());
            Assert.Contains(sg.Annotations[0], a => a.Subtype == "Widget" && a.Field == "Signature1");

            var w = PdfJs(worked);
            Assert.Null(w.Error);
            Assert.Equal(3, w.Pages);
            Assert.DoesNotContain("12345", w.Text[0]);
            Assert.Contains("12345", w.Text[1]); // Only page 1 was marked.
            Assert.Contains("Public", w.Text[0]);
            Assert.Contains("Page 1 of 3", w.Text[0]);
            Assert.Contains("DRAFT", w.Text[1]);
            Assert.Contains("Added words on page two", w.Text[1]);
            Assert.Equal("Reader check", w.Info["title"].GetString());
            Assert.Equal("PDFinium tests", w.Info["author"].GetString());
            Assert.Equal(["totals.csv"], w.Attachments);

            var s = PdfJs(small);
            Assert.Null(s.Error);
            Assert.Equal("Grace Hopper", s.Fields["name"][0].GetString());

            var z = PdfJs(clean);
            Assert.Null(z.Error);
            Assert.Equal(3, z.Pages);
            Assert.Empty(z.Attachments);
            Assert.False(z.Info.TryGetValue("title", out var title) && title.GetString() is { Length: > 0 });
            Assert.Contains("DRAFT", z.Text[1]);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>A field value that pdf.js gives as a string or a one-item list.</summary>
    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array when value.GetArrayLength() > 0 => value[0].GetString(),
        _ => null,
    };
}
