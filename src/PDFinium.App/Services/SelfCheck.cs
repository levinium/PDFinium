using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFinium.Core;
using PDFinium.Core.Ocr;
using PDFinium.Core.Signatures;
using SkiaSharp;
using Velopack;

namespace PDFinium.App.Services;

/// <summary>
/// <c>PDFinium --self-check report.txt</c>: runs the parts that depend on what was packaged (PDFium,
/// the OCR engine and its models, signing, saving) in the installed app, with no window, and
/// writes what passed. The release jobs run it on every package from a folder other than the
/// app's own, as a double-clicked file would start it. Exit code 0 when everything passed.
/// </summary>
internal static class SelfCheck
{
    public static int Run(string reportPath)
    {
        var report = new StringBuilder();
        var failed = 0;
        void Line(string text)
        {
            report.AppendLine(text);
            Console.WriteLine(text);
        }

        Line($"PDFinium {Version} self-check on {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
        Line($"App folder: {AppContext.BaseDirectory}");
        Line($"Started in: {Environment.CurrentDirectory}");

        var work = Path.Combine(Path.GetTempPath(), "pdfinium-self-check-" + Environment.ProcessId);
        Directory.CreateDirectory(work);
        try
        {
            var steps = new (string Name, Func<string, Task<string>> Run)[]
            {
                ("PDFium opens and draws a page", OpenAndDraw),
                ("Recognize Text reads the page", Recognize),
                ("A certificate signature signs and checks back", SignAndCheck),
                ("Saving keeps a change", SaveAndReopen),
            };
            foreach (var (name, run) in steps)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    var detail = run(work).GetAwaiter().GetResult();
                    Line($"PASS {name} ({detail}; {clock.Elapsed.TotalSeconds:0.0} s)");
                }
                catch (Exception e)
                {
                    failed++;
                    Line($"FAIL {name}: {e}");
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        Line(failed == 0 ? "ALL PASSED" : $"{failed} FAILED");
        try
        {
            File.WriteAllText(reportPath, report.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Couldn't write {reportPath}: {e.Message}");
            return 2;
        }

        return failed == 0 ? 0 : 1;
    }

    /// <summary>The version the build was given (a release's tag), without the commit suffix.</summary>
    private static string Version =>
        typeof(SelfCheck).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    /// <summary>
    /// <c>PDFinium --self-check-update repository feed report.txt</c>, in an installed copy: finds the
    /// newer version on the given server, downloads it, and applies it as the app exits, as the
    /// Restart button does. The update test then checks the installed copy is the new version.
    /// </summary>
    public static int RunUpdate(string repository, string feed, string reportPath)
    {
        var report = new StringBuilder();
        void Line(string text)
        {
            report.AppendLine(text);
            Console.WriteLine(text);
            File.WriteAllText(reportPath, report.ToString());
        }

        try
        {
            Line($"PDFinium {Version} update check against {feed}");
            var manager = new UpdateManager(new ReleaseFeedSource(repository, feed));
            if (!manager.IsInstalled)
            {
                Line("FAIL this copy isn't installed");
                return 1;
            }

            if (manager.CheckForUpdatesAsync().GetAwaiter().GetResult() is not { } update)
            {
                Line("FAIL no newer version was found");
                return 1;
            }

            Line($"PASS found version {update.TargetFullRelease.Version} ({(update.DeltasToTarget.Length > 0 ? $"{update.DeltasToTarget.Length} delta" : "full")} download)");
            manager.DownloadUpdatesAsync(update).GetAwaiter().GetResult();
            Line("PASS downloaded it; applying as the app exits");
            manager.ApplyUpdatesAndExit(update.TargetFullRelease);
            return 0;
        }
        catch (Exception e)
        {
            Line($"FAIL {e}");
            return 1;
        }
    }

    private static readonly string[] Lines = ["Shipped to Riverside Avenue", "Invoice number 48213", "Total thirty dollars"];

    /// <summary>A Letter page with three lines of large Helvetica.</summary>
    private static string SamplePdf(string work, string name)
    {
        var text = string.Concat(Lines.Select((l, i) => $"BT /F1 28 Tf 72 {700 - i * 60} Td ({l}) Tj ET "));
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R >> >> /Contents 5 0 R >>",
            $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
        };
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f\r\n");
        foreach (var o in offsets)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n\r\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(work, name);
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
        return path;
    }

    private static async Task<SKBitmap> Draw(DocumentSession doc, double scale)
    {
        var g = doc.Pages[0].Geometry;
        var (w, h) = ((int)(g.Width * scale), (int)(g.Height * scale));
        var pixels = new byte[w * h * 4];
        await doc.Pdfium.RenderAsync(0, w, h, pixels, w * 4);
        var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }

    private static async Task<string> OpenAndDraw(string work)
    {
        await using var doc = await DocumentSession.OpenAsync(SamplePdf(work, "draw.pdf"));
        using var bitmap = await Draw(doc, 1);
        var dark = 0;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                dark += bitmap.GetPixel(x, y).Green < 128 ? 1 : 0;
            }
        }

        return dark > 200 ? $"{doc.Pages.Count} page, {dark} dark samples" : throw new InvalidOperationException($"the page came out blank ({dark} dark samples)");
    }

    private static async Task<string> Recognize(string work)
    {
        if (OcrEngine.UnavailableReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        await using var doc = await DocumentSession.OpenAsync(SamplePdf(work, "ocr.pdf"));
        using var bitmap = await Draw(doc, 300 / 72.0);
        var words = (await OcrEngine.ReadAsync(bitmap)).Select(w => w.Text.Trim('.', ',')).ToList();
        var missing = new[] { "Riverside", "48213", "thirty" }.Where(w => !words.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        var engine = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "Apple Vision" : "PaddleOCR";
        return missing.Count == 0
            ? $"{engine}: {words.Count} words"
            : throw new InvalidOperationException($"{engine} missed {string.Join(", ", missing)}; read: {string.Join(" ", words)}");
    }

    private static async Task<string> SignAndCheck(string work)
    {
        var path = SamplePdf(work, "sign.pdf");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=PDFinium Self Check", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        await using (var doc = await DocumentSession.OpenAsync(path))
        {
            await doc.SignWithCertificateAsync(new SignRequest(certificate, new SignPlacement.OnPage(0, new PDFinium.Pdfium.PdfRect(340, 60, 560, 120))) { Reason = "Self-check" });
        }

        await using var signed = await DocumentSession.OpenAsync(path);
        var check = (await signed.CheckSignaturesAsync()).Single();
        return check is { Intact: true, CoversWholeFile: true, Signer: "PDFinium Self Check" }
            ? "intact, covers the file"
            : throw new InvalidOperationException($"intact {check.Intact}, covers {check.CoversWholeFile}, signer {check.Signer}: {check.Problem}");
    }

    private static async Task<string> SaveAndReopen(string work)
    {
        var path = SamplePdf(work, "save.pdf");
        await using (var doc = await DocumentSession.OpenAsync(path))
        {
            doc.SetInfo(doc.Info with { Title = "Self-check title" });
            await doc.SaveAsync();
        }

        await using var again = await DocumentSession.OpenAsync(path);
        return again.Info.Title == "Self-check title" ? "title kept" : throw new InvalidOperationException($"the title read back as \"{again.Info.Title}\"");
    }
}
