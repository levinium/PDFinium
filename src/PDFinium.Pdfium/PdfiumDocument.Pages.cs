using System.Runtime.InteropServices;

namespace PDFinium.Pdfium;

/// <summary>One change to a document's pages. Page numbers are 0-based and mean the pages as they are when the step runs.</summary>
public abstract record PageStep
{
    /// <summary>Takes <see cref="Pages"/> out and puts them, in that order, so the first is at <see cref="To"/> in the result.</summary>
    public sealed record Move(IReadOnlyList<int> Pages, int To) : PageStep;

    public sealed record Delete(IReadOnlyList<int> Pages) : PageStep;

    /// <summary>Quarter turns clockwise, added to each page's own turn.</summary>
    public sealed record Rotate(IReadOnlyList<int> Pages, int Turns) : PageStep;

    /// <summary>An empty page of the given size in points, put at <see cref="At"/>.</summary>
    public sealed record Blank(int At, double Width, double Height) : PageStep;

    /// <summary>Pages of another file (all of them when <see cref="Pages"/> is null), put at <see cref="At"/>.</summary>
    public sealed record Insert(int At, byte[] From, IReadOnlyList<int>? Pages, string? Password = null) : PageStep;

    /// <summary>Copies of pages of this document, put at <see cref="At"/>.</summary>
    public sealed record Copy(IReadOnlyList<int> Pages, int At) : PageStep;

    /// <summary>New page boxes: the paper (media box) and the part shown (crop box); null leaves one as it is.</summary>
    public sealed record Boxes(IReadOnlyList<int> Pages, PdfRect? Media, PdfRect? Crop) : PageStep;
}

public sealed partial class PdfiumDocument
{
    /// <summary>The file with its pages changed, written as an incremental update after <paramref name="bytes"/>.</summary>
    public static Task<byte[]> ChangePagesAsync(byte[] bytes, IReadOnlyList<PageStep> steps) =>
        PdfiumThread.Invoke(() =>
        {
            using var doc = Loaded.From(bytes, null, "PDFinium couldn't reopen this file to change its pages.");
            foreach (var step in steps)
            {
                Run(doc.Doc, bytes, step);
            }

            return SaveIncremental(doc.Doc);
        });

    /// <summary>A new file holding copies of <paramref name="pages"/> of <paramref name="bytes"/>, in that order.</summary>
    public static Task<byte[]> ExtractPagesAsync(byte[] bytes, IReadOnlyList<int> pages) =>
        PdfiumThread.Invoke(() =>
        {
            using var source = Loaded.From(bytes, null, "PDFinium couldn't reopen this file to take pages out of it.");
            var doc = Native.FPDF_CreateNewDocument();
            try
            {
                if (Native.FPDF_ImportPagesByIndex(doc, source.Doc, [.. pages], new CULong((uint)pages.Count), 0) == 0)
                {
                    throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't copy those pages.");
                }

                return Save(doc, Native.FPDF_NO_INCREMENTAL);
            }
            finally
            {
                Native.FPDF_CloseDocument(doc);
            }
        });

    /// <summary>How many pages a file has, or null when it can't be opened (damaged, or needs a password).</summary>
    public static Task<int?> CountPagesAsync(byte[] bytes, string? password = null) =>
        PdfiumThread.Invoke(() =>
        {
            try
            {
                using var doc = Loaded.From(bytes, password, "");
                return (int?)Native.FPDF_GetPageCount(doc.Doc);
            }
            catch (PdfiumException)
            {
                return null;
            }
        });

