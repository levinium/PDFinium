using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// Words or a picture across the middle of pages, such as DRAFT or CONFIDENTIAL: turned, see-through,
/// in front of the page's content or behind it.
/// </summary>
public sealed record Watermark
{
    /// <summary>The words; ignored when there is a picture.</summary>
    public string Text { get; init; } = "CONFIDENTIAL";

    public ImageData? Picture { get; init; }

    public TextStyle Style { get; init; } = new(FieldFont.Helvetica, 72, true, false, 0xC00000);

    /// <summary>How solid it is, from 0 to 1.</summary>
    public double Opacity { get; init; } = 0.3;

    /// <summary>Degrees anticlockwise, as the page is seen.</summary>
    public double Angle { get; init; } = 45;

    /// <summary>A picture's width as a share of the page's width.</summary>
    public double PictureScale { get; init; } = 0.5;

    /// <summary>Drawn under the page's content rather than over it.</summary>
    public bool Behind { get; init; }

    public bool IsEmpty => Picture == null && string.IsNullOrWhiteSpace(Text);
}

/// <summary>A colour or a picture under everything on the page.</summary>
public sealed record PageBackground
{
    public uint Color { get; init; } = 0xFFF6D5;

    /// <summary>Fitted to the page, keeping its proportions; used instead of the colour.</summary>
    public ImageData? Picture { get; init; }

    public double Opacity { get; init; } = 1;
}

public sealed partial class DocumentSession
{
    /// <summary>Behind the page's content: backgrounds first, then watermarks.</summary>
    private const double BackgroundLayer = -2, BehindLayer = -1;

    private static readonly PageArtifact WatermarkMark = new("Pagination", "Watermark"), BackgroundMark = new("Background", null);

    /// <summary>Watermarks and backgrounds added or taken off, not saved yet: each list replaces the one before, for undo.</summary>
    private IReadOnlyList<PageObjectEdit> _stamps = [];

    /// <summary>Puts a watermark on <paramref name="pages"/>, as one undo step.</summary>
    /// <returns>How many pages got it.</returns>
    public int AddWatermark(Watermark spec, IReadOnlyList<int> pages)
    {
        if (spec.IsEmpty)
        {
            return 0;
        }

        var added = Valid(pages).Select(p => WatermarkEdit(spec, p)).ToList();
        SetStamps([.. _stamps, .. added], "Add watermark");
        return added.Count;
    }

    /// <summary>Puts a background on <paramref name="pages"/>, as one undo step.</summary>
    public int AddBackground(PageBackground spec, IReadOnlyList<int> pages)
    {
        var added = Valid(pages).Select(p => BackgroundEdit(spec, p)).ToList();
        SetStamps([.. _stamps, .. added], "Add background");
        return added.Count;
    }

    /// <summary>
    /// Takes the watermarks and backgrounds off <paramref name="pages"/>: those added since the
    /// last save, and those in the file that are marked as such (by PDFinium or other editors).
    /// </summary>
    /// <returns>How many pages had any taken off.</returns>
    public async Task<int> RemoveWatermarksAsync(IReadOnlyList<int> pages)
    {
        var on = Valid(pages).ToHashSet();
        var found = Watermarks(await ArtifactsAsync(), on);
        var kept = _stamps.Where(s => !(on.Contains(s.PageIndex) && s.Artifact != null)).ToList();
        var already = _stamps.Where(s => s.Remove).SelectMany(s => s.Objects.Select(o => (s.PageIndex, o))).ToHashSet();
        var taken = found.Where(a => !already.Contains((a.PageIndex, a.Index)))
            .Select(a => new PageObjectEdit(a.PageIndex, [a.Index]) { Remove = true }).ToList();
        var touched = _stamps.Except(kept).Concat(taken).Select(s => s.PageIndex).Distinct().Count();
        if (touched == 0)
        {
            return 0;
        }

        SetStamps([.. kept, .. taken], "Remove watermarks");
        return touched;
    }

    /// <summary>
    /// The artifacts that are watermarks (Pagination, Watermark) or backgrounds. Names PDFium can't
    /// read are taken from the page's content, block by block, when its blocks line up with PDFium's.
    /// </summary>
    private List<FoundArtifact> Watermarks(List<FoundArtifact> found, HashSet<int> pages)
    {
        var result = new List<FoundArtifact>();
        foreach (var onPage in found.Where(a => pages.Contains(a.PageIndex)).GroupBy(a => a.PageIndex))
        {
            List<(string? Type, string? Subtype)>? blocks = null;
            foreach (var a in onPage)
            {
                var (type, subtype) = (a.Type, a.Subtype);
                if (type == null || subtype == null)
                {
                    blocks ??= ContentMarks.Artifacts(_source, Pages[a.PageIndex]);
                    var count = onPage.Select(x => x.Block).Distinct().Count();
                    if (blocks.Count == count && a.Block < count)
                    {
                        type ??= blocks[a.Block].Type;
                        subtype ??= blocks[a.Block].Subtype;
                    }
                }

                if (type == "Background" || subtype == "Watermark")
                {
                    result.Add(a);
                }
            }
        }

        return result;
    }

