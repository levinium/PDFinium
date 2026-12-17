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
/// <param name="Advances">How far each of its characters (and a space) advances in its own font at size 1.</param>
public sealed record TextRun(
    int Index, string Text, PdfRect Bounds, double X, double Y, double Size,
    string FontName, int FontFlags, int FontWeight, int ItalicAngle, uint Color, int RenderMode, bool Upright)
{
    public IReadOnlyDictionary<char, double> Advances { get; init; } = new Dictionary<char, double>();

    /// <summary>Turned, not upright: still square and the same size both ways, not mirrored.</summary>
    public bool Turned { get; init; }

    /// <summary>Its baseline's direction, in degrees anticlockwise from the page's x axis.</summary>
    public double Angle { get; init; }

    /// <summary>
    /// Set on the pieces of one piece of text that PDFinium wrote (its words in several looks, or
    /// on several lines): read back, they are edited as one again.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>
    /// On one piece of each piece of text PDFinium wrote: how to make that text again (its words,
    /// looks, paragraphs and box), so it reopens as it was typed. See <see cref="NewText.Source"/>.
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    /// The page's form object (reusable content, a Form XObject) it is drawn inside, by its index
    /// on the page; <see cref="Index"/> is then its index inside that form. Null at the top level.
    /// </summary>
    public int? Container { get; init; }
}

/// <summary>A picture or a drawn path (line, box, fill) at the top level of a page.</summary>
/// <param name="Fill">Its fill colour as 0xRRGGBB, or null when it isn't filled (pictures: null).</param>
/// <param name="Stroke">Its line colour, or null when its outline isn't drawn.</param>
public sealed record ShapeRun(int Index, bool IsPicture, PdfRect Bounds, uint? Fill, uint? Stroke, double StrokeWidth)
{
    /// <summary>How many dashes and gaps its line has: 0 for a solid line.</summary>
    public int Dashes { get; init; }

    /// <summary>The piece of text PDFinium drew it with (an underline, a strikethrough), if any (see <see cref="TextRun.Group"/>).</summary>
    public string? Group { get; init; }
}

/// <summary>What a page draws at its top level, by kind.</summary>
public sealed record PageObjects(IReadOnlyList<TextRun> Text, IReadOnlyList<ShapeRun> Shapes);

