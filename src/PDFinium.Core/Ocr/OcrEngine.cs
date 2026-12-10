using System.Runtime.InteropServices;
using RapidOcrNet;
using SkiaSharp;

namespace PDFinium.Core.Ocr;

/// <summary>A word read from a picture: its text and its box in the picture's pixels.</summary>
public sealed record OcrWord(string Text, double Left, double Top, double Right, double Bottom);

/// <summary>
/// The bundled OCR engine: PaddleOCR's PP-OCRv5 Latin models, run by ONNX Runtime through
/// RapidOcrNet. Loaded on first use and kept; one picture is read at a time.
/// </summary>
public static class OcrEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static RapidOcr? _ocr;
    private static string? _problem;

    /// <summary>Why OCR can't run on this computer, or null when it can (it may still fail to load).</summary>
    public static string? UnavailableReason =>
        _problem ?? (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? "Recognize Text needs a Mac with Apple silicon: the OCR engine PDFinium bundles isn't made for Intel Macs."
            : null);

    /// <summary>
    /// The words in <paramref name="picture"/>, top to bottom, left to right within a line.
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine couldn't be loaded here (the message says why).</exception>
    public static async Task<IReadOnlyList<OcrWord>> ReadAsync(SKBitmap picture, CancellationToken cancel = default)
    {
        if (UnavailableReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        await Gate.WaitAsync(cancel);
        try
        {
            var ocr = Load();
            var side = Math.Max(picture.Width, picture.Height);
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
            ocr.InitModels();
            return _ocr = ocr;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or TypeInitializationException or FileNotFoundException or DirectoryNotFoundException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            _problem = "PDFinium couldn't start its OCR engine on this computer: " + e.Message;
            throw new InvalidOperationException(_problem, e);
        }
    }
}