    private static void Run(nint doc, byte[] bytes, PageStep step)
    {
        var count = Native.FPDF_GetPageCount(doc);
        List<int> Valid(IReadOnlyList<int> pages) => [.. pages.Where(p => p >= 0 && p < count).Distinct()];
        switch (step)
        {
            case PageStep.Move m when Valid(m.Pages) is { Count: > 0 } pages:
                if (Native.FPDF_MovePages(doc, [.. pages], new CULong((uint)pages.Count), Math.Clamp(m.To, 0, count - pages.Count)) == 0)
                {
                    throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't move those pages.");
                }

                break;
            case PageStep.Delete d:
                foreach (var p in Valid(d.Pages).OrderDescending())
                {
                    Native.FPDFPage_Delete(doc, p);
                }

                break;
            case PageStep.Rotate r:
                foreach (var p in Valid(r.Pages))
                {
                    var page = Native.FPDF_LoadPage(doc, p);
                    if (page != 0)
                    {
                        Native.FPDFPage_SetRotation(page, ((Native.FPDFPage_GetRotation(page) + r.Turns) % 4 + 4) % 4);
                        Native.FPDF_ClosePage(page);
                    }
                }

                break;
            case PageStep.Blank b:
                var blank = Native.FPDFPage_New(doc, Math.Clamp(b.At, 0, count), b.Width, b.Height);
                if (blank == 0)
                {
                    throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't add a page.");
                }

                Native.FPDF_ClosePage(blank);
                break;
            case PageStep.Insert i:
                using (var other = Loaded.From(i.From, i.Password, "PDFinium couldn't open that file."))
                {
                    Import(doc, other.Doc, i.Pages, Math.Clamp(i.At, 0, count));
                }

                break;
            case PageStep.Copy c when Valid(c.Pages) is { Count: > 0 } pages:
                // From a second copy of the same file: PDFium copies between two documents.
                using (var same = Loaded.From(bytes, null, "PDFinium couldn't copy those pages."))
                {
                    Import(doc, same.Doc, pages, Math.Clamp(c.At, 0, count));
                }

                break;
            case PageStep.Boxes x:
                foreach (var p in Valid(x.Pages))
                {
                    var page = Native.FPDF_LoadPage(doc, p);
                    if (page == 0)
                    {
                        continue;
                    }

                    if (x.Media is { } media)
                    {
                        Native.FPDFPage_SetMediaBox(page, (float)media.Left, (float)media.Bottom, (float)media.Right, (float)media.Top);
                    }

                    if (x.Crop is { } crop)
                    {
                        Native.FPDFPage_SetCropBox(page, (float)crop.Left, (float)crop.Bottom, (float)crop.Right, (float)crop.Top);
                    }

                    Native.FPDF_ClosePage(page);
                }

                break;
        }
    }

    private static void Import(nint doc, nint from, IReadOnlyList<int>? pages, int at)
    {
        int[] indexes = pages is null ? [.. Enumerable.Range(0, Native.FPDF_GetPageCount(from))] : [.. pages];
        if (indexes.Length > 0 && Native.FPDF_ImportPagesByIndex(doc, from, indexes, new CULong((uint)indexes.Length), at) == 0)
        {
            throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't copy those pages.");
        }
    }

    private static unsafe byte[] Save(nint doc, uint flags)
    {
        _saving = new MemoryStream();
        try
        {
            var write = new Native.FileWrite { Version = 1, WriteBlock = &WriteBlock };
            if (Native.FPDF_SaveAsCopy(doc, &write, flags) == 0)
            {
                throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't write the file.");
            }

            return _saving.ToArray();
        }
        finally
        {
            _saving = null;
        }
    }

    /// <summary>A document PDFium has open from bytes, with the copy of the bytes it reads from.</summary>
    private readonly struct Loaded : IDisposable
    {
        private readonly nint _buffer;

        private Loaded(nint doc, nint buffer)
        {
            Doc = doc;
            _buffer = buffer;
        }

        public nint Doc { get; }

        public static Loaded From(byte[] bytes, string? password, string failure)
        {
            nint buffer;
            unsafe
            {
                buffer = (nint)NativeMemory.Alloc((nuint)Math.Max(1, bytes.Length));
            }

            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, password);
            if (doc == 0)
            {
                var error = (PdfiumError)Native.FPDF_GetLastError();
                unsafe { NativeMemory.Free((void*)buffer); }
                throw new PdfiumException(error, failure);
            }

            return new Loaded(doc, buffer);
        }

        public void Dispose()
        {
            Native.FPDF_CloseDocument(Doc);
            unsafe { NativeMemory.Free((void*)_buffer); }
        }
    }
}
