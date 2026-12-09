using System.Runtime.InteropServices;
using System.Text;

namespace PDFinium.Pdfium;

/// <summary>
/// One piece of text as the page draws it: a text object at the top level of the page's
/// content, by its index among the page's objects.
/// </summary>
/// <param name="Index">The object's index on the page, in the file as it was opened or last saved.</param>
/// <param name="Size">The size it is drawn at in points (its font size scaled by its matrix).</param>
/// <param name="X">Where its first letter's baseline starts, in PDF user space.</param>
/// <param name="Color">Its fill colour as 0xRRGGBB.</param>
/// <param name="Upright">False for rotated, skewed or mirrored text.</param>
public sealed record TextRun(
    int Index, string Text, PdfRect Bounds, double X, double Y, double Size,
    string FontName, int FontFlags, int FontWeight, int ItalicAngle, uint Color, int RenderMode, bool Upright);

/// <summary>
/// New words for some text objects: the objects are taken off the page and the words drawn in
/// one of the standard PDF fonts (Helvetica, Times or Courier and their bold and italic forms).
/// </summary>
public sealed record TextReplacement(int PageIndex, IReadOnlyList<int> Objects, string Text, string FontName, double Size, double X, double Y, uint Color);

public sealed partial class PdfiumDocument
{
    /// <summary>The text objects at the top level of a page, in drawing order.</summary>
    public Task<IReadOnlyList<TextRun>> ReadTextRunsAsync(int pageIndex, CancellationToken cancel = default) =>
        PdfiumThread.Invoke<IReadOnlyList<TextRun>>(() =>
        {
            Check();
            var runs = new List<TextRun>();
            var page = Native.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                return runs;
            }

            var textPage = Native.FPDFText_LoadPage(page);
            try
            {
                var count = Native.FPDFPage_CountObjects(page);
                for (var i = 0; i < count; i++)
                {
                    var obj = Native.FPDFPage_GetObject(page, i);
                    if (Native.FPDFPageObj_GetType(obj) == Native.FPDF_PAGEOBJ_TEXT && ReadRun(obj, i, textPage) is { } run)
                    {
                        runs.Add(run);
                    }
                }
            }
            finally
            {
                Native.FPDFText_ClosePage(textPage);
                Native.FPDF_ClosePage(page);
            }

            return runs;
        }, cancel);

    private static TextRun? ReadRun(nint obj, int index, nint textPage)
    {
        var text = ObjectText(obj, textPage);
        if (text.Length == 0 || Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0)
        {
            return null;
        }

        Native.FPDFPageObj_GetMatrix(obj, out var m);
        Native.FPDFTextObj_GetFontSize(obj, out var size);
        Native.FPDFPageObj_GetFillColor(obj, out var red, out var green, out var blue, out _);
        var font = Native.FPDFTextObj_GetFont(obj);
        Native.FPDFFont_GetItalicAngle(font, out var angle);

        // Upright: no turn or slant, not mirrored. The drawn size is the font size times the
        // matrix's vertical scale.
        var scaleY = Math.Sqrt(m.C * m.C + m.D * m.D);
        var upright = Math.Abs(m.B) < 0.01 * Math.Abs(m.A) && Math.Abs(m.C) < 0.01 * Math.Abs(m.D) && m.A > 0 && m.D > 0;
        return new TextRun(
            index, text, new PdfRect(l, b, r, t), m.E, m.F, size * scaleY,
            FontName(font), Native.FPDFFont_GetFlags(font), Native.FPDFFont_GetWeight(font), angle,
            (Math.Min(red, 255u) << 16) | (Math.Min(green, 255u) << 8) | Math.Min(blue, 255u),
            Native.FPDFTextObj_GetTextRenderMode(obj), upright);
    }

    private static unsafe string ObjectText(nint obj, nint textPage)
    {
        var length = Native.FPDFTextObj_GetText(obj, textPage, 0, new CULong(0)).Value;
        if (length <= 2 || length > 1 << 20)
        {
            return "";
        }

        var buffer = new byte[(int)length];
        fixed (byte* p = buffer)
        {
            Native.FPDFTextObj_GetText(obj, textPage, (nint)p, new CULong(length));
        }

        return Encoding.Unicode.GetString(buffer, 0, (int)length - 2);
    }

    private static unsafe string FontName(nint font)
    {
        if (font == 0)
        {
            return "";
        }

        var length = Native.FPDFFont_GetBaseFontName(font, 0, 0);
        if (length <= 1 || length > 1024)
        {
            return "";
        }

        var buffer = new byte[(int)length];
        fixed (byte* p = buffer)
        {
            Native.FPDFFont_GetBaseFontName(font, (nint)p, length);
        }

        return Encoding.UTF8.GetString(buffer, 0, (int)length - 1);
    }

    /// <summary>
    /// Opens <paramref name="bytes"/> in place of the current file and applies the replacements,
    /// so the pages show the edited text. Object indexes in the replacements refer to
    /// <paramref name="bytes"/> as they are.
    /// </summary>
    public Task ReloadAsync(byte[] bytes, IReadOnlyList<TextReplacement> replacements) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            var buffer = (nint)0;
            unsafe
            {
                buffer = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
            }

            var doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, null);
            if (doc == 0)
            {
                unsafe { NativeMemory.Free((void*)buffer); }
                throw new PdfiumException((PdfiumError)Native.FPDF_GetLastError(), "PDFinium couldn't reopen this file.");
            }

            Apply(doc, replacements);
            Native.FPDF_CloseDocument(_doc);
            unsafe { NativeMemory.Free((void*)_buffer); }
            _doc = doc;
            _buffer = buffer;
            PageCount = Native.FPDF_GetPageCount(doc);
            _widgetsRemoved.Clear();
        });

    /// <summary>
    /// The file with the replacements made, as an incremental update after <paramref name="bytes"/>:
    /// the changed pages get new content streams; everything else is left as it is.
    /// </summary>
    public static Task<byte[]> SaveWithTextAsync(byte[] bytes, IReadOnlyList<TextReplacement> replacements) =>
        PdfiumThread.Invoke(() =>
        {
            var buffer = (nint)0;
            unsafe
            {
                buffer = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
            }

            var doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, null);
            try
            {
                if (doc == 0)
                {
                    throw new PdfiumException((PdfiumError)Native.FPDF_GetLastError(), "PDFinium couldn't reopen this file to save the text changes.");
                }

                Apply(doc, replacements);
                return SaveIncremental(doc);
            }
            finally
            {
                if (doc != 0)
                {
                    Native.FPDF_CloseDocument(doc);
                }

                unsafe { NativeMemory.Free((void*)buffer); }
            }
        });

    private static void Apply(nint doc, IReadOnlyList<TextReplacement> replacements)
    {
        foreach (var onPage in replacements.GroupBy(r => r.PageIndex))
        {
            var page = Native.FPDF_LoadPage(doc, onPage.Key);
            if (page == 0)
            {
                continue;
            }

            try
            {
                // Find every object first: removing one shifts the indexes of those after it.
                var count = Native.FPDFPage_CountObjects(page);
                var old = onPage.SelectMany(r => r.Objects).Distinct().Where(i => i >= 0 && i < count)
                    .Select(i => Native.FPDFPage_GetObject(page, i)).ToList();
                foreach (var r in onPage.Where(r => r.Text.Length > 0))
                {
                    var text = Native.FPDFPageObj_NewTextObj(doc, r.FontName, (float)r.Size);
                    if (text == 0)
                    {
                        continue;
                    }

                    Native.FPDFText_SetText(text, r.Text);
                    Native.FPDFPageObj_SetFillColor(text, (r.Color >> 16) & 0xFF, (r.Color >> 8) & 0xFF, r.Color & 0xFF, 255);
                    Native.FPDFPageObj_Transform(text, 1, 0, 0, 1, r.X, r.Y);
                    Native.FPDFPage_InsertObject(page, text);
                }

                foreach (var obj in old)
                {
                    if (Native.FPDFPage_RemoveObject(page, obj) != 0)
                    {
                        Native.FPDFPageObj_Destroy(obj);
                    }
                }

                Native.FPDFPage_GenerateContent(page);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    [ThreadStatic]
    private static MemoryStream? _saving;

    private static unsafe byte[] SaveIncremental(nint doc)
    {
        _saving = new MemoryStream();
        try
        {
            var write = new Native.FileWrite { Version = 1, WriteBlock = &WriteBlock };
            if (Native.FPDF_SaveAsCopy(doc, &write, Native.FPDF_INCREMENTAL) == 0)
            {
                throw new PdfiumException(PdfiumError.Unknown, "PDFinium couldn't save the text changes.");
            }

            return _saving.ToArray();
        }
        finally
        {
            _saving = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe int WriteBlock(Native.FileWrite* self, nint data, CULong size)
    {
        _saving?.Write(new ReadOnlySpan<byte>((void*)data, (int)size.Value));
        return 1;
    }
}