/// <summary>An affine matrix: x' = a x + c y + e, y' = b x + d y + f.</summary>
public readonly record struct ObjectMatrix(double A, double B, double C, double D, double E, double F)
{
    public static ObjectMatrix Identity => new(1, 0, 0, 1, 0, 0);

    public static ObjectMatrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>The matrix that maps <paramref name="from"/> onto <paramref name="to"/>.</summary>
    public static ObjectMatrix Fit(PdfRect from, PdfRect to)
    {
        var sx = from.Width > 0.01 ? to.Width / from.Width : 1;
        var sy = from.Height > 0.01 ? to.Height / from.Height : 1;
        return new(sx, 0, 0, sy, to.Left - sx * from.Left, to.Bottom - sy * from.Bottom);
    }

    public bool IsIdentity => this == Identity;

    /// <summary>This matrix, then <paramref name="next"/>.</summary>
    public ObjectMatrix Then(ObjectMatrix next) => new(
        A * next.A + B * next.C, A * next.B + B * next.D,
        C * next.A + D * next.C, C * next.B + D * next.D,
        E * next.A + F * next.C + next.E, E * next.B + F * next.D + next.F);

    public static ObjectMatrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    /// <summary>The matrix that undoes this one.</summary>
    public ObjectMatrix Inverse()
    {
        var det = A * D - B * C;
        if (Math.Abs(det) < 1e-12)
        {
            return Identity;
        }

        return new(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
    }

    /// <summary>Where a point goes.</summary>
    public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    /// <summary>The box round a box once it is transformed.</summary>
    public PdfRect Apply(PdfRect r)
    {
        var corners = new[] { Apply(r.Left, r.Bottom), Apply(r.Right, r.Bottom), Apply(r.Right, r.Top), Apply(r.Left, r.Top) };
        return new PdfRect(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
    }

    /// <summary>A quarter turn anticlockwise, <paramref name="turns"/> times.</summary>
    public static ObjectMatrix Turn(int turns) => (((turns % 4) + 4) % 4) switch
    {
        1 => new(0, 1, -1, 0, 0, 0),
        2 => new(-1, 0, 0, -1, 0, 0),
        3 => new(0, -1, 1, 0, 0, 0),
        _ => Identity,
    };
}

/// <summary>
/// A picture to put on the page: JPEG bytes kept as they are, or pixels as straight (not
/// premultiplied) BGRA. <see cref="Matrix"/> takes the unit square to where it is drawn.
/// </summary>
public sealed record NewPicture(int Width, int Height, byte[]? Jpeg, byte[]? Bgra, ObjectMatrix Matrix)
{
    /// <summary>How solid it is drawn, from 0 (not at all) to 1.</summary>
    public double Opacity { get; init; } = 1;
}

/// <summary>
/// A mark saying new content is not part of the page's own: /Artifact with a /Type (such as
/// Pagination or Background) and a /Subtype (such as Watermark), so it can be found and taken off again.
/// </summary>
public sealed record PageArtifact(string Type, string? Subtype);

/// <summary>
/// A top-level object marked as an /Artifact: its index, its /Type and /Subtype when they are
/// strings (null when not), and which of the page's artifact blocks it is in, counting from 0.
/// </summary>
public sealed record FoundArtifact(int PageIndex, int Index, string? Type, string? Subtype, int Block);

public enum SegmentKind
{
    Move,
    Line,

    /// <summary>A Bézier curve through (X1, Y1) and (X2, Y2) to (X, Y).</summary>
    Curve,
    Close,
}

public readonly record struct PathSegment(SegmentKind Kind, double X, double Y, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0);

/// <summary>A drawn path to put on the page. It starts with a move.</summary>
public sealed record NewPath(IReadOnlyList<PathSegment> Segments, uint? Fill, uint? Stroke, double Width)
{
    /// <summary>Its line as dashes and gaps, in points; empty for a solid line.</summary>
    public IReadOnlyList<double> Dash { get; init; } = [];

    /// <summary>How solid it is drawn, from 0 (not at all) to 1.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>Round line ends and corners, as a pen draws.</summary>
    public bool Round { get; init; }

    /// <summary>Darkens what is under it instead of covering it, as a highlighter does.</summary>
    public bool Multiply { get; init; }

    /// <summary>Drawn with a piece of text (an underline, a strikethrough): marked as part of it (see <see cref="NewText.Group"/>).</summary>
    public string? Group { get; init; }
}

/// <summary>
/// New words drawn in one of the standard PDF fonts, with their baseline starting at (X, Y); or,
/// when <see cref="FontOf"/> is set, in the font of that text object on the page (by its index in
/// the file as it is), which must have every character.
/// </summary>
public sealed record NewText(string Text, string FontName, double Size, double X, double Y, uint Color)
{
    public int? FontOf { get; init; }

    /// <summary>Marks the words as a piece of one piece of text, shared with its other pieces (see <see cref="TextRun.Group"/>).</summary>
    public string? Group { get; init; }

    /// <summary>Kept with the words for PDFinium to read back (see <see cref="TextRun.Source"/>); other readers pass over it.</summary>
    public string? Source { get; init; }

    /// <summary>Its baseline's direction, in degrees anticlockwise, turning about (X, Y).</summary>
    public double Angle { get; init; }

    /// <summary>How solid it is drawn, from 0 (not at all) to 1.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>Not drawn, only there to find, select and copy (the text layer over a scan).</summary>
    public bool Invisible { get; init; }

    /// <summary>How much wider than the font's own letters, so the words cover a given width.</summary>
    public double Stretch { get; init; } = 1;
}

/// <summary>
/// A change to some objects at the top level of a page, by their index in the file as it is:
/// taken away, moved or stretched by a matrix, recoloured, or replaced by new words.
/// </summary>
public sealed record PageObjectEdit(int PageIndex, IReadOnlyList<int> Objects)
{
    /// <summary>The page's form object the objects are inside (their indexes are then inside it); null at the top level.</summary>
    public int? Container { get; init; }

    public bool Remove { get; init; }

    public ObjectMatrix Transform { get; init; } = ObjectMatrix.Identity;

    public uint? Fill { get; init; }

    public uint? Stroke { get; init; }

    public double? StrokeWidth { get; init; }

    /// <summary>Paths: their fill taken away, keeping their outline.</summary>
    public bool NoFill { get; init; }

    /// <summary>Paths: their line as dashes and gaps in points (empty for solid); null leaves it.</summary>
    public IReadOnlyList<double>? Dash { get; init; }

    /// <summary>The objects are taken away and the new content below drawn instead.</summary>
    public bool Replace { get; init; }

    /// <summary>
    /// Where the objects (and any new content) go in the page's drawing order, compared with the
    /// indexes of the page's other objects: 2.5 draws them after object 2 and before object 3.
    /// Null keeps them where they are; new content then takes the place of what it replaces, or
    /// goes in front of everything if it replaces nothing.
    /// </summary>
    public double? Layer { get; init; }

    public IReadOnlyList<NewText> Texts { get; init; } = [];

    public NewPicture? Picture { get; init; }

    public IReadOnlyList<NewPath> Paths { get; init; } = [];

    /// <summary>Marks the new content as a watermark or background, not the page's own.</summary>
    public PageArtifact? Artifact { get; init; }
}

public sealed partial class PdfiumDocument
{
    /// <summary>The text, pictures and paths at the top level of a page, in drawing order.</summary>
    public Task<PageObjects> ReadPageObjectsAsync(int pageIndex, CancellationToken cancel = default) =>
        PdfiumThread.Invoke(() =>
        {
            Check();
            var runs = new List<TextRun>();
            var shapes = new List<ShapeRun>();
            var page = Native.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                return new PageObjects(runs, shapes);
            }

            var textPage = Native.FPDFText_LoadPage(page);
            try
            {
                var count = Native.FPDFPage_CountObjects(page);
                for (var i = 0; i < count; i++)
                {
                    var obj = Native.FPDFPage_GetObject(page, i);
                    switch (Native.FPDFPageObj_GetType(obj))
                    {
                        case Native.FPDF_PAGEOBJ_TEXT when ReadRun(obj, i, textPage) is { } run:
                            runs.Add(run);
                            break;
                        case Native.FPDF_PAGEOBJ_FORM:
                            // Text inside reusable content, placed on the page by the form's matrix.
                            Native.FPDFPageObj_GetMatrix(obj, out var fm);
                            var form = new ObjectMatrix(fm.A, fm.B, fm.C, fm.D, fm.E, fm.F);
                            var inside = Native.FPDFFormObj_CountObjects(obj);
                            for (var j = 0; j < inside; j++)
                            {
                                var inner = Native.FPDFFormObj_GetObject(obj, new CULong((uint)j));
                                if (Native.FPDFPageObj_GetType(inner) == Native.FPDF_PAGEOBJ_TEXT && ReadRun(inner, j, textPage, form) is { } innerRun)
                                {
                                    runs.Add(innerRun with { Container = i });
                                }
                            }

                            break;
                        case Native.FPDF_PAGEOBJ_IMAGE or Native.FPDF_PAGEOBJ_PATH when ReadShape(obj, i) is { } shape:
                            shapes.Add(shape);
                            break;
                    }
                }
            }
            finally
            {
                Native.FPDFText_ClosePage(textPage);
                Native.FPDF_ClosePage(page);
            }

            return new PageObjects(runs, shapes);
        }, cancel);

    private static ShapeRun? ReadShape(nint obj, int index)
    {
        if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0 || r - l < 0.01 && t - b < 0.01)
        {
            return null;
        }

        if (Native.FPDFPageObj_GetType(obj) == Native.FPDF_PAGEOBJ_IMAGE)
        {
            return new ShapeRun(index, true, new PdfRect(l, b, r, t), null, null, 0);
        }

        Native.FPDFPath_GetDrawMode(obj, out var fillMode, out var stroke);
        uint? fill = null, line = null;
        if (fillMode != 0 && Native.FPDFPageObj_GetFillColor(obj, out var fr, out var fg, out var fb, out var fa) != 0 && fa > 0)
        {
            fill = Rgb(fr, fg, fb);
        }

        if (stroke != 0 && Native.FPDFPageObj_GetStrokeColor(obj, out var sr, out var sg, out var sb, out var sa) != 0 && sa > 0)
        {
            line = Rgb(sr, sg, sb);
        }

        if (fill == null && line == null)
        {
            return null; // A clipping path or an invisible one: nothing to see or pick.
        }

        Native.FPDFPageObj_GetStrokeWidth(obj, out var width);
        return new ShapeRun(index, false, new PdfRect(l, b, r, t), fill, line, width) { Dashes = Math.Max(0, Native.FPDFPageObj_GetDashCount(obj)), Group = GroupOf(obj).Group };
    }

    private static uint Rgb(uint r, uint g, uint b) => (Math.Min(r, 255u) << 16) | (Math.Min(g, 255u) << 8) | Math.Min(b, 255u);

    /// <param name="parent">For text inside a form object: the form's matrix, which places it on the page.</param>
    private static TextRun? ReadRun(nint obj, int index, nint textPage, ObjectMatrix? parent = null)
    {
        var text = ObjectText(obj, textPage);
        if (text.Length == 0 || Native.FPDFPageObj_GetBounds(obj, out var l0, out var b0, out var r0, out var t0) == 0)
        {
            return null;
        }

        Native.FPDFPageObj_GetMatrix(obj, out var own);
        var m = new ObjectMatrix(own.A, own.B, own.C, own.D, own.E, own.F).Then(parent ?? ObjectMatrix.Identity);
        var (l, b, r, t) = parent is { } placing && placing.Apply(new PdfRect(l0, b0, r0, t0)) is var placed
            ? (placed.Left, placed.Bottom, placed.Right, placed.Top)
            : (l0, b0, r0, t0);
        Native.FPDFTextObj_GetFontSize(obj, out var size);
        Native.FPDFPageObj_GetFillColor(obj, out var red, out var green, out var blue, out _);
        var font = Native.FPDFTextObj_GetFont(obj);
        Native.FPDFFont_GetItalicAngle(font, out var angle);

        // Upright: no turn or slant, not mirrored. The drawn size is the font size times the
        // matrix's vertical scale.
        var scaleY = Math.Sqrt(m.C * m.C + m.D * m.D);
        var scaleX = Math.Sqrt(m.A * m.A + m.B * m.B);
        var upright = Math.Abs(m.B) < 0.01 * Math.Abs(m.A) && Math.Abs(m.C) < 0.01 * Math.Abs(m.D) && m.A > 0 && m.D > 0;
        var turned = !upright && m.A * m.D - m.B * m.C > 0 && Math.Abs(m.A * m.C + m.B * m.D) < 0.01 * scaleX * scaleY
            && Math.Abs(scaleX - scaleY) < 0.02 * scaleY;
        var advances = new Dictionary<char, double>();
        foreach (var c in text.Append(' ').Distinct())
        {
            if (font != 0 && Native.FPDFFont_GetGlyphWidth(font, c, 1, out var width) != 0 && width > 0 && width < 10)
            {
                advances[c] = width;
            }
        }

        var marks = GroupOf(obj);
        return new TextRun(
            index, text, new PdfRect(l, b, r, t), m.E, m.F, size * scaleY,
            FontName(font), Native.FPDFFont_GetFlags(font), Native.FPDFFont_GetWeight(font), angle,
            Rgb(red, green, blue),
            Native.FPDFTextObj_GetTextRenderMode(obj), upright)
        { Advances = advances, Turned = turned, Angle = turned ? Math.Atan2(m.B, m.A) * 180 / Math.PI : 0, Group = marks.Group, Source = marks.Source };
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
    public Task ReloadAsync(byte[] bytes, IReadOnlyList<PageObjectEdit> edits) =>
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

            Apply(doc, edits);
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
    public static Task<byte[]> SaveWithEditsAsync(byte[] bytes, IReadOnlyList<PageObjectEdit> edits) =>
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

                Apply(doc, edits);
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

    private static void Apply(nint doc, IReadOnlyList<PageObjectEdit> edits)
    {
        foreach (var onPage in edits.GroupBy(r => r.PageIndex))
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
                nint ObjectAt(int i) => i >= 0 && i < count ? Native.FPDFPage_GetObject(page, i) : 0;
                var indexOf = new Dictionary<nint, int>();
                for (var i = 0; i < count; i++)
                {
                    indexOf[Native.FPDFPage_GetObject(page, i)] = i;
                }

                // Objects inside a form object: by their index in it, placed on the page by its matrix.
                nint FormAt(int? container) => container is { } c && ObjectAt(c) is var f && f != 0 && Native.FPDFPageObj_GetType(f) == Native.FPDF_PAGEOBJ_FORM ? f : 0;
                nint Resolve(int? container, int i)
                {
                    if (container == null)
                    {
                        return ObjectAt(i);
                    }

                    var form = FormAt(container);
                    return form != 0 && i >= 0 && i < Native.FPDFFormObj_CountObjects(form) ? Native.FPDFFormObj_GetObject(form, new CULong((uint)i)) : 0;
                }

                var old = new List<nint>();
                var dropped = new List<nint>();
                var changed = new List<(nint Obj, PageObjectEdit Edit)>();
                var place = new List<(nint Obj, double Key)>();
                var front = count;
                foreach (var edit in onPage)
                {
                    var objects = edit.Objects.Select(i => Resolve(edit.Container, i)).Where(o => o != 0).ToList();
                    if ((edit.Remove || edit.Replace) && edit.Container != null)
                    {
                        dropped.AddRange(objects);
                    }
                    else if (edit.Remove || edit.Replace)
                    {
                        old.AddRange(objects);
                    }
                    else
                    {
                        changed.AddRange(objects.Select(o => (o, edit)));
                        if (edit.Layer is { } layer)
                        {
                            place.AddRange(objects.Select(o => (o, layer)));
                        }
                    }
                }

                // New content goes where it was asked to, else where what it replaces was, else in front.
                // A form object whose content changes is unpacked: PDFium can't write a form's
                // content again, so its objects come out onto the page, placed by its matrix,
                // where it was in the drawing order, and it goes. Other uses of the form keep it.
                const double Inside = 1e-6;
                foreach (var container in onPage.Select(e => e.Container).OfType<int>().Distinct())
                {
                    var form = FormAt(container);
                    if (form == 0 || Native.FPDFPageObj_GetMatrix(form, out var fm) == 0)
                    {
                        continue;
                    }

                    var inner = Enumerable.Range(0, Native.FPDFFormObj_CountObjects(form))
                        .Select(j => Native.FPDFFormObj_GetObject(form, new CULong((uint)j))).ToList();
                    for (var j = 0; j < inner.Count; j++)
                    {
                        if (Native.FPDFFormObj_RemoveObject(form, inner[j]) == 0)
                        {
                            continue;
                        }

                        Native.FPDFPageObj_Transform(inner[j], fm.A, fm.B, fm.C, fm.D, fm.E, fm.F);
                        if (!dropped.Contains(inner[j]))
                        {
                            place.Add((inner[j], container + j * Inside));
                        }
                    }

                    old.Add(form);
                }

                double KeyOf(PageObjectEdit e) =>
                    e.Layer ?? (e.Container is { } c ? c + (e.Objects.Count > 0 ? e.Objects.Min() : 0) * Inside : e.Objects.Count > 0 ? e.Objects.Min() : front++);

                foreach (var (obj, edit) in changed)
                {
                    var m = edit.Transform;
                    if (!m.IsIdentity)
                    {
                        Native.FPDFPageObj_Transform(obj, m.A, m.B, m.C, m.D, m.E, m.F);
                    }

                    if (edit.Fill is { } fill)
                    {
                        Native.FPDFPageObj_SetFillColor(obj, (fill >> 16) & 0xFF, (fill >> 8) & 0xFF, fill & 0xFF, 255);
                    }

                    if (edit.Stroke is { } stroke)
                    {
                        Native.FPDFPageObj_SetStrokeColor(obj, (stroke >> 16) & 0xFF, (stroke >> 8) & 0xFF, stroke & 0xFF, 255);
                    }

                    if (edit.StrokeWidth is { } width)
                    {
                        Native.FPDFPageObj_SetStrokeWidth(obj, (float)width);
                    }

                    if (edit.NoFill && Native.FPDFPath_GetDrawMode(obj, out _, out var stroked) != 0)
                    {
                        Native.FPDFPath_SetDrawMode(obj, 0, stroked);
                    }

                    if (edit.Dash is { } dash)
                    {
                        SetDash(obj, dash);
                    }
                }

                foreach (var edit in onPage.Where(e => !e.Remove && (e.Picture != null || e.Paths.Count > 0 || e.Texts.Count > 0)))
                {
                    var key = KeyOf(edit);
                    if (edit.Picture is { } picture && NewImage(doc, picture) is var image && image != 0)
                    {
                        MarkArtifact(doc, image, edit.Artifact);
                        place.Add((image, key));
                    }

                    foreach (var path in edit.Paths)
                    {
                        if (NewPathObject(path) is var drawn && drawn != 0)
                        {
                            MarkArtifact(doc, drawn, edit.Artifact);
                            MarkGroup(doc, drawn, path.Group, null);
                            place.Add((drawn, key));
                        }
                    }

                    foreach (var r in edit.Texts.Where(t => t.Text.Length > 0))
                    {
                        // The words' own font when they keep it; it stays alive while a text object uses it.
                        var own = r.FontOf is { } source && Resolve(edit.Container, source) is var from && from != 0 ? Native.FPDFTextObj_GetFont(from) : 0;
                        var text = own != 0 ? Native.FPDFPageObj_CreateTextObj(doc, own, (float)r.Size) : 0;
                        if (text == 0)
                        {
                            text = Native.FPDFPageObj_NewTextObj(doc, r.FontName, (float)r.Size);
                        }

                        if (text == 0)
                        {
                            continue;
                        }

                        Native.FPDFText_SetText(text, r.Text);
                        Native.FPDFPageObj_SetFillColor(text, (r.Color >> 16) & 0xFF, (r.Color >> 8) & 0xFF, r.Color & 0xFF, Alpha(r.Opacity));
                        MarkArtifact(doc, text, edit.Artifact);
                        MarkGroup(doc, text, r.Group, r.Source);
                        if (r.Invisible)
                        {
                            Native.FPDFTextObj_SetTextRenderMode(text, 3);
                        }

                        var (cos, sin) = (Math.Cos(r.Angle * Math.PI / 180), Math.Sin(r.Angle * Math.PI / 180));
                        var stretch = r.Stretch is > 0.05 and < 20 ? r.Stretch : 1;
                        Native.FPDFPageObj_Transform(text, cos * stretch, sin * stretch, -sin, cos, r.X, r.Y);
                        place.Add((text, key));
                    }
                }

                foreach (var obj in old.Distinct())
                {
                    if (Native.FPDFPage_RemoveObject(page, obj) != 0)
                    {
                        Native.FPDFPageObj_Destroy(obj);
                    }
                }

                foreach (var obj in dropped.Distinct())
                {
                    Native.FPDFPageObj_Destroy(obj);
                }

                // Objects moving in the order come off the page, then everything to place goes in
                // by key: after every object keyed at or below it, so equal keys keep their order.
                var moving = place.Where(p => indexOf.ContainsKey(p.Obj)).Select(p => p.Obj).ToHashSet();
                foreach (var obj in moving)
                {
                    Native.FPDFPage_RemoveObject(page, obj);
                }

                var keys = new List<double>();
                for (var i = 0; i < Native.FPDFPage_CountObjects(page); i++)
                {
                    keys.Add(indexOf.TryGetValue(Native.FPDFPage_GetObject(page, i), out var index) ? index : double.MaxValue);
                }

                foreach (var (obj, key) in place.Select((p, order) => (p, order)).OrderBy(x => x.p.Key).ThenBy(x => x.order).Select(x => x.p))
                {
                    var at = keys.FindLastIndex(k => k <= key) + 1;
                    if (Native.FPDFPage_InsertObjectAtIndex(page, obj, (nuint)at) != 0)
                    {
                        keys.Insert(at, key);
                    }
                    else
                    {
                        Native.FPDFPage_InsertObject(page, obj);
                        keys.Add(double.MaxValue);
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

    private static unsafe nint NewImage(nint doc, NewPicture picture)
    {
        var image = Native.FPDFPageObj_NewImageObj(doc);
        if (image == 0)
        {
            return 0;
        }

        var loaded = 0;
        if (picture.Jpeg is { } jpeg)
        {
            _reading = jpeg;
            try
            {
                var access = new Native.FileAccess { FileLength = new CULong((uint)jpeg.Length), GetBlock = &ReadBlock };
                loaded = Native.FPDFImageObj_LoadJpegFileInline(0, 0, image, &access);
            }
            finally
            {
                _reading = null;
            }
        }
        else if (picture.Bgra is { } pixels)
        {
            fixed (byte* p = pixels)
            {
                var bitmap = Native.FPDFBitmap_CreateEx(picture.Width, picture.Height, Native.FPDFBitmap_BGRA, (nint)p, picture.Width * 4);
                try
                {
                    loaded = Native.FPDFImageObj_SetBitmap(0, 0, image, bitmap);
                }
                finally
                {
                    Native.FPDFBitmap_Destroy(bitmap);
                }
            }
        }

        if (loaded == 0)
        {
            Native.FPDFPageObj_Destroy(image);
            return 0;
        }

        if (picture.Opacity < 1)
        {
            Native.FPDFPageObj_SetFillColor(image, 0, 0, 0, Alpha(picture.Opacity));
        }

        // An image draws into the unit square; the matrix takes it to its place.
        var m = picture.Matrix;
        Native.FPDFPageObj_SetMatrix(image, new Native.Matrix { A = (float)m.A, B = (float)m.B, C = (float)m.C, D = (float)m.D, E = (float)m.E, F = (float)m.F });
        return image;
    }

    private static nint NewPathObject(NewPath shape)
    {
        if (shape.Segments.Count < 2 || shape.Segments[0].Kind != SegmentKind.Move)
        {
            return 0;
        }

        var path = Native.FPDFPageObj_CreateNewPath((float)shape.Segments[0].X, (float)shape.Segments[0].Y);
        if (path == 0)
        {
            return 0;
        }

        foreach (var s in shape.Segments.Skip(1))
        {
            _ = s.Kind switch
            {
                SegmentKind.Move => Native.FPDFPath_MoveTo(path, (float)s.X, (float)s.Y),
                SegmentKind.Line => Native.FPDFPath_LineTo(path, (float)s.X, (float)s.Y),
                SegmentKind.Curve => Native.FPDFPath_BezierTo(path, (float)s.X1, (float)s.Y1, (float)s.X2, (float)s.Y2, (float)s.X, (float)s.Y),
                _ => Native.FPDFPath_Close(path),
            };
        }

        Native.FPDFPath_SetDrawMode(path, shape.Fill != null ? 2 : 0, shape.Stroke != null ? 1 : 0);
        if (shape.Fill is { } fill)
        {
            Native.FPDFPageObj_SetFillColor(path, (fill >> 16) & 0xFF, (fill >> 8) & 0xFF, fill & 0xFF, Alpha(shape.Opacity));
        }

        if (shape.Stroke is { } stroke)
        {
            Native.FPDFPageObj_SetStrokeColor(path, (stroke >> 16) & 0xFF, (stroke >> 8) & 0xFF, stroke & 0xFF, Alpha(shape.Opacity));
            Native.FPDFPageObj_SetStrokeWidth(path, (float)shape.Width);
            if (shape.Dash.Count > 0)
            {
                SetDash(path, shape.Dash);
            }

            if (shape.Round)
            {
                Native.FPDFPageObj_SetLineCap(path, 1);
                Native.FPDFPageObj_SetLineJoin(path, 1);
            }
        }

        if (shape.Multiply)
        {
            Native.FPDFPageObj_SetBlendMode(path, "Multiply");
        }

        return path;
    }

    private static uint Alpha(double opacity) => (uint)Math.Round(Math.Clamp(opacity, 0, 1) * 255);

    /// <summary>The mark PDFinium puts on the pieces of one piece of text; other readers pass over it.</summary>
    private const string GroupMark = "PDFinium";

    private static void MarkGroup(nint doc, nint obj, string? group, string? source)
    {
        if (group != null && Native.FPDFPageObj_AddMark(obj, GroupMark) is var mark && mark != 0)
        {
            Native.FPDFPageObjMark_SetStringParam(doc, obj, mark, "Item", group);
            if (source != null)
            {
                Native.FPDFPageObjMark_SetStringParam(doc, obj, mark, "Src", source);
            }
        }
    }

    /// <summary>The piece of text an object is a piece of, if PDFinium wrote it as one, and how to make that text again.</summary>
    private static (string? Group, string? Source) GroupOf(nint obj)
    {
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            for (var m = 0; m < Native.FPDFPageObj_CountMarks(obj); m++)
            {
                var mark = Native.FPDFPageObj_GetMark(obj, new CULong((uint)m));
                if (mark == 0 || Native.FPDFPageObjMark_GetName(mark, buffer, new CULong(256), out var nameLength) == 0
                    || nameLength.Value is < 2 or > 256 || Marshal.PtrToStringUni(buffer, (int)(nameLength.Value / 2) - 1) != GroupMark)
                {
                    continue;
                }

                var group = Native.FPDFPageObjMark_GetParamStringValue(mark, "Item", buffer, new CULong(256), out var length) != 0 && length.Value is >= 2 and <= 256
                    ? Marshal.PtrToStringUni(buffer, (int)(length.Value / 2) - 1)
                    : null;
                return (group, group == null ? null : LongParam(mark, "Src"));
            }

            return (null, null);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>A mark's string value of any length, or null.</summary>
    private static string? LongParam(nint mark, string key)
    {
        if (Native.FPDFPageObjMark_GetParamStringValue(mark, key, 0, new CULong(0), out var needed) == 0 || needed.Value < 2 || needed.Value > 4_000_000)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)needed.Value);
        try
        {
            return Native.FPDFPageObjMark_GetParamStringValue(mark, key, buffer, needed, out var length) != 0 && length.Value >= 2
                ? Marshal.PtrToStringUni(buffer, (int)(length.Value / 2) - 1)
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void MarkArtifact(nint doc, nint obj, PageArtifact? artifact)
    {
        if (artifact == null || Native.FPDFPageObj_AddMark(obj, "Artifact") is var mark && mark == 0)
        {
            return;
        }

        Native.FPDFPageObjMark_SetStringParam(doc, obj, mark, "Type", artifact.Type);
        if (artifact.Subtype != null)
        {
            Native.FPDFPageObjMark_SetStringParam(doc, obj, mark, "Subtype", artifact.Subtype);
        }
    }

    /// <summary>The objects at the top level of every page of <paramref name="bytes"/> that are marked as an /Artifact.</summary>
    public static Task<List<FoundArtifact>> FindArtifactsAsync(byte[] bytes) =>
        PdfiumThread.Invoke(() =>
        {
            var found = new List<FoundArtifact>();
            var buffer = (nint)0;
            unsafe
            {
                buffer = (nint)NativeMemory.Alloc((nuint)Math.Max(1, bytes.Length));
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
            }

            var doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, null);
            try
            {
                for (var p = 0; doc != 0 && p < Native.FPDF_GetPageCount(doc); p++)
                {
                    var page = Native.FPDF_LoadPage(doc, p);
                    if (page == 0)
                    {
                        continue;
                    }

                    try
                    {
                        // Objects in one marked block share the mark.
                        var blocks = new Dictionary<nint, int>();
                        for (var i = 0; i < Native.FPDFPage_CountObjects(page); i++)
                        {
                            if (ArtifactOf(Native.FPDFPage_GetObject(page, i)) is var (mark, a) && mark != 0)
                            {
                                if (!blocks.TryGetValue(mark, out var block))
                                {
                                    blocks[mark] = block = blocks.Count;
                                }

                                found.Add(new FoundArtifact(p, i, a!.Type, a.Subtype, block));
                            }
                        }
                    }
                    finally
                    {
                        Native.FPDF_ClosePage(page);
                    }
                }
            }
            finally
            {
                if (doc != 0)
                {
                    Native.FPDF_CloseDocument(doc);
                }

                unsafe { NativeMemory.Free((void*)buffer); }
            }

            return found;
        });

    /// <summary>An object's /Artifact mark, if it has one.</summary>
    private static (nint Mark, PageArtifact? Artifact) ArtifactOf(nint obj)
    {
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            return ArtifactOf(obj, buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static (nint Mark, PageArtifact? Artifact) ArtifactOf(nint obj, nint text)
    {
        string? Read(Func<nint, CULong, (bool Ok, ulong Length)> get)
        {
            var (ok, length) = get(text, new CULong(256));
            return ok && length is >= 2 and <= 256 ? Marshal.PtrToStringUni(text, (int)(length / 2) - 1) : null;
        }

        for (var m = 0; m < Native.FPDFPageObj_CountMarks(obj); m++)
        {
            var mark = Native.FPDFPageObj_GetMark(obj, new CULong((uint)m));
            if (mark == 0 || Read((b, n) => (Native.FPDFPageObjMark_GetName(mark, b, n, out var l) != 0, l.Value)) != "Artifact")
            {
                continue;
            }

            var type = Read((b, n) => (Native.FPDFPageObjMark_GetParamStringValue(mark, "Type", b, n, out var l) != 0, l.Value));
            var subtype = Read((b, n) => (Native.FPDFPageObjMark_GetParamStringValue(mark, "Subtype", b, n, out var l) != 0, l.Value));
            return (mark, new PageArtifact(type!, subtype));
        }

        return (0, null);
    }

    private static void SetDash(nint obj, IReadOnlyList<double> dash)
    {
        var array = dash.Select(d => (float)d).ToArray();
        Native.FPDFPageObj_SetDashArray(obj, array, (nuint)array.Length, 0);
    }

    [ThreadStatic]
    private static byte[]? _reading;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe int ReadBlock(nint param, CULong position, byte* buffer, CULong size)
    {
        var data = _reading;
        var (start, count) = ((long)position.Value, (long)size.Value);
        if (data == null || start < 0 || start + count > data.Length)
        {
            return 0;
        }

        new ReadOnlySpan<byte>(data, (int)start, (int)count).CopyTo(new Span<byte>(buffer, (int)count));
        return 1;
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
