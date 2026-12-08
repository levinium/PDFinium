using System.Runtime.InteropServices;

namespace PDFinium.Pdfium;

/// <summary>
/// Raw PDFium entry points. Only what PDFinium uses is declared; names and signatures follow the
/// public headers (fpdfview.h, fpdf_annot.h, fpdf_text.h). Everything here must be called on the
/// <see cref="PdfiumThread"/>: PDFium is not thread-safe.
/// </summary>
internal static partial class Native
{
    private const string Lib = "pdfium";

    // fpdfview.h ---------------------------------------------------------------------------

    [LibraryImport(Lib)]
    public static partial void FPDF_InitLibrary();

    [LibraryImport(Lib)]
    public static partial void FPDF_DestroyLibrary();

    [LibraryImport(Lib)]
    public static partial nint FPDF_LoadMemDocument64(nint data, nuint size, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);

    [LibraryImport(Lib)]
    public static partial void FPDF_CloseDocument(nint document);

    [LibraryImport(Lib)]
    public static partial uint FPDF_GetLastError();

    [LibraryImport(Lib)]
    public static partial int FPDF_GetPageCount(nint document);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDF_GetPageSizeByIndexF(nint document, int index, out SizeF size);

    [LibraryImport(Lib)]
    public static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport(Lib)]
    public static partial void FPDF_ClosePage(nint page);

    [LibraryImport(Lib)]
    public static partial int FPDFPage_GetRotation(nint page);

    [LibraryImport(Lib)]
    public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, nint firstScan, int stride);

    [LibraryImport(Lib)]
    public static partial void FPDFBitmap_Destroy(nint bitmap);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Lib)]
    public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    // fpdf_annot.h -------------------------------------------------------------------------

    [LibraryImport(Lib)]
    public static partial int FPDFPage_GetAnnotCount(nint page);

    [LibraryImport(Lib)]
    public static partial nint FPDFPage_GetAnnot(nint page, int index);

    [LibraryImport(Lib)]
    public static partial int FPDFAnnot_GetSubtype(nint annot);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_CloseAnnot(nint annot);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_RemoveAnnot(nint page, int index);

    // fpdf_text.h --------------------------------------------------------------------------

    [LibraryImport(Lib)]
    public static partial nint FPDFText_LoadPage(nint page);

    [LibraryImport(Lib)]
    public static partial void FPDFText_ClosePage(nint textPage);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FPDFText_FindStart(nint textPage, string findWhat, uint flags, int startIndex);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFText_FindNext(nint handle);

    [LibraryImport(Lib)]
    public static partial int FPDFText_GetSchResultIndex(nint handle);

    [LibraryImport(Lib)]
    public static partial int FPDFText_GetSchCount(nint handle);

    [LibraryImport(Lib)]
    public static partial void FPDFText_FindClose(nint handle);

    [LibraryImport(Lib)]
    public static partial int FPDFText_CountRects(nint textPage, int startIndex, int count);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFText_GetRect(nint textPage, int rectIndex, out double left, out double top, out double right, out double bottom);

    // Constants --------------------------------------------------------------------------

    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    public const int FPDF_REVERSE_BYTE_ORDER = 0x10;
    public const int FPDFBitmap_BGRA = 4;
    public const int FPDF_ANNOT_WIDGET = 20;

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeF
    {
        public float Width;
        public float Height;
    }

    // fpdf_formfill.h / fpdf_annot.h form fields ----------------------------------------------

    [LibraryImport(Lib)]
    public static partial nint FPDFDOC_InitFormFillEnvironment(nint document, nint formInfo);

    [LibraryImport(Lib)]
    public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);

    [LibraryImport(Lib)]
    public static partial int FPDFAnnot_GetFormFieldType(nint form, nint annot);

    [LibraryImport(Lib)]
    public static partial uint FPDFAnnot_GetFormFieldName(nint form, nint annot, nint buffer, uint length);

    [LibraryImport(Lib)]
    public static partial uint FPDFAnnot_GetFormFieldValue(nint form, nint annot, nint buffer, uint length);

    [LibraryImport(Lib)]
    public static partial int FPDFAnnot_IsChecked(nint form, nint annot);

    [LibraryImport(Lib)]
    public static partial int FPDFAnnot_GetFormFieldFlags(nint form, nint annot);




    [LibraryImport(Lib)]
    public static partial void FORM_OnAfterLoadPage(nint page, nint form);

    [LibraryImport(Lib)]
    public static partial void FORM_OnBeforeClosePage(nint page, nint form);
}
