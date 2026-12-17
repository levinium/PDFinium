using System.Globalization;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using SkiaSharp;

namespace PDFinium.Core;

public enum ImageFormat
{
    Png,
    Jpeg,
}

/// <summary>Pictures of pages: the format and how many dots per inch.</summary>
public sealed record ExportOptions(ImageFormat Format, int Dpi, int JpegQuality = 90);

/// <summary>Output for printers and pictures: the document as it is now, fields and comments included.</summary>
public sealed partial class DocumentSession
{
    /// <summary>The most pixels one page picture may have (about 12,000 by 10,000).</summary>
    private const long MaxPixels = 120_000_000;

    /// <summary>Why the owner's limits stop printing, or null when printing is allowed.</summary>
    public string? CantPrintReason => Allowed.HasFlag(PdfPermissions.Print) ? null
        : "The owner of this file doesn't allow it to be printed. Enter its permissions password on the Protect tab first.";

    /// <summary>Why the owner's limits stop pages being saved as pictures, or null when allowed.</summary>
    public string? CantExportReason => Allowed.HasFlag(PdfPermissions.Copy) ? null
        : "The owner of this file doesn't allow its contents to be copied. Enter its permissions password on the Protect tab first.";

    /// <summary>A separate PDFium copy of the document as it is now, to print or draw from; dispose it after.</summary>
    /// <remarks>Fields are drawn into the copy: PDFium draws form fields only through a form handle.</remarks>
    /// <param name="printing">For paper: fields set not to print (often Print and Reset buttons) are left out.</param>
    public async Task<PdfiumDocument> OpenForOutputAsync(bool printing = false) => await PdfiumDocument.OpenAsync(await BuildForOutputAsync(printing));

    /// <summary>The document as it is now with its fields drawn into the pages, for other programs to print.</summary>
    /// <param name="printing">For paper: fields set not to print (often Print and Reset buttons) are left out.</param>
    public Task<byte[]> BuildForOutputAsync(bool printing = false) => Task.Run(() =>
    {
        using var built = PdfSource.Open(Build());
        return Flattener.Flatten(built, forms: true, comments: false, printing).Bytes;
    });

    /// <summary>Writes the document as an editable Word file (.docx), fields filled in.</summary>
    public async Task<Conversion.WordResult> SaveAsWordAsync(string path, IReadOnlyList<int>? pages = null, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (CantExportReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        await using var output = await OpenForOutputAsync();
        var temp = path + ".pdfinium-tmp";
        try
        {
            Conversion.WordResult result;
            await using (var file = File.Create(temp))
            {
                result = await Conversion.WordWriter.WriteAsync(output, file, pages, progress, cancel);
            }

            File.Move(temp, path, overwrite: true);
            return result;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>The file names pictures of <paramref name="pages"/> get: "Report - page 03.png".</summary>
    public static IReadOnlyList<string> ExportNames(string documentName, IReadOnlyList<int> pages, int pageCount, ImageFormat format)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(documentName);
        var digits = pageCount.ToString(CultureInfo.InvariantCulture).Length;
        var extension = format == ImageFormat.Png ? ".png" : ".jpg";
        return [.. pages.Select(p => $"{stem} - page {(p + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')}{extension}")];
    }

    /// <summary>Saves each of <paramref name="pages"/> as a picture in <paramref name="folder"/>; returns the files written.</summary>
    public async Task<IReadOnlyList<string>> ExportPagesAsync(string folder, IReadOnlyList<int> pages, ExportOptions options, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (CantExportReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var names = ExportNames(DisplayName, pages, Pages.Count, options.Format);
        var written = new List<string>();
        await using var output = await OpenForOutputAsync();
        var sizes = await output.GetPageSizesAsync();
        for (var i = 0; i < pages.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (w, h) = sizes[pages[i]];
            var scale = options.Dpi / 72.0;
            var (width, height) = (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
            if ((long)width * height > MaxPixels)
            {
                var fit = Math.Sqrt(MaxPixels / ((double)width * height));
                (width, height) = (Math.Max(1, (int)(width * fit)), Math.Max(1, (int)(height * fit)));
            }

            var pixels = new byte[width * height * 4];
            await output.RenderOutputAsync(pages[i], width, height, pixels, width * 4, printing: false, cancel);
            var path = System.IO.Path.Combine(folder, names[i]);
            await Task.Run(() =>
            {
                using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(options.Format == ImageFormat.Png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, options.JpegQuality)
                    ?? throw new IOException("The picture couldn't be made.");
                using var file = File.Create(path);
                data.SaveTo(file);
            }, cancel);
            written.Add(path);
            progress?.Report(i + 1);
        }

        return written;
    }
}
