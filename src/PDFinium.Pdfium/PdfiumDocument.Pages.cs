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

    /// <summary>
    /// A new paper size in points, as the page is shown (after its turn). With <see cref="Scale"/>
    /// the content and comments are made larger or smaller to fit, centred; without, they keep
    /// their size and the new paper is centred on them.
    /// </summary>
    public sealed record Resize(IReadOnlyList<int> Pages, double Width, double Height, bool Scale) : PageStep
    {
        /// <summary>How a page's content is moved and scaled onto the new paper (identity when not scaling).</summary>
        public ObjectMatrix MatrixFor(PdfRect crop, int quarterTurns)
        {
            if (!Scale)
            {
                return ObjectMatrix.Identity;
            }

            var (w, h) = quarterTurns % 2 == 1 ? (Height, Width) : (Width, Height);
            var k = Math.Min(w / crop.Width, h / crop.Height);
            return ObjectMatrix.Translate(-crop.Left, -crop.Bottom)
                .Then(ObjectMatrix.Scale(k, k))
                .Then(ObjectMatrix.Translate((w - crop.Width * k) / 2, (h - crop.Height * k) / 2));
        }

        /// <summary>The new paper, in the page's own (unturned) space.</summary>
        public PdfRect PaperFor(PdfRect crop, int quarterTurns)
        {
            var (w, h) = quarterTurns % 2 == 1 ? (Height, Width) : (Width, Height);
            if (Scale)
            {
                return new PdfRect(0, 0, w, h);
            }

            var (cx, cy) = ((crop.Left + crop.Right) / 2, (crop.Bottom + crop.Top) / 2);
            return new PdfRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2);
        }
    }

    /// <summary>Hides the edges of the pages: the part shown (crop box) is made smaller by these many points, as the page is shown.</summary>
    public sealed record CropMargins(IReadOnlyList<int> Pages, double Left, double Top, double Right, double Bottom) : PageStep;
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
            case PageStep.Resize z:
                foreach (var p in Valid(z.Pages))
                {
                    WithPage(doc, p, page => ResizePage(page, z));
                }

                break;
            case PageStep.CropMargins c:
                foreach (var p in Valid(c.Pages))
                {
                    WithPage(doc, p, page => CropPage(page, c));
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

    private static void WithPage(nint doc, int index, Action<nint> act)
    {
        var page = Native.FPDF_LoadPage(doc, index);
        if (page == 0)
        {
            return;
        }

        try
        {
            act(page);
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    }

    /// <summary>The part of the page shown: its crop box, else its paper.</summary>
    private static PdfRect Shown(nint page)
    {
        if (Native.FPDFPage_GetCropBox(page, out var l, out var b, out var r, out var t) != 0 && r > l && t > b)
        {
            return new PdfRect(l, b, r, t);
        }

        return Native.FPDFPage_GetMediaBox(page, out l, out b, out r, out t) != 0 && r > l && t > b
            ? new PdfRect(l, b, r, t)
            : new PdfRect(0, 0, 612, 792);
    }

    private static void SetBoxes(nint page, PdfRect paper, PdfRect shown)
    {
        Native.FPDFPage_SetMediaBox(page, (float)paper.Left, (float)paper.Bottom, (float)paper.Right, (float)paper.Top);
        Native.FPDFPage_SetCropBox(page, (float)shown.Left, (float)shown.Bottom, (float)shown.Right, (float)shown.Top);
    }

    private static void ResizePage(nint page, PageStep.Resize z)
    {
        var crop = Shown(page);
        var turns = Native.FPDFPage_GetRotation(page);
        var paper = z.PaperFor(crop, turns);
        var m = z.MatrixFor(crop, turns);
        if (!m.IsIdentity)
        {
            var matrix = new Native.Matrix { A = (float)m.A, B = (float)m.B, C = (float)m.C, D = (float)m.D, E = (float)m.E, F = (float)m.F };
            var clip = new Native.RectF { Left = (float)paper.Left, Top = (float)paper.Top, Right = (float)paper.Right, Bottom = (float)paper.Bottom };
            Native.FPDFPage_TransFormWithClip(page, matrix, clip);

            // Comments and fields keep their places on the content: their boxes, and the marked
            // text's corners, are moved with it. Their appearances are drawn to fit their boxes.
            Native.FPDFPage_TransformAnnots(page, m.A, m.B, m.C, m.D, m.E, m.F);
            for (var i = 0; i < Native.FPDFPage_GetAnnotCount(page); i++)
            {
                var annot = Native.FPDFPage_GetAnnot(page, i);
                if (annot == 0)
                {
                    continue;
                }

                var quads = Native.FPDFAnnot_CountAttachmentPoints(annot);
                for (nuint q = 0; q < quads; q++)
                {
                    if (Native.FPDFAnnot_GetAttachmentPoints(annot, q, out var pts) != 0)
                    {
                        var (x1, y1) = m.Apply(pts.X1, pts.Y1);
                        var (x2, y2) = m.Apply(pts.X2, pts.Y2);
                        var (x3, y3) = m.Apply(pts.X3, pts.Y3);
                        var (x4, y4) = m.Apply(pts.X4, pts.Y4);
                        var moved = new Native.QuadPoints
                        {
                            X1 = (float)x1, Y1 = (float)y1, X2 = (float)x2, Y2 = (float)y2,
                            X3 = (float)x3, Y3 = (float)y3, X4 = (float)x4, Y4 = (float)y4,
                        };
                        Native.FPDFAnnot_SetAttachmentPoints(annot, q, moved);
                    }
                }

                Native.FPDFPage_CloseAnnot(annot);
            }
        }

        SetBoxes(page, paper, paper);
    }

    private static void CropPage(nint page, PageStep.CropMargins c)
    {
        var shown = Shown(page);
        Native.FPDFPage_GetMediaBox(page, out var ml, out var mb, out var mr, out var mt);
        var paper = mr > ml && mt > mb ? new PdfRect(ml, mb, mr, mt) : shown;

        // The margins are as the page is shown: turn them into the page's own sides.
        var (left, top, right, bottom) = (Native.FPDFPage_GetRotation(page) % 4) switch
        {
            1 => (c.Bottom, c.Left, c.Top, c.Right),
            2 => (c.Right, c.Bottom, c.Left, c.Top),
            3 => (c.Top, c.Right, c.Bottom, c.Left),
            _ => (c.Left, c.Top, c.Right, c.Bottom),
        };
        var cropped = new PdfRect(shown.Left + left, shown.Bottom + bottom, shown.Right - right, shown.Top - top);
        if (cropped.Width < 18 || cropped.Height < 18)
        {
            throw new PdfiumException(PdfiumError.Unknown, "Those margins leave too little of the page.");
        }

        SetBoxes(page, paper, cropped);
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
