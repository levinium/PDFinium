using PDFinium.Core.Forms;
using PDFinium.Core.Ocr;
using PDFinium.Core.Text;
using PDFinium.Pdfium;
using SkiaSharp;

namespace PDFinium.Core;

/// <summary>What Recognize Text did: pages read, pages left because they had text, words added.</summary>
public sealed record OcrReport(int Pages, int SkippedWithText, int Words);

/// <summary>Recognize Text: an invisible layer of words over scanned pages, so they search, select and copy.</summary>
public sealed partial class DocumentSession
{
    /// <summary>The resolution pages are read at: fine enough for small print, not slower than it needs.</summary>
    private const double OcrDpi = 300;

    /// <summary>
    /// Reads <paramref name="pages"/> as pictures and puts each word found on the page as
    /// invisible text exactly over its picture, as one undo step. Pages that already have text
    /// are left as they are. <paramref name="progress"/> gets each page as it finishes.
    /// </summary>
    /// <exception cref="InvalidOperationException">OCR can't run on this computer (the message says why).</exception>
    public async Task<OcrReport> RecognizeTextAsync(IReadOnlyList<int> pages, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (OcrEngine.UnavailableReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var edits = new List<PageObjectEdit>();
        var (read, skipped, words, done) = (0, 0, 0, 0);
        try
        {
            foreach (var page in Valid(pages).ToList())
            {
                cancel.ThrowIfCancellationRequested();
                if (HasText(await PageItemsAsync(page)))
                {
                    skipped++;
                }
                else
                {
                    var texts = await ReadPageAsync(page, cancel);
                    read++;
                    words += texts.Count;
                    if (texts.Count > 0)
                    {
                        edits.Add(new PageObjectEdit(page, []) { Texts = texts });
                    }
                }

                progress?.Report(++done);
            }
        }
        finally
        {
            await OcrEngine.ReleaseAsync();
        }

        if (edits.Count > 0)
        {
            SetStamps([.. _stamps, .. edits], "Recognize text");
        }

        return new OcrReport(read, skipped, words);
    }

    /// <summary>A page counts as having text when it holds at least a short sentence of letters (a scanner's stamp doesn't).</summary>
    private static bool HasText(IEnumerable<PageItem> items) =>
        items.SelectMany(i => i switch
        {
            TextParagraph p => p.Lines,
            TextLine l => [l],
            _ => (IEnumerable<TextLine>)[],
        }).Sum(l => l.Text.Count(char.IsLetterOrDigit)) >= 20;

    /// <summary>The page drawn as it is seen, read, and its words as invisible text in the page's own space.</summary>
    private async Task<List<NewText>> ReadPageAsync(int page, CancellationToken cancel)
    {
        var g = Pages[page].Geometry;

        // As seen on screen (turned pages upright), at 300 dots per inch, but never a huge picture.
        var scale = Math.Min(OcrDpi / 72, 5000 / Math.Max(1, Math.Max(g.Width, g.Height)));
        var (w, h) = (Math.Max(1, (int)Math.Round(g.Width * scale)), Math.Max(1, (int)Math.Round(g.Height * scale)));
        var pixels = new byte[w * h * 4];
        await Pdfium.RenderAsync(page, w, h, pixels, w * 4, cancel);
        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);

        var texts = new List<NewText>();
        foreach (var word in await OcrEngine.ReadAsync(bitmap, cancel))
        {
            // The word's box on the page as seen, in points; its letters sit on a baseline a fifth
            // of the box up from the bottom, as tall as the box.
            var (left, top, right, bottom) = (word.Left / scale, word.Top / scale, word.Right / scale, word.Bottom / scale);
            var height = bottom - top;
            if (height < 1 || right - left < 1)
            {
                continue;
            }

            var text = Printable(word.Text);
            var size = height * 0.95;
            var measured = FontMetrics.Measure(FieldFont.Helvetica, false, false, text, size);
            var (x, y) = g.ToUser(left, bottom - height * 0.2);
            texts.Add(new NewText(text, "Helvetica", size, x, y, 0)
            {
                Invisible = true,
                Angle = g.Rotate,
                Stretch = measured > 0 ? (right - left) / measured : 1,
            });
        }

        return texts;
    }

    /// <summary>Letters the standard fonts can hold (Latin-1 and the Windows extras); others become '?'.</summary>
    private static string Printable(string text) =>
        new([.. text.Select(c => c < 0x100 || "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ".Contains(c) ? c : '?')]);
}
