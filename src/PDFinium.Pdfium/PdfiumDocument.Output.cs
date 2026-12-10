using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PDFinium.Pdfium;

/// <summary>Output: pages drawn whole (fields and comments included) for pictures and printers.</summary>
public sealed partial class PdfiumDocument
{
    /// <summary>
    /// Renders a page as the file has it, annotations included, onto white: BGRA, top row first.
    /// Use on a document opened from the bytes to output, not the one on screen.
    /// </summary>
    public Task RenderOutputAsync(int pageIndex, int width, int height, byte[] target, int stride, bool printing, CancellationToken cancel = default) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            if (target.Length < (long)stride * height)
            {
                throw new ArgumentException("The target buffer is too small.", nameof(target));
            }

            var page = Native.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                throw new PdfiumException(PdfiumError.Page, $"Page {pageIndex + 1} couldn't be read.");
            }

            var handle = GCHandle.Alloc(target, GCHandleType.Pinned);
            var bitmap = (nint)0;
            try
            {
                bitmap = Native.FPDFBitmap_CreateEx(width, height, Native.FPDFBitmap_BGRA, handle.AddrOfPinnedObject(), stride);
                Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.FPDF_ANNOT | (printing ? Native.FPDF_PRINTING : 0));
            }
            finally
            {
                if (bitmap != 0)
                {
                    Native.FPDFBitmap_Destroy(bitmap);
                }

                handle.Free();
                Native.FPDF_ClosePage(page);
            }
        }, cancel);

    /// <summary>
    /// Prints pages to a Windows printer's device context, one sheet each: centred, turned to
    /// match the paper, and shrunk only when larger than the printable area. Deletes the DC.
    /// </summary>
    /// <param name="output">A file to print to instead of the printer (for printers that make files).</param>
    [SupportedOSPlatform("windows")]
    public Task PrintAsync(nint hdc, IReadOnlyList<int> pages, string title, string? output = null) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            var name = Marshal.StringToHGlobalUni(title);
            var file = output == null ? 0 : Marshal.StringToHGlobalUni(output);
            try
            {
                var info = new Native.DocInfo { Size = Marshal.SizeOf<Native.DocInfo>(), DocName = name, Output = file };
                if (Native.StartDocW(hdc, ref info) <= 0)
                {
                    throw new PdfiumException(PdfiumError.Unknown, "The printer didn't accept the document.");
                }

                var (paperWidth, paperHeight) = (Native.GetDeviceCaps(hdc, 8), Native.GetDeviceCaps(hdc, 10));
                var (dpiX, dpiY) = (Native.GetDeviceCaps(hdc, 88), Native.GetDeviceCaps(hdc, 90));
                foreach (var index in pages)
                {
                    Native.FPDF_GetPageSizeByIndexF(_doc, index, out var size);
                    var turn = (size.Width > size.Height) != (paperWidth > paperHeight);
                    var (w, h) = turn ? (size.Height, size.Width) : (size.Width, size.Height);
                    var (pixelsWide, pixelsHigh) = (w / 72 * dpiX, h / 72 * dpiY);
                    var shrink = Math.Min(1, Math.Min(paperWidth / pixelsWide, paperHeight / pixelsHigh));
                    var (x, y) = ((int)((paperWidth - pixelsWide * shrink) / 2), (int)((paperHeight - pixelsHigh * shrink) / 2));
                    if (Native.StartPage(hdc) <= 0)
                    {
                        throw new PdfiumException(PdfiumError.Unknown, "The printer stopped taking pages.");
                    }

                    var page = Native.FPDF_LoadPage(_doc, index);
                    if (page != 0)
                    {
                        // Rotated a quarter turn clockwise when the page lies the other way to the paper.
                        Native.FPDF_RenderPage(hdc, page, x, y, (int)(pixelsWide * shrink), (int)(pixelsHigh * shrink), turn ? 1 : 0, Native.FPDF_ANNOT | Native.FPDF_PRINTING);
                        Native.FPDF_ClosePage(page);
                    }

                    Native.EndPage(hdc);
                }

                Native.EndDoc(hdc);
            }
            finally
            {
                Native.DeleteDC(hdc);
                Marshal.FreeHGlobal(name);
                if (file != 0)
                {
                    Marshal.FreeHGlobal(file);
                }
            }
        });
}
