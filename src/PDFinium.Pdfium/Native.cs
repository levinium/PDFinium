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

    /// <summary>A text entry of an annotation as UTF-16LE with a terminating zero; returns its length in bytes.</summary>
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial ulong FPDFAnnot_GetStringValue(nint annot, string key, nint buffer, ulong length);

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

    [LibraryImport(Lib)]
    public static partial int FPDFText_CountChars(nint textPage);

    [LibraryImport(Lib)]
    public static partial uint FPDFText_GetUnicode(nint textPage, int index);

    [LibraryImport(Lib)]
    public static partial int FPDFText_IsGenerated(nint textPage, int index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFText_GetCharBox(nint textPage, int index, out double left, out double right, out double bottom, out double top);

    [LibraryImport(Lib)]
    public static partial double FPDFText_GetFontSize(nint textPage, int index);

    // fpdf_edit.h (read-only use) -----------------------------------------------------------

    [LibraryImport(Lib)]
    public static partial int FPDFPage_CountObjects(nint page);

    [LibraryImport(Lib)]
    public static partial nint FPDFPage_GetObject(nint page, int index);

    [LibraryImport(Lib)]
    public static partial int FPDFPageObj_GetType(nint pageObject);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_GetMatrix(nint pageObject, out Matrix matrix);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_GetBounds(nint pageObject, out float left, out float bottom, out float right, out float top);

    [LibraryImport(Lib)]
    public static partial int FPDFPath_CountSegments(nint path);

    [LibraryImport(Lib)]
    public static partial nint FPDFPath_GetPathSegment(nint path, int index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPathSegment_GetPoint(nint segment, out float x, out float y);

    [LibraryImport(Lib)]
    public static partial int FPDFPathSegment_GetType(nint segment);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPathSegment_GetClose(nint segment);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_GetDrawMode(nint path, out int fillMode, [MarshalAs(UnmanagedType.I4)] out int stroke);

    [LibraryImport(Lib)]
    public static partial int FPDFFormObj_CountObjects(nint formObject);

    // "unsigned long" index: 32 bits on Windows, 64 on macOS and Linux.
    [LibraryImport(Lib)]
    public static partial nint FPDFFormObj_GetObject(nint formObject, CULong index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFFormObj_RemoveObject(nint formObject, nint pageObject);

    // Text objects ---------------------------------------------------------------------------

    public const int FPDF_PAGEOBJ_TEXT = 1;

    /// <summary>The object's text; "unsigned long" length in bytes (32 bits on Windows, 64 elsewhere).</summary>
    [LibraryImport(Lib)]
    public static partial CULong FPDFTextObj_GetText(nint textObject, nint textPage, nint buffer, CULong length);

    [LibraryImport(Lib)]
    public static partial nint FPDFTextObj_GetFont(nint text);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFTextObj_GetFontSize(nint text, out float size);

    [LibraryImport(Lib)]
    public static partial int FPDFTextObj_GetTextRenderMode(nint text);

    [LibraryImport(Lib)]
    public static partial nuint FPDFFont_GetBaseFontName(nint font, nint buffer, nuint length);

    [LibraryImport(Lib)]
    public static partial int FPDFFont_GetFlags(nint font);

    [LibraryImport(Lib)]
    public static partial int FPDFFont_GetWeight(nint font);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFFont_GetItalicAngle(nint font, out int angle);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_GetFillColor(nint pageObject, out uint r, out uint g, out uint b, out uint a);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetFillColor(nint pageObject, uint r, uint g, uint b, uint a);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_GetStrokeColor(nint pageObject, out uint r, out uint g, out uint b, out uint a);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetStrokeColor(nint pageObject, uint r, uint g, uint b, uint a);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetStrokeWidth(nint pageObject, float width);

    /// <summary>0 butt, 1 round, 2 square.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetLineCap(nint pageObject, int lineCap);

    /// <summary>0 miter, 1 round, 2 bevel.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetLineJoin(nint pageObject, int lineJoin);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void FPDFPageObj_SetBlendMode(nint pageObject, string blendMode);

    [LibraryImport(Lib)]
    public static partial nint FPDFPageObj_NewImageObj(nint document);

    [LibraryImport(Lib)]
    public static partial nint FPDFPageObj_CreateNewPath(float x, float y);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_MoveTo(nint path, float x, float y);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_LineTo(nint path, float x, float y);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_BezierTo(nint path, float x1, float y1, float x2, float y2, float x3, float y3);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_Close(nint path);

    /// <summary>Fill mode 0 none, 1 even-odd, 2 nonzero winding; stroke 0 or 1.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPath_SetDrawMode(nint path, int fillMode, int stroke);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFImageObj_SetBitmap(nint pages, int count, nint imageObject, nint bitmap);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static unsafe partial int FPDFImageObj_LoadJpegFileInline(nint pages, int count, nint imageObject, FileAccess* fileAccess);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetMatrix(nint pageObject, in Matrix matrix);

    /// <summary>FPDF_FILEACCESS: the file's length and the function PDFium calls to read a block of it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct FileAccess
    {
        public CULong FileLength;
        public delegate* unmanaged[Cdecl]<nint, CULong, byte*, CULong, int> GetBlock;
        public nint Param;
    }

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_GetStrokeWidth(nint pageObject, out float width);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint FPDFPageObj_NewTextObj(nint document, string font, float size);

    [LibraryImport(Lib)]
    public static partial int FPDFPageObj_GetDashCount(nint pageObject);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPageObj_SetDashArray(nint pageObject, float[] dashArray, nuint dashCount, float phase);

    /// <summary>A text object in a font the document already has.</summary>
    [LibraryImport(Lib)]
    public static partial nint FPDFPageObj_CreateTextObj(nint document, nint font, float size);

    /// <summary>How far a character (by its Unicode value) advances, at <paramref name="size"/>.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFFont_GetGlyphWidth(nint font, uint glyph, float size, out float width);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFText_SetText(nint textObject, string text);

    [LibraryImport(Lib)]
    public static partial void FPDFPageObj_Transform(nint pageObject, double a, double b, double c, double d, double e, double f);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_InsertObject(nint page, nint pageObject);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint FPDFPageObj_AddMark(nint pageObject, string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int FPDFPageObjMark_SetStringParam(nint document, nint pageObject, nint mark, string key, string value);

    [LibraryImport(Lib)]
    public static partial int FPDFPageObj_CountMarks(nint pageObject);

    [LibraryImport(Lib)]
    public static partial nint FPDFText_GetTextObject(nint textPage, int index);

    [LibraryImport(Lib)]
    public static partial int FPDFText_GetCharOrigin(nint textPage, int index, out double x, out double y);

    [LibraryImport(Lib)]
    public static partial int FPDFTextObj_SetTextRenderMode(nint text, int mode);

    [LibraryImport(Lib)]
    public static partial nint FPDFImageObj_GetBitmap(nint imageObject);

    [LibraryImport(Lib)]
    public static partial nint FPDFBitmap_GetBuffer(nint bitmap);

    [LibraryImport(Lib)]
    public static partial int FPDFBitmap_GetWidth(nint bitmap);

    [LibraryImport(Lib)]
    public static partial int FPDFBitmap_GetHeight(nint bitmap);

    [LibraryImport(Lib)]
    public static partial int FPDFBitmap_GetStride(nint bitmap);

    /// <summary>0 unknown, 1 grey, 2 BGR, 3 BGRx, 4 BGRA.</summary>
    [LibraryImport(Lib)]
    public static partial int FPDFBitmap_GetFormat(nint bitmap);

    [LibraryImport(Lib)]
    public static partial int FPDFAnnot_GetRect(nint annot, out RectF rect);

    [LibraryImport(Lib)]
    public static partial nint FPDFPageObj_GetMark(nint pageObject, CULong index);

    /// <summary>The mark's name as UTF-16 with its terminator; the length is in bytes.</summary>
    [LibraryImport(Lib)]
    public static partial int FPDFPageObjMark_GetName(nint mark, nint buffer, CULong length, out CULong written);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int FPDFPageObjMark_GetParamStringValue(nint mark, string key, nint buffer, CULong length, out CULong written);

    [LibraryImport(Lib)]
    public static partial int FPDFPage_InsertObjectAtIndex(nint page, nint pageObject, nuint index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_RemoveObject(nint page, nint pageObject);

    [LibraryImport(Lib)]
    public static partial void FPDFPageObj_Destroy(nint pageObject);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_GenerateContent(nint page);

    /// <summary>FPDF_FILEWRITE: a version number and the function PDFium calls with each block it writes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, nint, CULong, int> WriteBlock;
    }

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static unsafe partial int FPDF_SaveAsCopy(nint document, FileWrite* fileWrite, uint flags);

    public const uint FPDF_INCREMENTAL = 1;

    public const uint FPDF_NO_INCREMENTAL = 2;

    public const uint FPDF_REMOVE_SECURITY = 3;

    [LibraryImport(Lib)]
    public static partial int FPDF_GetSecurityHandlerRevision(nint document);

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF
    {
        public float Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QuadPoints
    {
        public float X1, Y1, X2, Y2, X3, Y3, X4, Y4;
    }

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_TransFormWithClip(nint page, in Matrix matrix, in RectF clip);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_TransformAnnots(nint page, double a, double b, double c, double d, double e, double f);

    [LibraryImport(Lib)]
    public static partial nuint FPDFAnnot_CountAttachmentPoints(nint annot);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFAnnot_GetAttachmentPoints(nint annot, nuint index, out QuadPoints points);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFAnnot_SetAttachmentPoints(nint annot, nuint index, in QuadPoints points);

    [LibraryImport(Lib)]
    public static partial nint FPDF_CreateNewDocument();

    [LibraryImport(Lib)]
    public static partial nint FPDFPage_New(nint document, int pageIndex, double width, double height);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_Delete(nint document, int pageIndex);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDF_MovePages(nint document, int[] pageIndices, CULong length, int destPageIndex);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDF_ImportPagesByIndex(nint dest, nint src, int[] pageIndices, CULong length, int index);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_SetRotation(nint page, int rotate);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_SetMediaBox(nint page, float left, float bottom, float right, float top);

    [LibraryImport(Lib)]
    public static partial void FPDFPage_SetCropBox(nint page, float left, float bottom, float right, float top);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_GetMediaBox(nint page, out float left, out float bottom, out float right, out float top);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int FPDFPage_GetCropBox(nint page, out float left, out float bottom, out float right, out float top);

    public const int FPDF_PAGEOBJ_PATH = 2;
    public const int FPDF_PAGEOBJ_IMAGE = 3;
    public const int FPDF_PAGEOBJ_FORM = 5;
    public const int FPDF_SEGMENT_LINETO = 0;
    public const int FPDF_SEGMENT_BEZIERTO = 1;
    public const int FPDF_SEGMENT_MOVETO = 2;

    /// <summary>FS_MATRIX: x' = a x + c y + e, y' = b x + d y + f.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix
    {
        public float A, B, C, D, E, F;
    }

    // Constants --------------------------------------------------------------------------

    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;

    public const int FPDF_PRINTING = 0x800;

    /// <summary>Windows only: draws a page onto a device context (a printer's).</summary>
    [LibraryImport(Lib)]
    public static partial void FPDF_RenderPage(nint dc, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct DocInfo
    {
        public int Size;
        public nint DocName;
        public nint Output;
        public nint DataType;
        public uint Type;
    }

    [LibraryImport("gdi32.dll")]
    public static partial int StartDocW(nint dc, ref DocInfo info);

    [LibraryImport("gdi32.dll")]
    public static partial int StartPage(nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial int EndPage(nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial int EndDoc(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial int GetDeviceCaps(nint dc, int index);
    public const int FPDF_REVERSE_BYTE_ORDER = 0x10;
    public const int FPDFBitmap_BGRA = 4;
    public const int FPDF_ANNOT_TEXT = 1;
    public const int FPDF_ANNOT_POPUP = 16;
    public const int FPDF_ANNOT_FREETEXT = 3;
    public const int FPDF_ANNOT_LINE = 4;
    public const int FPDF_ANNOT_SQUARE = 5;
    public const int FPDF_ANNOT_CIRCLE = 6;
    public const int FPDF_ANNOT_STAMP = 13;
    public const int FPDF_ANNOT_HIGHLIGHT = 9;
    public const int FPDF_ANNOT_UNDERLINE = 10;
    public const int FPDF_ANNOT_STRIKEOUT = 12;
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

    /// <summary>Draws the page's form widgets, which a plain page render leaves out.</summary>
    [LibraryImport(Lib)]
    public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
}
