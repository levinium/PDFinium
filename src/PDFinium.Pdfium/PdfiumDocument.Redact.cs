using System.Runtime.InteropServices;

namespace PDFinium.Pdfium;

/// <summary>An area of a page to redact, in PDF user space.</summary>
public readonly record struct RedactArea(int PageIndex, PdfRect Area);

public sealed partial class PdfiumDocument
{
    /// <summary>
    /// The file with everything under <paramref name="areas"/> taken out, written whole (not as an
    /// update, so the old content isn't kept after it): letters under an area are dropped and the
    /// rest of their words written again in their own font; picture pixels under it are painted
    /// black; drawings wholly inside it and annotations touching it are removed; and each area is
    /// covered with a black box. Content inside a form object under an area is moved out onto the
    /// page first, since PDFium can't write a form's content again.
    /// </summary>
    public static Task<byte[]> RedactAsync(byte[] bytes, IReadOnlyList<RedactArea> areas) =>
        PdfiumThread.Invoke(() =>
        {
            using var doc = Loaded.From(bytes, null, "PDFinium couldn't reopen this file to redact it.");
            foreach (var onPage in areas.GroupBy(a => a.PageIndex))
            {
                var page = Native.FPDF_LoadPage(doc.Doc, onPage.Key);
                if (page == 0)
                {
                    continue;
                }

                try
                {
                    var boxes = onPage.Select(a => Normal(a.Area)).Where(a => a.Width > 0.01 && a.Height > 0.01).ToList();
                    RedactPage(doc.Doc, page, boxes);
                    Native.FPDFPage_GenerateContent(page);
                }
                finally
                {
                    Native.FPDF_ClosePage(page);
                }
            }

            return Save(doc.Doc, Native.FPDF_NO_INCREMENTAL);
        });