    /// <summary>Whether there is a watermark or background to take off: added since the save, or in the file.</summary>
    public async Task<bool> HasWatermarksAsync()
    {
        if (_stamps.Any(s => s.Artifact != null))
        {
            return true;
        }

        var removed = _stamps.Where(s => s.Remove).SelectMany(s => s.Objects.Select(o => (s.PageIndex, o))).ToHashSet();
        var found = Watermarks(await ArtifactsAsync(), [.. Enumerable.Range(0, Pages.Count)]);
        return found.Any(a => !removed.Contains((a.PageIndex, a.Index)));
    }

    private (PdfSource Source, List<FoundArtifact> Found)? _artifacts;

    /// <summary>The file's artifacts, read once per version of it.</summary>
    private async Task<List<FoundArtifact>> ArtifactsAsync()
    {
        var source = _source;
        if (_artifacts is { } read && read.Source == source)
        {
            return read.Found;
        }

        var found = await PdfiumDocument.FindArtifactsAsync(source.Bytes);
        _artifacts = (source, found);
        return found;
    }

    private IEnumerable<int> Valid(IReadOnlyList<int> pages) => pages.Where(p => p >= 0 && p < Pages.Count).Distinct();

    private void SetStamps(IReadOnlyList<PageObjectEdit> stamps, string description)
    {
        var before = _stamps;
        ShowStamps(stamps);
        Undo.Push(new UndoStep(description, () => ShowStamps(before), () => ShowStamps(stamps)));
    }

    private void ShowStamps(IReadOnlyList<PageObjectEdit> stamps)
    {
        _stamps = stamps;
        _ = ShowContentAsync();
    }

    private PageObjectEdit WatermarkEdit(Watermark spec, int page)
    {
        var g = Pages[page].Geometry;
        var box = g.CropBox;
        var (cx, cy) = ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);

        // The page's turn is added, so the watermark looks the same however the page is turned.
        var angle = (spec.Angle + g.Rotate) * Math.PI / 180;
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        var edit = new PageObjectEdit(page, []) { Layer = spec.Behind ? BehindLayer : null, Artifact = WatermarkMark };

        // As large as asked, but never wider or taller than nine tenths of the page.
        double Fit(double w, double h) => Math.Min(1, Math.Min(
            0.9 * box.Width / Math.Max(0.01, Math.Abs(w * cos) + Math.Abs(h * sin)),
            0.9 * box.Height / Math.Max(0.01, Math.Abs(w * sin) + Math.Abs(h * cos))));

        if (spec.Picture is { } picture)
        {
            var w = spec.PictureScale * g.Width;
            var h = w * picture.Height / Math.Max(1, picture.Width);
            var k = Fit(w, h);
            (w, h) = (w * k, h * k);
            var m = ObjectMatrix.Translate(-0.5, -0.5).Then(ObjectMatrix.Scale(w, h)).Then(new ObjectMatrix(cos, sin, -sin, cos, cx, cy));
            return edit with { Picture = NewPicture(picture, m) with { Opacity = spec.Opacity } };
        }

        var text = spec.Text.Trim();
        var style = spec.Style;
        var width = FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, style.Size);
        var size = style.Size * Fit(width, style.Size * 0.72);
        width = FontMetrics.Measure(style.Family, style.Bold, style.Italic, text, size);

        // The words' middle (halfway along, half a capital's height up) on the page's middle.
        var (dx, dy) = (width / 2, size * 0.36);
        var (x, y) = (cx - (dx * cos - dy * sin), cy - (dx * sin + dy * cos));
        return edit with { Texts = [new NewText(text, style.StandardFont, size, x, y, style.Color) { Angle = spec.Angle + g.Rotate, Opacity = spec.Opacity }] };
    }

    private PageObjectEdit BackgroundEdit(PageBackground spec, int page)
    {
        var g = Pages[page].Geometry;
        var box = g.CropBox;
        var edit = new PageObjectEdit(page, []) { Layer = BackgroundLayer, Artifact = BackgroundMark };
        if (spec.Picture is { } picture)
        {
            // Upright as the page is seen, as large as fits.
            var k = Math.Min(g.Width / Math.Max(1, picture.Width), g.Height / Math.Max(1, picture.Height));
            var (w, h) = (picture.Width * k, picture.Height * k);
            var m = ObjectMatrix.Translate(-0.5, -0.5).Then(ObjectMatrix.Scale(w, h)).Then(ObjectMatrix.Turn(g.Rotate / 90))
                .Then(ObjectMatrix.Translate((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2));
            return edit with { Picture = NewPicture(picture, m) with { Opacity = spec.Opacity } };
        }

        return edit with
        {
            Paths = [new NewPath([
                new PathSegment(SegmentKind.Move, box.Left, box.Bottom), new PathSegment(SegmentKind.Line, box.Right, box.Bottom),
                new PathSegment(SegmentKind.Line, box.Right, box.Top), new PathSegment(SegmentKind.Line, box.Left, box.Top),
                new PathSegment(SegmentKind.Close, 0, 0)], spec.Color, null, 0) { Opacity = spec.Opacity }],
        };
    }
}
