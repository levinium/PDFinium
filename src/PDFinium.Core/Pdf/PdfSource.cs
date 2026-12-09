using System.Text;
using PDFinium.Pdfium;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.CrossReference;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>One page as found in the file: its object reference, dictionary and geometry.</summary>
public sealed record SourcePage(int Index, IndirectReference Reference, DictionaryToken Dict, PageGeometry Geometry);

/// <summary>
/// Read-only access to a PDF's objects through PdfPig: the catalog, the page tree with inherited
/// boxes and rotation resolved, and reference lookup. The form reader and the writer both work
/// from this.
/// </summary>
public sealed class PdfSource : IDisposable
{
    private readonly PdfDocument _doc;

    private PdfSource(byte[] bytes, PdfDocument doc)
    {
        Bytes = bytes;
        _doc = doc;
        Pages = ReadPages();
    }

    public byte[] Bytes { get; }

    public IReadOnlyList<SourcePage> Pages { get; }

    public bool IsEncrypted => _doc.IsEncrypted;

    public TrailerDictionary Trailer => _doc.Structure.Trailer;

    /// <summary>Whether the newest cross-reference section is a classic table or a stream.</summary>
    public bool XrefIsTable =>
        XrefOffset > 0 && XrefOffset < Bytes.Length - 4 && Encoding.ASCII.GetString(Bytes, (int)XrefOffset, 4) == "xref";

    /// <summary>
    /// Where the newest cross-reference section starts: the number after the file's last
    /// startxref. PdfPig's own value can be an older section's once a file has been updated
    /// incrementally, and chaining a new update to that would drop the updates in between.
    /// </summary>
    public long XrefOffset => _xrefOffset ??= LastStartXref() ?? _doc.Structure.XrefOffset;

    private long? _xrefOffset;

    private long? LastStartXref()
    {
        var tailStart = Math.Max(0, Bytes.Length - 2048);
        var tail = Encoding.ASCII.GetString(Bytes, tailStart, Bytes.Length - tailStart);
        var at = tail.LastIndexOf("startxref", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var digits = new string(tail[(at + 9)..].TrimStart().TakeWhile(char.IsDigit).ToArray());
        return long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var offset)
            && offset > 0 && offset < Bytes.Length ? offset : null;
    }

    public IndirectReference RootReference => Trailer.Root;

    public DictionaryToken Catalog => _doc.Structure.Catalog.CatalogDictionary;

    public static PdfSource Open(byte[] bytes, string? password = null)
    {
        var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };
        if (password != null)
        {
            options.Password = password;
        }

        return new PdfSource(bytes, PdfDocument.Open(bytes, options));
    }

    /// <summary>
    /// True when startxref points at a real cross-reference section, so an incremental update can
    /// chain to it with /Prev. False for damaged files PdfPig had to rebuild.
    /// </summary>
    public bool HasSoundXref()
    {
        var offset = XrefOffset;
        if (offset <= 0 || offset >= Bytes.Length - 4)
        {
            return false;
        }

        var head = Encoding.ASCII.GetString(Bytes, (int)offset, (int)Math.Min(64, Bytes.Length - offset));
        return head.StartsWith("xref", StringComparison.Ordinal)
            || (char.IsDigit(head[0]) && head.Contains(" obj", StringComparison.Ordinal) && head.Contains("XRef", StringComparison.Ordinal));
    }

    public IToken? Resolve(IToken? token)
    {
        var depth = 0;
        while (token is IndirectReferenceToken r && depth++ < 32)
        {
            token = _doc.Structure.GetObject(r.Data)?.Data;
        }

        return token;
    }

    public T? Get<T>(DictionaryToken dict, string key) where T : class, IToken =>
        dict.Data.TryGetValue(key, out var value) ? Resolve(value) as T : null;

    public IToken GetObject(IndirectReference reference) => _doc.Structure.GetObject(reference).Data;

    private List<SourcePage> ReadPages()
    {
        var pages = new List<SourcePage>();
        if (Catalog.Data.TryGetValue("Pages", out var root) && root is IndirectReferenceToken rootRef)
        {
            Walk(rootRef.Data, null, null, 0, pages, new HashSet<long>());
        }

        return pages;
    }

    private void Walk(IndirectReference reference, ArrayToken? inheritedBox, ArrayToken? inheritedCrop, int inheritedRotate, List<SourcePage> pages, HashSet<long> seen)
    {
        if (!seen.Add(reference.ObjectNumber) || GetObject(reference) is not DictionaryToken node)
        {
            return;
        }

        var media = Get<ArrayToken>(node, "MediaBox") ?? inheritedBox;
        var crop = Get<ArrayToken>(node, "CropBox") ?? inheritedCrop;
        var rotate = Get<NumericToken>(node, "Rotate")?.Int ?? inheritedRotate;

        if (Get<ArrayToken>(node, "Kids") is { } kids)
        {
            foreach (var kid in kids.Data.OfType<IndirectReferenceToken>())
            {
                Walk(kid.Data, media, crop, rotate, pages, seen);
            }

            return;
        }

        var box = Rect(crop) ?? Rect(media) ?? new PdfRect(0, 0, 612, 792);
        if (Rect(media) is { } mediaRect && crop != null)
        {
            // A crop box larger than the media box is clipped to it, as viewers do.
            box = new PdfRect(Math.Max(box.Left, mediaRect.Left), Math.Max(box.Bottom, mediaRect.Bottom),
                Math.Min(box.Right, mediaRect.Right), Math.Min(box.Top, mediaRect.Top));
        }

        pages.Add(new SourcePage(pages.Count, reference, node, new PageGeometry(box, PageGeometry.NormalizeRotate(rotate))));
    }

    public PdfRect? Rect(ArrayToken? array)
    {
        if (array == null || array.Data.Count < 4)
        {
            return null;
        }

        var n = array.Data.Select(t => (Resolve(t) as NumericToken)?.Data ?? 0).ToArray();
        return new PdfRect(Math.Min(n[0], n[2]), Math.Min(n[1], n[3]), Math.Max(n[0], n[2]), Math.Max(n[1], n[3]));
    }

    public void Dispose() => _doc.Dispose();
}