    private static PdfRect Normal(PdfRect r) => new(Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top));

    private static bool Overlaps(PdfRect a, PdfRect b) => a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    private static bool Inside(PdfRect inner, PdfRect outer) =>
        inner.Left >= outer.Left - 0.5 && inner.Right <= outer.Right + 0.5 && inner.Bottom >= outer.Bottom - 0.5 && inner.Top <= outer.Top + 0.5;

    private static PdfRect? BoundsOf(nint obj) =>
        Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) != 0 ? new PdfRect(l, b, r, t) : null;

    private static void RedactPage(nint doc, nint page, List<PdfRect> boxes)
    {
        bool Touches(PdfRect r) => boxes.Any(b => Overlaps(r, b));

        // Form objects under an area come apart onto the page, nested ones too.
        for (var pass = 0; pass < 16; pass++)
        {
            var unpacked = false;
            for (var i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
            {
                var obj = Native.FPDFPage_GetObject(page, i);
                if (Native.FPDFPageObj_GetType(obj) == Native.FPDF_PAGEOBJ_FORM && BoundsOf(obj) is { } fb && Touches(fb))
                {
                    Unpack(page, obj, i);
                    unpacked = true;
                }
            }

            if (!unpacked)
            {
                break;
            }
        }

        var read = RedactText(doc, page, boxes);

        for (var i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
        {
            var obj = Native.FPDFPage_GetObject(page, i);
            var type = Native.FPDFPageObj_GetType(obj);
            if (BoundsOf(obj) is not { } bounds || !Touches(bounds))
            {
                continue;
            }

            if (type == Native.FPDF_PAGEOBJ_TEXT)
            {
                if (read.Contains(obj))
                {
                    continue; // Its letters were checked one by one.
                }
            }
            else if (type == Native.FPDF_PAGEOBJ_IMAGE && !boxes.Any(b => Inside(bounds, b)))
            {
                if (BlackOut(obj, boxes))
                {
                    continue;
                }
            }
            else if (type != Native.FPDF_PAGEOBJ_IMAGE && !boxes.Any(b => Inside(bounds, b)))
            {
                continue; // A drawing reaching past the area: the black box covers its part.
            }

            if (Native.FPDFPage_RemoveObject(page, obj) != 0)
            {
                Native.FPDFPageObj_Destroy(obj);
            }
        }

        // Annotations (comments, links, fields) touching an area go.
        for (var i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
        {
            var annot = Native.FPDFPage_GetAnnot(page, i);
            if (annot == 0)
            {
                continue;
            }

            var touches = Native.FPDFAnnot_GetRect(annot, out var rect) != 0 && Touches(Normal(new PdfRect(rect.Left, rect.Bottom, rect.Right, rect.Top)));
            Native.FPDFPage_CloseAnnot(annot);
            if (touches)
            {
                Native.FPDFPage_RemoveAnnot(page, i);
            }
        }

        foreach (var b in boxes)
        {
            var box = NewPathObject(new NewPath([
                new PathSegment(SegmentKind.Move, b.Left, b.Bottom), new PathSegment(SegmentKind.Line, b.Right, b.Bottom),
                new PathSegment(SegmentKind.Line, b.Right, b.Top), new PathSegment(SegmentKind.Line, b.Left, b.Top),
                new PathSegment(SegmentKind.Close, 0, 0)], 0x000000, null, 0));
            if (box != 0)
            {
                Native.FPDFPage_InsertObject(page, box);
            }
        }
    }

    /// <summary>Moves a form object's content onto the page in its place, placed by its matrix, and removes it.</summary>
    private static void Unpack(nint page, nint form, int at)
    {
        Native.FPDFPageObj_GetMatrix(form, out var fm);
        var inner = Enumerable.Range(0, Native.FPDFFormObj_CountObjects(form))
            .Select(j => Native.FPDFFormObj_GetObject(form, new CULong((uint)j))).ToList();
        var placed = 0;
        foreach (var obj in inner)
        {
            if (Native.FPDFFormObj_RemoveObject(form, obj) == 0)
            {
                continue;
            }

            Native.FPDFPageObj_Transform(obj, fm.A, fm.B, fm.C, fm.D, fm.E, fm.F);
            if (Native.FPDFPage_InsertObjectAtIndex(page, obj, (nuint)(at + placed)) == 0)
            {
                Native.FPDFPage_InsertObject(page, obj);
            }

            placed++;
        }

        if (Native.FPDFPage_RemoveObject(page, form) != 0)
        {
            Native.FPDFPageObj_Destroy(form);
        }
    }

    private sealed record Letter(int Code, double X, double Y, bool Covered);

    /// <summary>
    /// Text objects with letters under an area: the letters go, and the other words of the object
    /// are written again as new objects in its font, each starting where it started before.
    /// </summary>
    /// <returns>The text objects whose letters were read and kept; others touching an area are removed whole.</returns>
    private static HashSet<nint> RedactText(nint doc, nint page, List<PdfRect> boxes)
    {
        var kept = new HashSet<nint>();
        var textPage = Native.FPDFText_LoadPage(page);
        if (textPage == 0)
        {
            return kept;
        }

        var letters = new Dictionary<nint, List<Letter>>();
        var order = new List<nint>();
        try
        {
            for (var i = 0; i < Native.FPDFText_CountChars(textPage); i++)
            {
                var obj = Native.FPDFText_GetTextObject(textPage, i);
                if (obj == 0 || Native.FPDFText_IsGenerated(textPage, i) == 1 || Native.FPDFText_GetCharBox(textPage, i, out var l, out var r, out var b, out var t) == 0)
                {
                    continue;
                }

                Native.FPDFText_GetCharOrigin(textPage, i, out var x, out var y);
                var box = new PdfRect(l, b, r, t);
                if (!letters.TryGetValue(obj, out var list))
                {
                    letters[obj] = list = [];
                    order.Add(obj);
                }

                list.Add(new Letter((int)Native.FPDFText_GetUnicode(textPage, i), x, y, Covered(box, boxes)));
            }
        }
        finally
        {
            Native.FPDFText_ClosePage(textPage);
        }

        foreach (var obj in order)
        {
            var list = letters[obj];
            if (!list.Any(c => c.Covered))
            {
                kept.Add(obj);
                continue;
            }

            var at = IndexOf(page, obj);
            if (at < 0)
            {
                continue;
            }

            var font = Native.FPDFTextObj_GetFont(obj);
            Native.FPDFTextObj_GetFontSize(obj, out var size);
            Native.FPDFPageObj_GetMatrix(obj, out var m);
            Native.FPDFPageObj_GetFillColor(obj, out var fr, out var fg, out var fb, out var fa);
            Native.FPDFPageObj_GetStrokeColor(obj, out var sr, out var sg, out var sb, out var sa);
            Native.FPDFPageObj_GetStrokeWidth(obj, out var strokeWidth);
            var mode = Native.FPDFTextObj_GetTextRenderMode(obj);

            // Words: runs of kept letters, broken at spaces and at covered letters.
            var words = new List<List<Letter>>();
            List<Letter>? word = null;
            foreach (var c in list)
            {
                if (c.Covered || c.Code is 0 or ' ' or 0xFFFE or 0xFFFF)
                {
                    word = null;
                    continue;
                }

                if (word == null)
                {
                    words.Add(word = []);
                }

                word.Add(c);
            }

            var placed = 0;
            foreach (var w in words)
            {
                var piece = font != 0 ? Native.FPDFPageObj_CreateTextObj(doc, font, size) : 0;
                if (piece == 0)
                {
                    continue;
                }

                Native.FPDFText_SetText(piece, Letters(w));
                Native.FPDFPageObj_SetMatrix(piece, new Native.Matrix { A = m.A, B = m.B, C = m.C, D = m.D, E = (float)w[0].X, F = (float)w[0].Y });
                Native.FPDFPageObj_SetFillColor(piece, fr, fg, fb, fa);
                Native.FPDFPageObj_SetStrokeColor(piece, sr, sg, sb, sa);
                Native.FPDFPageObj_SetStrokeWidth(piece, strokeWidth);
                if (mode >= 0)
                {
                    Native.FPDFTextObj_SetTextRenderMode(piece, mode);
                }

                if (Native.FPDFPage_InsertObjectAtIndex(page, piece, (nuint)(at + 1 + placed)) == 0)
                {
                    Native.FPDFPage_InsertObject(page, piece);
                }

                placed++;
            }

            if (Native.FPDFPage_RemoveObject(page, obj) != 0)
            {
                Native.FPDFPageObj_Destroy(obj);
            }
        }

        return kept;
    }

    private static string Letters(IEnumerable<Letter> word) =>
        string.Concat(word.Select(c => c.Code is > 0 and <= 0x10FFFF and (< 0xD800 or > 0xDFFF) ? char.ConvertFromUtf32(c.Code) : "?"));

    /// <summary>A letter is covered when an area holds its middle or a fifth or more of it.</summary>
    private static bool Covered(PdfRect letter, List<PdfRect> boxes)
    {
        var (cx, cy) = ((letter.Left + letter.Right) / 2, (letter.Bottom + letter.Top) / 2);
        var area = Math.Max(1e-6, letter.Width * letter.Height);
        return boxes.Any(b =>
            (cx >= b.Left && cx <= b.Right && cy >= b.Bottom && cy <= b.Top)
            || Math.Max(0, Math.Min(letter.Right, b.Right) - Math.Max(letter.Left, b.Left)) * Math.Max(0, Math.Min(letter.Top, b.Top) - Math.Max(letter.Bottom, b.Bottom)) >= area / 5);
    }

    private static int IndexOf(nint page, nint obj)
    {
        for (var i = 0; i < Native.FPDFPage_CountObjects(page); i++)
        {
            if (Native.FPDFPage_GetObject(page, i) == obj)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Paints the picture's pixels under the areas black and puts the changed picture back. False
    /// when its pixels can't be read: the caller then removes the picture.
    /// </summary>
    private static unsafe bool BlackOut(nint image, List<PdfRect> boxes)
    {
        var source = Native.FPDFImageObj_GetBitmap(image);
        if (source == 0)
        {
            return false;
        }

        try
        {
            var (w, h, stride, format) = (Native.FPDFBitmap_GetWidth(source), Native.FPDFBitmap_GetHeight(source), Native.FPDFBitmap_GetStride(source), Native.FPDFBitmap_GetFormat(source));
            var from = (byte*)Native.FPDFBitmap_GetBuffer(source);
            if (w <= 0 || h <= 0 || from == null || format is < 1 or > 4 || Native.FPDFPageObj_GetMatrix(image, out var m) == 0)
            {
                return false;
            }

            var bgra = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                var row = from + (long)y * stride;
                for (var x = 0; x < w; x++)
                {
                    var o = (y * w + x) * 4;
                    switch (format)
                    {
                        case 1:
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (row[x], row[x], row[x], 255);
                            break;
                        case 2:
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (row[x * 3], row[x * 3 + 1], row[x * 3 + 2], 255);
                            break;
                        case 3:
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], 255);
                            break;
                        default:
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]);
                            break;
                    }
                }
            }

            // A pixel's middle, from the unit square the matrix places on the page (row 0 at the top).
            var place = new ObjectMatrix(m.A, m.B, m.C, m.D, m.E, m.F);
            var back = place.Inverse();
            foreach (var b in boxes)
            {
                var corners = new[] { (b.Left, b.Bottom), (b.Right, b.Bottom), (b.Left, b.Top), (b.Right, b.Top) }
                    .Select(p => (U: back.A * p.Item1 + back.C * p.Item2 + back.E, V: back.B * p.Item1 + back.D * p.Item2 + back.F)).ToList();
                var x0 = Math.Clamp((int)Math.Floor(corners.Min(c => c.U) * w) - 1, 0, w);
                var x1 = Math.Clamp((int)Math.Ceiling(corners.Max(c => c.U) * w) + 1, 0, w);
                var y0 = Math.Clamp((int)Math.Floor((1 - corners.Max(c => c.V)) * h) - 1, 0, h);
                var y1 = Math.Clamp((int)Math.Ceiling((1 - corners.Min(c => c.V)) * h) + 1, 0, h);
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        // Any part of the pixel in the area: its four corners and middle are tried.
                        var hit = false;
                        foreach (var (du, dv) in new[] { (0.5, 0.5), (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
                        {
                            var (u, v) = ((x + du) / w, 1 - (y + dv) / h);
                            var (px, py) = (place.A * u + place.C * v + place.E, place.B * u + place.D * v + place.F);
                            if (px > b.Left && px < b.Right && py > b.Bottom && py < b.Top)
                            {
                                hit = true;
                                break;
                            }
                        }

                        if (hit)
                        {
                            var o = (y * w + x) * 4;
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (0, 0, 0, 255);
                        }
                    }
                }
            }

            fixed (byte* p = bgra)
            {
                var bitmap = Native.FPDFBitmap_CreateEx(w, h, Native.FPDFBitmap_BGRA, (nint)p, w * 4);
                try
                {
                    return Native.FPDFImageObj_SetBitmap(0, 0, image, bitmap) != 0;
                }
                finally
                {
                    Native.FPDFBitmap_Destroy(bitmap);
                }
            }
        }
        finally
        {
            Native.FPDFBitmap_Destroy(source);
        }
    }
}
