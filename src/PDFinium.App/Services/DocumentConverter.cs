using System.Diagnostics;
using System.Runtime.Versioning;

namespace PDFinium.App.Services;

/// <summary>A program that can turn a word-processing document into a PDF.</summary>
public enum ConverterKind
{
    Word,
    LibreOffice,
}

public sealed record ConversionResult(byte[] Pdf, ConverterKind Converter);

/// <summary>No converter is installed, or the one there failed; the message says which, in plain words.</summary>
public sealed class ConversionException(string message, bool noConverter = false, Exception? inner = null) : Exception(message, inner)
{
    public bool NoConverter { get; } = noConverter;
}

/// <summary>
/// Converts Word, RTF and OpenDocument files to PDF with a program already on the computer:
/// Microsoft Word on Windows (exact layout), otherwise LibreOffice (free, every platform).
/// PDFinium has no layout engine of its own for these formats.
/// </summary>
public static class DocumentConverter
{
    public static readonly string[] Extensions = [".docx", ".doc", ".docm", ".dotx", ".dot", ".rtf", ".odt"];

    public const string LibreOfficeUrl = "https://www.libreoffice.org/download/download-libreoffice/";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public static bool CanConvert(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The converter that would be used, or null when none is installed.</summary>
    public static ConverterKind? Available()
    {
        if (OperatingSystem.IsWindows() && Type.GetTypeFromProgID("Word.Application") != null)
        {
            return ConverterKind.Word;
        }

        return FindLibreOffice() != null ? ConverterKind.LibreOffice : null;
    }

    public static string Describe(ConverterKind kind) => kind == ConverterKind.Word ? "Microsoft Word" : "LibreOffice";

    public static async Task<ConversionResult> ConvertAsync(string input, ConverterKind? only = null)
    {
        var kind = only ?? Available() ?? throw new ConversionException(
            OperatingSystem.IsWindows()
                ? "Turning a Word document into a PDF needs Microsoft Word or the free LibreOffice, and neither is installed."
                : "Turning a Word document into a PDF needs the free LibreOffice, which isn't installed. (Or save it as PDF from Word, then use Find fields.)",
            noConverter: true);

        var work = Directory.CreateTempSubdirectory("pdfinium-convert-");
        try
        {
            // Work on a copy, so a file open in Word stays untouched and odd names don't matter.
            var copy = Path.Combine(work.FullName, "document" + Path.GetExtension(input).ToLowerInvariant());
            File.Copy(input, copy);
            var output = Path.Combine(work.FullName, "document.pdf");
            if (kind == ConverterKind.Word && OperatingSystem.IsWindows())
            {
                await WithWord(copy, output);
            }
            else
            {
                await WithLibreOffice(copy, work.FullName);
            }

            if (!File.Exists(output))
            {
                throw new ConversionException($"{Describe(kind)} didn't produce a PDF from \"{Path.GetFileName(input)}\".");
            }

            return new ConversionResult(await File.ReadAllBytesAsync(output), kind);
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // ---- Microsoft Word (Windows, through COM) ------------------------------------------------

    [SupportedOSPlatform("windows")]
    private static Task WithWord(string input, string output)
    {
        var done = new TaskCompletionSource();

        // Office automation needs a single-threaded apartment.
        var thread = new Thread(() =>
        {
            // Word turns calls away while it is busy; wait for it rather than failing at once.
            using var retry = ComRetryFilter.Register(TimeSpan.FromSeconds(60));
            try
            {
                ExportWithWord(input, output);
                done.SetResult();
            }
            catch (System.Runtime.InteropServices.COMException e) when (e.HResult is unchecked((int)0x80010001) or unchecked((int)0x8001010A))
            {
                done.SetException(new ConversionException("Microsoft Word stayed busy and didn't take the document. If Word is showing a message or a dialog, close it, then try again.", inner: e));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "Word export",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(Timeout).ContinueWith(t =>
        {
            if (t.Exception?.InnerException is TimeoutException)
            {
                throw new ConversionException("Microsoft Word didn't finish converting within two minutes.");
            }

            if (t.Exception?.InnerException is { } e)
            {
                throw e is ConversionException ? e : new ConversionException("Microsoft Word couldn't convert this document: " + e.Message, inner: e);
            }
        }, TaskScheduler.Default);
    }

    [SupportedOSPlatform("windows")]
    private static void ExportWithWord(string input, string output)
    {
        var type = Type.GetTypeFromProgID("Word.Application") ?? throw new ConversionException("Microsoft Word isn't installed.", noConverter: true);
        dynamic word = Activator.CreateInstance(type)!;

        // Word may hand back the copy the user already has open; then only our document is closed.
        var ours = (int)word.Documents.Count == 0;
        dynamic? doc = null;
        try
        {
            if (ours)
            {
                word.Visible = false;
                word.DisplayAlerts = 0; // wdAlertsNone
            }

            // Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles)
            doc = word.Documents.Open(input, false, true, false);

            // ExportAsFixedFormat(OutputFileName, wdExportFormatPDF, OpenAfterExport, wdExportOptimizeForPrint)
            doc.ExportAsFixedFormat(output, 17, false, 0);
        }
        finally
        {
            if (doc != null)
            {
                doc.Close(0); // wdDoNotSaveChanges
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(doc);
            }

            if (ours)
            {
                word.Quit(0);
            }

            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(word);
        }
    }

    // ---- LibreOffice (every platform, headless) -----------------------------------------------

    /// <summary>The soffice program, from the usual install places or the PATH.</summary>
    public static string? FindLibreOffice()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    // soffice.com waits for the conversion; soffice.exe returns at once.
                    candidates.Add(Path.Combine(root, "LibreOffice", "program", "soffice.com"));
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/LibreOffice.app/Contents/MacOS/soffice");
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications/LibreOffice.app/Contents/MacOS/soffice"));
        }
        else
        {
            candidates.Add("/usr/bin/soffice");
            candidates.Add("/usr/bin/libreoffice");
            candidates.Add("/usr/lib/libreoffice/program/soffice");
            candidates.Add("/opt/libreoffice/program/soffice");
            candidates.Add("/snap/bin/libreoffice");
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir, OperatingSystem.IsWindows() ? "soffice.com" : "soffice"));
            if (!OperatingSystem.IsWindows())
            {
                candidates.Add(Path.Combine(dir, "libreoffice"));
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task WithLibreOffice(string input, string outDir)
    {
        var soffice = FindLibreOffice() ?? throw new ConversionException("LibreOffice isn't installed.", noConverter: true);

        // A profile of PDFinium's own: works while LibreOffice is open, and is reused so later
        // conversions skip LibreOffice's first-run setup.
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDFinium", "libreoffice-profile");
        Directory.CreateDirectory(profile);
        var start = new ProcessStartInfo(soffice)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-env:UserInstallation=" + new Uri(profile + Path.DirectorySeparatorChar).AbsoluteUri, "--headless", "--norestore", "--nologo", "--convert-to", "pdf", "--outdir", outDir, input })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new ConversionException("LibreOffice couldn't be started.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cancel = new CancellationTokenSource(Timeout);
        try
        {
            await process.WaitForExitAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new ConversionException("LibreOffice didn't finish converting within two minutes.");
        }

        if (process.ExitCode != 0)
        {
            var detail = ((await stderr).Trim() + " " + (await stdout).Trim()).Trim();
            throw new ConversionException($"LibreOffice couldn't convert this document{(detail.Length > 0 ? ": " + detail : ".")}");
        }
    }
}
