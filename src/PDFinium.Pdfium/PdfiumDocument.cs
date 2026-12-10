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
public readonly record struct PdfRect(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;

    public double Height => Top - Bottom;
}

/// <summary>
/// A document opened in PDFium for display and search. The bytes are copied into native memory
/// that lives as long as the document, because PDFium reads from the buffer lazily.
///
/// Form-field widgets are removed from this in-memory copy as each page is first rendered, so
/// the page picture shows no fields: PDFinium draws fields itself, from its own model. The
/// file on disk is never written through this class.
/// </summary>
public sealed partial class PdfiumDocument : IAsyncDisposable
{
    private nint _doc;
    private nint _buffer;
    private readonly HashSet<int> _widgetsRemoved = [];

    /// <summary>
    /// Widgets PDFium draws itself, by page and box: fields the app keeps as they are and doesn't
    /// draw, such as signed signatures and push buttons. Every other widget the app draws.
    /// </summary>
    public IReadOnlyCollection<(int Page, PdfRect Rect)> KeptWidgets { get; set; } = [];

    private PdfiumDocument(nint doc, nint buffer, int pageCount)
    {
        _doc = doc;
        _buffer = buffer;
        PageCount = pageCount;
    }

    public int PageCount { get; private set; }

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
                RemoveDrawnByApp(pageIndex, page);
                bitmap = Native.FPDFBitmap_CreateEx(width, height, Native.FPDFBitmap_BGRA, handle.AddrOfPinnedObject(), stride);
                Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.FPDF_ANNOT | Native.FPDF_LCD_TEXT);
                if (KeptWidgets.Any(k => k.Page == pageIndex))
                {
                    DrawKeptWidgets(page, bitmap, width, height);
                }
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
    /// The widgets left on the page after <see cref="RemoveDrawnByApp"/> (signed signatures, push
    /// buttons), drawn from their appearances by PDFium's form layer.
    /// </summary>
    private unsafe void DrawKeptWidgets(nint page, nint bitmap, int width, int height)
    {
        // FPDF_FORMFILLINFO version 1 with no callbacks; generously sized and zeroed.
        var info = (nint)NativeMemory.AllocZeroed(1024);
        Marshal.WriteInt32(info, 1);
        var form = Native.FPDFDOC_InitFormFillEnvironment(_doc, info);
        try
        {
            if (form != 0)
            {
                Native.FORM_OnAfterLoadPage(page, form);
                Native.FPDF_FFLDraw(form, bitmap, page, 0, 0, width, height, 0, Native.FPDF_ANNOT | Native.FPDF_LCD_TEXT);
                Native.FORM_OnBeforeClosePage(page, form);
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
    /// Where <paramref name="pattern"/> matches the page's text (lines joined by line breaks), as
    /// boxes per match; <paramref name="accept"/> can turn a match down (a failed check digit).
    /// </summary>
    public Task<IReadOnlyList<IReadOnlyList<PdfRect>>> FindPatternAsync(int pageIndex, System.Text.RegularExpressions.Regex pattern, Func<string, bool>? accept = null, CancellationToken cancel = default) =>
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
            try
            {
                // The page's text, and for each letter of it the character PDFium counts it as.
                var count = Native.FPDFText_CountChars(textPage);
                var text = new System.Text.StringBuilder(count);
                var at = new List<int>(count);
                for (var i = 0; i < count; i++)
                {
                    var code = Native.FPDFText_GetUnicode(textPage, i);
                    var letters = code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32((int)code) : " ";
                    text.Append(letters);
                    at.AddRange(Enumerable.Repeat(i, letters.Length));
                }

                foreach (System.Text.RegularExpressions.Match match in pattern.Matches(text.ToString()))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (match.Length == 0 || (accept != null && !accept(match.Value)))
                    {
                        continue;
                    }

                    var start = at[match.Index];
                    var rects = new List<PdfRect>();
                    var n = Native.FPDFText_CountRects(textPage, start, at[match.Index + match.Length - 1] - start + 1);
                    for (var r = 0; r < n; r++)
                    {
                        Native.FPDFText_GetRect(textPage, r, out var l, out var t, out var right, out var b);
                        rects.Add(new PdfRect(l, b, right, t));
                    }

                    if (rects.Count > 0)
                    {
                        hits.Add(rects);
                    }
                }
            }
            finally
            {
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

    /// <summary>
    /// The page's text, vector paths and images in user space, for finding where form fields
    /// belong. Paths inside form XObjects are included with their transforms applied.
    /// </summary>
    public Task<PageContent> ReadPageContentAsync(int pageIndex, CancellationToken cancel = default) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            var chars = new List<PageChar>();
            var paths = new List<PagePath>();
            var images = new List<PdfRect>();
            var page = Native.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                return new PageContent(chars, paths, images);
            }

            try
            {
                var textPage = Native.FPDFText_LoadPage(page);
                try
                {
                    var count = Native.FPDFText_CountChars(textPage);
                    for (var i = 0; i < count; i++)
                    {
                        var code = (int)Native.FPDFText_GetUnicode(textPage, i);
                        var generated = Native.FPDFText_IsGenerated(textPage, i) == 1;
                        Native.FPDFText_GetCharBox(textPage, i, out var l, out var r, out var b, out var t);
                        chars.Add(new PageChar(code, new PdfRect(l, b, r, t), Native.FPDFText_GetFontSize(textPage, i), generated));
                    }
                }
                finally
                {
                    Native.FPDFText_ClosePage(textPage);
                }

                var identity = new Native.Matrix { A = 1, D = 1 };
                var n = Native.FPDFPage_CountObjects(page);
                for (var i = 0; i < n; i++)
                {
                    ReadObject(Native.FPDFPage_GetObject(page, i), identity, false, paths, images, 0);
                }
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }

            return new PageContent(chars, paths, images);
        }, cancel);

    private static void ReadObject(nint obj, Native.Matrix outer, bool nested, List<PagePath> paths, List<PdfRect> images, int depth)
    {
        var type = Native.FPDFPageObj_GetType(obj);
        Native.FPDFPageObj_GetMatrix(obj, out var own);
        var m = nested ? Multiply(own, outer) : own;
        switch (type)
        {
            case Native.FPDF_PAGEOBJ_PATH:
                ReadPath(obj, m, paths);
                break;
            case Native.FPDF_PAGEOBJ_IMAGE:
                if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) != 0)
                {
                    images.Add(nested ? Transform(new PdfRect(l, b, r, t), outer) : new PdfRect(l, b, r, t));
                }

                break;
            case Native.FPDF_PAGEOBJ_FORM when depth < 8:
                var count = Native.FPDFFormObj_CountObjects(obj);
                for (var i = 0; i < count; i++)
                {
                    ReadObject(Native.FPDFFormObj_GetObject(obj, new System.Runtime.InteropServices.CULong((uint)i)), m, true, paths, images, depth + 1);
                }

                break;
        }
    }

    private static void ReadPath(nint path, Native.Matrix m, List<PagePath> paths)
    {
        Native.FPDFPath_GetDrawMode(path, out var fillMode, out var stroke);
        var lines = new List<PageLine>();
        var curves = false;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        (double X, double Y) start = default, last = default;
        var segments = Native.FPDFPath_CountSegments(path);
        for (var i = 0; i < segments; i++)
        {
            var seg = Native.FPDFPath_GetPathSegment(path, i);
            Native.FPDFPathSegment_GetPoint(seg, out var px, out var py);
            var p = (X: m.A * px + m.C * py + m.E, Y: m.B * px + m.D * py + m.F);
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            switch (Native.FPDFPathSegment_GetType(seg))
            {
                case Native.FPDF_SEGMENT_MOVETO:
                    start = p;
                    break;
                case Native.FPDF_SEGMENT_LINETO:
                    lines.Add(new PageLine(last.X, last.Y, p.X, p.Y));
                    break;
                case Native.FPDF_SEGMENT_BEZIERTO:
                    curves = true;
                    break;
            }

            last = p;
            if (Native.FPDFPathSegment_GetClose(seg) != 0)
            {
                if (last != start)
                {
                    lines.Add(new PageLine(last.X, last.Y, start.X, start.Y));
                }

                last = start;
            }
        }

        if (segments > 0)
        {
            paths.Add(new PagePath(new PdfRect(minX, minY, maxX, maxY), stroke != 0, fillMode != 0, curves, lines));
        }
    }

    /// <summary>Inner then outer: the result maps a point through <paramref name="inner"/> first.</summary>
    private static Native.Matrix Multiply(Native.Matrix inner, Native.Matrix outer) => new()
    {
        A = inner.A * outer.A + inner.B * outer.C,
        B = inner.A * outer.B + inner.B * outer.D,
        C = inner.C * outer.A + inner.D * outer.C,
        D = inner.C * outer.B + inner.D * outer.D,
        E = inner.E * outer.A + inner.F * outer.C + outer.E,
        F = inner.E * outer.B + inner.F * outer.D + outer.F,
    };

    private static PdfRect Transform(PdfRect r, Native.Matrix m)
    {
        double[] xs = [r.Left, r.Right, r.Left, r.Right], ys = [r.Bottom, r.Bottom, r.Top, r.Top];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (var i = 0; i < 4; i++)
        {
            var x = m.A * xs[i] + m.C * ys[i] + m.E;
            var y = m.B * xs[i] + m.D * ys[i] + m.F;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }

        return new PdfRect(minX, minY, maxX, maxY);
    }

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

    /// <summary>Form widgets and comments are drawn by the app from its own model, so edits show at once.</summary>
    private void RemoveDrawnByApp(int pageIndex, nint page)
    {
        if (!_widgetsRemoved.Add(pageIndex))
        {
            return;
        }

        for (var i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
        {
            var annot = Native.FPDFPage_GetAnnot(page, i);
            var subtype = Native.FPDFAnnot_GetSubtype(annot);

            // A stamp is drawn by the app only if PDFinium placed it as a picture.
            var ourImage = subtype == Native.FPDF_ANNOT_STAMP && StringValue(annot, "Subj") == "Image";
            Native.FPDFPage_CloseAnnot(annot);
            if (ourImage)
            {
                Native.FPDFPage_RemoveAnnot(page, i);
                continue;
            }

            if (subtype == Native.FPDF_ANNOT_WIDGET && IsKept(pageIndex, page, i))
            {
                continue;
            }

            if (subtype is Native.FPDF_ANNOT_WIDGET or Native.FPDF_ANNOT_TEXT or Native.FPDF_ANNOT_POPUP
                or Native.FPDF_ANNOT_HIGHLIGHT or Native.FPDF_ANNOT_UNDERLINE or Native.FPDF_ANNOT_STRIKEOUT or Native.FPDF_ANNOT_FREETEXT
                or Native.FPDF_ANNOT_LINE or Native.FPDF_ANNOT_SQUARE or Native.FPDF_ANNOT_CIRCLE)
            {
                Native.FPDFPage_RemoveAnnot(page, i);
            }
        }
    }

    private bool IsKept(int pageIndex, nint page, int index)
    {
        if (KeptWidgets.Count == 0)
        {
            return false;
        }

        var annot = Native.FPDFPage_GetAnnot(page, index);
        try
        {
            if (Native.FPDFAnnot_GetRect(annot, out var r) == 0)
            {
                return false;
            }

            var (left, right) = (Math.Min(r.Left, r.Right), Math.Max(r.Left, r.Right));
            var (bottom, top) = (Math.Min(r.Bottom, r.Top), Math.Max(r.Bottom, r.Top));
            return KeptWidgets.Any(k => k.Page == pageIndex && Math.Abs(k.Rect.Left - left) < 0.5 && Math.Abs(k.Rect.Right - right) < 0.5
                && Math.Abs(k.Rect.Bottom - bottom) < 0.5 && Math.Abs(k.Rect.Top - top) < 0.5);
        }
        finally
        {
            Native.FPDFPage_CloseAnnot(annot);
        }
    }

    private static unsafe string StringValue(nint annot, string key)
    {
        var length = Native.FPDFAnnot_GetStringValue(annot, key, 0, 0);
        if (length <= 2 || length > 4096)
        {
            return "";
        }

        var buffer = new byte[length];
        fixed (byte* p = buffer)
        {
            Native.FPDFAnnot_GetStringValue(annot, key, (nint)p, length);
        }

        return System.Text.Encoding.Unicode.GetString(buffer, 0, (int)length - 2);
    }

    /// <summary>Whether the file is password-protected (opened with its password).</summary>
    public Task<bool> IsEncryptedAsync() => PdfiumThread.Invoke(() =>
    {
        Check();
        return Native.FPDF_GetSecurityHandlerRevision(_doc) >= 0;
    });

    /// <summary>The whole file written again without its protection.</summary>
    public Task<byte[]> SaveDecryptedAsync() => PdfiumThread.Invoke(() =>
    {
        Check();
        return Save(_doc, Native.FPDF_REMOVE_SECURITY);
    });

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
