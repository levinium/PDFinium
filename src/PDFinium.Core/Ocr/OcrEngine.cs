using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using RapidOcrNet;
using SkiaSharp;

namespace PDFinium.Core.Ocr;

/// <summary>A word read from a picture: its text and its box in the picture's pixels.</summary>
public sealed record OcrWord(string Text, double Left, double Top, double Right, double Bottom);

/// <summary>
/// Reads words in pictures. Bundled: PaddleOCR's PP-OCRv5 Latin models, run by ONNX Runtime
/// through RapidOcrNet. On Intel Macs, which ONNX Runtime has no build for, Apple's Vision
/// framework instead, through the small pdfinium-vision-ocr program next to the app.
/// </summary>
public static class OcrEngine
{
    private const string VisionHelper = "pdfinium-vision-ocr";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static RapidOcr? _ocr;
    private static string? _problem;

    /// <summary>Uses Vision on any Mac (for tests; Intel Macs always do).</summary>
    internal static bool PreferVision { get; set; }

    /// <summary>
    /// The longest side the text finder looks at; words are still read from the full picture.
    /// A 300 dpi Letter page is 3300 px, which made ONNX Runtime hold about 1.8 GB; at 2000 px it
    /// holds about 0.7 GB, faster, and 7 pt print reads the same.
    /// </summary>
    private const int DetectSide = 2000;

    private static bool UsesVision =>
        OperatingSystem.IsMacOS() && (PreferVision || RuntimeInformation.ProcessArchitecture == Architecture.X64);

    private static string VisionPath => Path.Combine(AppContext.BaseDirectory, VisionHelper);

    /// <summary>Why OCR can't run on this computer, or null when it can (it may still fail to load).</summary>
    public static string? UnavailableReason =>
        _problem ?? (UsesVision && !File.Exists(VisionPath)
            ? "PDFinium's text recognizer for this Mac (" + VisionHelper + ") is missing from the app. Reinstalling PDFinium should bring it back."
            : null);

    /// <summary>
    /// The words in <paramref name="picture"/>, top to bottom, left to right within a line.
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine couldn't run here (the message says why).</exception>
    public static async Task<IReadOnlyList<OcrWord>> ReadAsync(SKBitmap picture, CancellationToken cancel = default)
    {
        if (UnavailableReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        await Gate.WaitAsync(cancel);
        try
        {
            return UsesVision ? await ReadWithVisionAsync(picture, cancel) : await ReadWithPaddleAsync(picture, cancel);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<IReadOnlyList<OcrWord>> ReadWithPaddleAsync(SKBitmap picture, CancellationToken cancel)
    {
        var ocr = Load();
        var side = Math.Min(DetectSide, Math.Max(picture.Width, picture.Height));
        var options = RapidOcrOptions.Default with { ImgResize = side, MaxSideLen = side + 200, ReturnWordBox = true };
        var result = await ocr.DetectAsync(picture, options, null, cancel);
        var words = new List<OcrWord>();
        foreach (var block in result.TextBlocks)
        {
            foreach (var word in block.WordResults ?? [])
            {
                var text = word.Text.Trim();
                var points = word.BoxPoints;
                if (text.Length == 0 || points == null || points.Length == 0)
                {
                    continue;
                }

                words.Add(new OcrWord(text, points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y)));
            }
        }

        return words;
    }

    /// <summary>Vision, in its own process: the picture goes in a temporary PNG, the words come back one a line.</summary>
    private static async Task<IReadOnlyList<OcrWord>> ReadWithVisionAsync(SKBitmap picture, CancellationToken cancel)
    {
        var file = Path.Combine(Path.GetTempPath(), "pdfinium-ocr-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await using (var stream = File.Create(file))
            {
                picture.Encode(stream, SKEncodedImageFormat.Png, 100);
            }

            MakeRunnable(VisionPath);
            var start = new ProcessStartInfo(VisionPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add(file);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("PDFinium couldn't start its text recognizer.");

            // A page takes a few seconds; two minutes means it's stuck.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                cancel.ThrowIfCancellationRequested();
                throw new InvalidOperationException("PDFinium's text recognizer took too long on a page and was stopped.");
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("PDFinium's text recognizer couldn't read a page: " + (await errors).Trim());
            }

            return Parse(await output);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("PDFinium couldn't run its text recognizer: " + e.Message, e);
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The helper's lines: left, top, right, bottom and the word, separated by tabs.</summary>
    internal static List<OcrWord> Parse(string output)
    {
        var words = new List<OcrWord>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\t', 5);
            if (parts.Length == 5 && parts[4].Trim().Length > 0
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var left)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var top)
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var right)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var bottom))
            {
                words.Add(new OcrWord(parts[4].Trim(), left, top, right, bottom));
            }
        }

        return words;
    }

    /// <summary>Copies can lose the "may run" mark; put it back where the app's folder allows.</summary>
    private static void MakeRunnable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            if (!mode.HasFlag(UnixFileMode.UserExecute))
            {
                File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The model files, by full path in the app's folder. RapidOcrNet's own default is a relative
    /// "models" folder, which only works when the app happens to start in its own folder.
    /// </summary>
    internal static IReadOnlyList<string> ModelPaths
    {
        get
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "models", "v5");
            return
            [
                Path.Combine(folder, "ch_PP-OCRv5_mobile_det.onnx"),
                Path.Combine(folder, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                Path.Combine(folder, "latin_PP-OCRv5_rec_mobile_infer.onnx"),
                Path.Combine(folder, "ppocrv5_latin_dict.txt"),
            ];
        }
    }

    /// <summary>
    /// Unloads the engine when a job is done: ONNX Runtime keeps its working memory for as long
    /// as the engine lives. The next job loads it again (about a second).
    /// </summary>
    public static async Task ReleaseAsync()
    {
        await Gate.WaitAsync();
        try
        {
            (_ocr as IDisposable)?.Dispose();
            _ocr = null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static RapidOcr Load()
    {
        if (_ocr != null)
        {
            return _ocr;
        }

        try
        {
            var ocr = new RapidOcr();
            var paths = ModelPaths;
            ocr.InitModels(paths[0], paths[1], paths[2], paths[3]);
            return _ocr = ocr;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or TypeInitializationException or FileNotFoundException or DirectoryNotFoundException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            _problem = "PDFinium couldn't start its OCR engine on this computer: " + e.Message;
            throw new InvalidOperationException(_problem, e);
        }
    }
}
