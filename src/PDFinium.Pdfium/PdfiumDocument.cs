using System.Runtime.InteropServices;

namespace PDFinium.Pdfium;

/// <summary>Why PDFium could not open a file, from FPDF_GetLastError.</summary>
public enum PdfiumError
{
    None = 0,
    Unknown = 1,
    File = 2,
    Format = 3,
    Password = 4,
    Security = 5,
    Page = 6,
}

public sealed class PdfiumException(PdfiumError error, string message) : Exception(message)
{
    public PdfiumError Error { get; } = error;
}

/// <summary>Field types as PDFium's form engine reports them.</summary>
public enum PdfiumFieldType
{
    Unknown = 0,
    PushButton = 1,
    CheckBox = 2,
    RadioButton = 3,
    ComboBox = 4,
    ListBox = 5,
    TextField = 6,
    Signature = 7,
}

/// <summary>One widget as PDFium's own form engine reads it.</summary>
public sealed record PdfiumField(int Page, string Name, PdfiumFieldType Type, string Value, bool Checked, int Flags);

/// <summary>A rectangle in PDF page space (points, origin bottom-left).</summary>
public readonly record struct PdfRect(double Left, double Bottom, double Right, double Top);

/// <summary>
/// A document opened in PDFium for display and search. The bytes are copied into native memory
/// that lives as long as the document, because PDFium reads from the buffer lazily.
///
/// Form-field widgets are removed from this in-memory copy as each page is first rendered, so
/// the page picture shows no fields: PDFinium draws fields itself, from its own model. The
/// file on disk is never written through this class.
/// </summary>
public sealed class PdfiumDocument : IAsyncDisposable
{
    private nint _doc;
    private nint _buffer;
    private readonly HashSet<int> _widgetsRemoved = [];

    private PdfiumDocument(nint doc, nint buffer, int pageCount)
    {
        _doc = doc;
        _buffer = buffer;
        PageCount = pageCount;
    }

    public int PageCount { get; }

    public static Task<PdfiumDocument> OpenAsync(byte[] bytes, string? password = null) =>
        PdfiumThread.Invoke(() =>
        {
            var buffer = (nint)0;
            unsafe
            {
                buffer = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
            }

            var doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, password);
            if (doc == 0)
            {
                var error = (PdfiumError)Native.FPDF_GetLastError();
                unsafe { NativeMemory.Free((void*)buffer); }
                throw new PdfiumException(error, error switch
                {
                    PdfiumError.Password => "This PDF is protected by a password.",
                    PdfiumError.Format => "This file is damaged or is not a PDF.",
                    PdfiumError.Security => "This PDF uses a kind of protection PDFinium can't open.",
                    _ => "PDFinium couldn't read this file.",
                });
            }

            return new PdfiumDocument(doc, buffer, Native.FPDF_GetPageCount(doc));
        });

    /// <summary>Page size in points as displayed, that is after the page's own /Rotate.</summary>
    public Task<(double Width, double Height)[]> GetPageSizesAsync() =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            var sizes = new (double, double)[PageCount];
            for (var i = 0; i < PageCount; i++)
            {
                Native.FPDF_GetPageSizeByIndexF(_doc, i, out var size);
                sizes[i] = (size.Width, size.Height);
            }

            return sizes;
        });

    /// <summary>
    /// Renders a page into <paramref name="target"/>, BGRA premultiplied, top row first. The
    /// page fills width x height pixels; the page's own rotation is applied by PDFium.
    /// </summary>
    public Task RenderAsync(int pageIndex, int width, int height, byte[] target, int stride, CancellationToken cancel = default) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            if (target.Length < stride * height)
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
                RemoveWidgets(pageIndex, page);
                bitmap = Native.FPDFBitmap_CreateEx(width, height, Native.FPDFBitmap_BGRA, handle.AddrOfPinnedObject(), stride);
                Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.FPDF_ANNOT | Native.FPDF_LCD_TEXT);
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

    /// <summary>Finds <paramref name="text"/> on a page; each hit is one or more rectangles.</summary>
    public Task<IReadOnlyList<IReadOnlyList<PdfRect>>> FindAsync(int pageIndex, string text, bool matchCase, CancellationToken cancel = default) =>
        PdfiumThread.Invoke<IReadOnlyList<IReadOnlyList<PdfRect>>>(() =>
        {
            Check();
            var hits = new List<IReadOnlyList<PdfRect>>();
            var page = Native.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                return hits;
            }

            var textPage = Native.FPDFText_LoadPage(page);
            var find = Native.FPDFText_FindStart(textPage, text, matchCase ? 1u : 0u, 0);
            try
            {
                while (Native.FPDFText_FindNext(find) != 0)
                {
                    var start = Native.FPDFText_GetSchResultIndex(find);
                    var count = Native.FPDFText_GetSchCount(find);
                    var rects = new List<PdfRect>();
                    var n = Native.FPDFText_CountRects(textPage, start, count);
                    for (var r = 0; r < n; r++)
                    {
                        Native.FPDFText_GetRect(textPage, r, out var l, out var t, out var right, out var b);
                        rects.Add(new PdfRect(l, b, right, t));
                    }

                    hits.Add(rects);
                }
            }
            finally
            {
                Native.FPDFText_FindClose(find);
                Native.FPDFText_ClosePage(textPage);
                Native.FPDF_ClosePage(page);
            }

            return hits;
        }, cancel);

    /// <summary>
    /// Every form widget as PDFium's form engine reads it. An independent check on what PDFinium
    /// writes; call it before rendering, which removes widgets from this copy.
    /// </summary>
    public Task<IReadOnlyList<PdfiumField>> ReadFormFieldsAsync() =>
        PdfiumThread.Invoke<IReadOnlyList<PdfiumField>>(() =>
        {
            Check();
            var fields = new List<PdfiumField>();
            unsafe
            {
                // FPDF_FORMFILLINFO version 1 with no callbacks; generously sized and zeroed.
                var info = (nint)NativeMemory.AllocZeroed(1024);
                Marshal.WriteInt32(info, 1);
                var form = Native.FPDFDOC_InitFormFillEnvironment(_doc, info);
                try
                {
                    for (var p = 0; p < PageCount; p++)
                    {
                        var page = Native.FPDF_LoadPage(_doc, p);
                        if (page == 0)
                        {
                            continue;
                        }

                        // The form engine answers some questions (checked state) only for pages it has seen load.
                        Native.FORM_OnAfterLoadPage(page, form);
                        for (var i = 0; i < Native.FPDFPage_GetAnnotCount(page); i++)
                        {
                            var annot = Native.FPDFPage_GetAnnot(page, i);
                            if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_WIDGET)
                            {
                                fields.Add(new PdfiumField(
                                    p,
                                    Utf16(length => Native.FPDFAnnot_GetFormFieldName(form, annot, 0, length), (b, l) => Native.FPDFAnnot_GetFormFieldName(form, annot, b, l)),
                                    (PdfiumFieldType)Native.FPDFAnnot_GetFormFieldType(form, annot),
                                    Utf16(length => Native.FPDFAnnot_GetFormFieldValue(form, annot, 0, length), (b, l) => Native.FPDFAnnot_GetFormFieldValue(form, annot, b, l)),
                                    Native.FPDFAnnot_IsChecked(form, annot) != 0,
                                    Native.FPDFAnnot_GetFormFieldFlags(form, annot)));
                            }

                            Native.FPDFPage_CloseAnnot(annot);
                        }

                        Native.FORM_OnBeforeClosePage(page, form);
                        Native.FPDF_ClosePage(page);
                    }
                }
                finally
                {
                    if (form != 0)
                    {
                        Native.FPDFDOC_ExitFormFillEnvironment(form);
                    }

                    NativeMemory.Free((void*)info);
                }
            }

            return fields;
        });

    /// <summary>Reads a UTF-16LE string through PDFium's ask-for-length-then-fill pattern.</summary>
    private static string Utf16(Func<uint, uint> size, Func<nint, uint, uint> fill)
    {
        var bytes = size(0);
        if (bytes <= 2)
        {
            return "";
        }

        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            fill(buffer, bytes);
            return Marshal.PtrToStringUni(buffer, (int)(bytes / 2) - 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void RemoveWidgets(int pageIndex, nint page)
    {
        if (!_widgetsRemoved.Add(pageIndex))
        {
            return;
        }

        for (var i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
        {
            var annot = Native.FPDFPage_GetAnnot(page, i);
            var subtype = Native.FPDFAnnot_GetSubtype(annot);
            Native.FPDFPage_CloseAnnot(annot);
            if (subtype == Native.FPDF_ANNOT_WIDGET)
            {
                Native.FPDFPage_RemoveAnnot(page, i);
            }
        }
    }

    private void Check() => ObjectDisposedException.ThrowIf(_doc == 0, this);

    public async ValueTask DisposeAsync()
    {
        await PdfiumThread.Invoke(() =>
        {
            if (_doc != 0)
            {
                Native.FPDF_CloseDocument(_doc);
                _doc = 0;
            }

            if (_buffer != 0)
            {
                unsafe { NativeMemory.Free((void*)_buffer); }
                _buffer = 0;
            }
        });
    }
}
