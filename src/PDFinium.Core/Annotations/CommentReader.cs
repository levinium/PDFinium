using System.Globalization;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Annotations;

/// <summary>Where a comment lives in the file, and the annotations that go with it.</summary>
public sealed record CommentRecord(PdfRef Reference, int PageIndex, DictionaryToken Dict, PdfRef? Popup, IReadOnlyList<PdfRef> States);

public sealed record CommentReadResult(IReadOnlyList<Comment> Comments, IReadOnlyDictionary<long, CommentRecord> Records);

/// <summary>
/// Reads sticky notes (Text annotations), their replies (Text annotations with /IRT) and their
/// review state (hidden Text annotations with /StateModel) from every page. Anything else on
/// the page is left for the writer to keep as it is.
/// </summary>
public static class CommentReader
{
    public static CommentReadResult Read(PdfSource source)
    {
        var notes = new List<(Comment Comment, CommentRecord Record)>();
        var byNumber = new Dictionary<long, Comment>();
        var records = new Dictionary<long, CommentRecord>();
        var replies = new List<(PdfRef Ref, int Page, DictionaryToken Dict, long Parent)>();
        var states = new List<(PdfRef Ref, DictionaryToken Dict, long Parent)>();
        var pageNumbers = source.Pages.ToDictionary(p => p.Reference.ObjectNumber, p => p.Index);

        foreach (var page in source.Pages)
        {
            foreach (var token in source.Get<ArrayToken>(page.Dict, "Annots")?.Data ?? [])
            {
                if (token is not IndirectReferenceToken r || source.Resolve(r) is not DictionaryToken dict
                    || KindOf(Name(source, dict, "Subtype")) is not { } kind)
                {
                    continue;
                }

                // Only pictures PDFinium placed are edited as images; other stamps (Acrobat's
                // "Approved" and the like) are left as they are and drawn by PDFium.
                if (kind == CommentKind.Image && Text(source, dict, "Subj") is not ("Image" or "Signature"))
                {
                    continue;
                }

                // Only links to a page or a web address are edited; others (a script, another
                // file) are left as they are.
                LinkTarget? link = null;
                if (kind == CommentKind.Link && (link = LinkOf(source, dict, pageNumbers)) == null)
                {
                    continue;
                }

                var reference = new PdfRef(r.Data.ObjectNumber, r.Data.Generation);
                var parent = dict.Data.TryGetValue("IRT", out var irt) && irt is IndirectReferenceToken p ? p.Data.ObjectNumber : (long?)null;
                if (kind != CommentKind.Note && (dict.Data.ContainsKey("IRT") || (Flags(source, dict) & Hidden) != 0))
                {
                    continue; // Marked-up text that belongs to something else; kept as it is.
                }

                if (dict.Data.ContainsKey("StateModel"))
                {
                    if (parent != null)
                    {
                        states.Add((reference, dict, parent.Value));
                    }
                }
                else if (parent != null)
                {
                    // A grouped annotation (/RT /Group) belongs to another; it isn't a reply.
                    if (Name(source, dict, "RT") is null or "R")
                    {
                        replies.Add((reference, page.Index, dict, parent.Value));
                    }
                }
                else if ((Flags(source, dict) & Hidden) == 0)
                {
                    var comment = Build(source, dict, page.Index, reference.Number, null, kind);
                    comment.Link = link;
                    var popup = dict.Data.TryGetValue("Popup", out var pt) && pt is IndirectReferenceToken pr ? new PdfRef(pr.Data.ObjectNumber, pr.Data.Generation) : null;
                    var record = new CommentRecord(reference, page.Index, dict, popup, []);
                    notes.Add((comment, record));
                    byNumber[reference.Number] = comment;
                    records[reference.Number] = record;
                }
            }
        }

        // Replies, threaded under their note; a reply to a reply joins the same note.
        var threads = notes.ToDictionary(n => n.Comment, _ => new List<Comment>());
        var pending = replies;
        while (pending.Count > 0)
        {
            var next = new List<(PdfRef Ref, int Page, DictionaryToken Dict, long Parent)>();
            foreach (var reply in pending)
            {
                if (!byNumber.TryGetValue(reply.Parent, out var parent))
                {
                    next.Add(reply);
                    continue;
                }

                var root = parent.InReplyTo ?? parent;
                var comment = Build(source, reply.Dict, root.PageIndex, reply.Ref.Number, root, CommentKind.Note);
                byNumber[reply.Ref.Number] = comment;
                records[reply.Ref.Number] = new CommentRecord(reply.Ref, reply.Page, reply.Dict, null, []);
                threads[root].Add(comment);
            }

            if (next.Count == pending.Count)
            {
                break; // The rest answer something that isn't a note PDFinium shows; they stay as they are.
            }

            pending = next;
        }

        // Review state: the newest one decides.
        foreach (var group in states.GroupBy(s => s.Parent))
        {
            if (!byNumber.TryGetValue(group.Key, out var note) || note.IsReply)
            {
                continue;
            }

            var review = group.Where(s => (Name(source, s.Dict, "StateModel") ?? "Review") == "Review")
                .OrderBy(s => ParseDate(Text(source, s.Dict, "M")) ?? DateTimeOffset.MinValue).ToList();
            if (review.Count > 0)
            {
                note.Resolved = Text(source, review[^1].Dict, "State") is { } state
                    ? state == "Completed"
                    : Name(source, review[^1].Dict, "State") == "Completed";
            }

            records[group.Key] = records[group.Key] with { States = [.. group.Select(s => s.Ref)] };
        }

        var all = new List<Comment>();
        foreach (var (note, _) in notes)
        {
            all.Add(note);
            all.AddRange(threads[note]);
        }

        // A link's underline (saved as an Underline marked /Subj (Link)) is its style, not a comment.
        var links = all.Where(c => c.IsLink).ToList();
        foreach (var mark in all.Where(c => c.Kind == CommentKind.Underline && c.InReplyTo == null && records.TryGetValue(c.ObjectNumber ?? -1, out var rec) && Text(source, rec.Dict, "Subj") == "Link").ToList())
        {
            var owner = links.FirstOrDefault(l => l.LinkMark == null && l.PageIndex == mark.PageIndex && Overlap(l.Rect, mark.Rect) > 0.8);
            if (owner != null)
            {
                owner.LinkMark = mark;
                mark.MarkOf = owner;
            }
        }

        foreach (var c in all)
        {
            c.Saved = c.Values();
        }

        return new CommentReadResult(all, records);
    }

    private const int Hidden = 2;

    private static CommentKind? KindOf(string? subtype) => subtype switch
    {
        "Text" => CommentKind.Note,
        "Highlight" => CommentKind.Highlight,
        "Underline" => CommentKind.Underline,
        "StrikeOut" => CommentKind.StrikeOut,
        "FreeText" => CommentKind.TextBox,
        "Square" => CommentKind.Rectangle,
        "Circle" => CommentKind.Ellipse,
        "Line" => CommentKind.Line,
        "Stamp" => CommentKind.Image,
        "Link" => CommentKind.Link,
        "Ink" => CommentKind.Ink,
        _ => null,
    };

    /// <summary>How much of the smaller rectangle the two share, from 0 to 1.</summary>
    private static double Overlap(Pdfium.PdfRect a, Pdfium.PdfRect b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        var smaller = Math.Min(a.Width * a.Height, b.Width * b.Height);
        return w <= 0 || h <= 0 || smaller <= 0 ? 0 : w * h / smaller;
    }

    /// <summary>QuadPoints as one rectangle per quadrilateral (lines of text are upright or nearly so).</summary>
    private static List<Pdfium.PdfRect> Quads(PdfSource source, DictionaryToken dict)
    {
        var n = source.Get<ArrayToken>(dict, "QuadPoints")?.Data.Select(t => (source.Resolve(t) as NumericToken)?.Double ?? 0).ToArray() ?? [];
        var quads = new List<Pdfium.PdfRect>();
        for (var i = 0; i + 8 <= n.Length; i += 8)
        {
            double[] xs = [n[i], n[i + 2], n[i + 4], n[i + 6]];
            double[] ys = [n[i + 1], n[i + 3], n[i + 5], n[i + 7]];
            quads.Add(new Pdfium.PdfRect(xs.Min(), ys.Min(), xs.Max(), ys.Max()));
        }

        return quads;
    }

    private static Comment Build(PdfSource source, DictionaryToken dict, int page, long number, Comment? parent, CommentKind kind)
    {
        var rect = source.Rect(source.Get<ArrayToken>(dict, "Rect")) ?? new Pdfium.PdfRect(0, 0, 20, 20);
        var markup = kind is CommentKind.Highlight or CommentKind.Underline or CommentKind.StrikeOut;
        var quads = markup || kind == CommentKind.Link ? Quads(source, dict) : [];
        if (markup && quads.Count == 0)
        {
            quads.Add(rect);
        }

        var da = Text(source, dict, "DA");
        var (_, size) = FormReader.ParseDa(da);
        if (kind == CommentKind.Rectangle && Text(source, dict, "Subj") == "Whiteout")
        {
            kind = CommentKind.Whiteout;
        }

        var ends = default(Pdfium.PdfRect);
        if (kind == CommentKind.Line)
        {
            var l = source.Get<ArrayToken>(dict, "L")?.Data.Select(t => (source.Resolve(t) as NumericToken)?.Double ?? 0).ToArray() ?? [];
            ends = l.Length == 4 ? new Pdfium.PdfRect(l[0], l[1], l[2], l[3]) : new Pdfium.PdfRect(rect.Left, rect.Bottom, rect.Right, rect.Top);
            var le = source.Get<ArrayToken>(dict, "LE")?.Data.Select(t => (source.Resolve(t) as NameToken)?.Data).ToArray() ?? [];
            if (le.Length == 2 && le[1] is { } head && head != "None")
            {
                kind = CommentKind.Arrow;
            }
        }

        var built = new Comment
        {
            Image = kind == CommentKind.Image ? ReadImage(source, dict) : null,
            IsSignature = kind == CommentKind.Image && Text(source, dict, "Subj") == "Signature",
            InkStrokes = kind == CommentKind.Ink ? InkList(source, dict) : [],
            InkFrame = rect,
            Opacity = kind == CommentKind.Ink && source.Get<NumericToken>(dict, "CA") is { } ca ? ca.Double : 1,
            LineWidth = LineWidthOf(source, dict),
            Ends = ends,
            FontSize = size > 0 ? size : TextBoxLayout.DefaultSize,
            Kind = kind,
            Quads = quads,
            InReplyTo = parent,
            ObjectNumber = number,
            PageIndex = page,
            Rect = rect,
            Text = Text(source, dict, "Contents") ?? "",
            Author = Text(source, dict, "T") ?? "",
            // A text box's colour is its text's, in /DA; /C would be its border.
            Color = kind == CommentKind.TextBox ? TextColor(da) : ColorOf(source.Get<ArrayToken>(dict, "C"), Comment.DefaultColorFor(kind)),
            Modified = ParseDate(Text(source, dict, "M")) ?? ParseDate(Text(source, dict, "CreationDate")) ?? DateTimeOffset.MinValue,
        };
        if (kind == CommentKind.TextBox)
        {
            // How PDFinium sized it; a box from elsewhere keeps its size if taller than its words, else fits them.
            built.VAlign = (PDFinium.Core.Text.TextVAlign)Math.Clamp(source.Get<NumericToken>(dict, TextBoxLayout.VAlignKey)?.Int ?? 0, 0, 2);
            built.Sizing = source.Get<NumericToken>(dict, TextBoxLayout.SizingKey) is { } sizing
                ? (PDFinium.Core.Text.TextSizing)Math.Clamp(sizing.Int, 0, 3)
                : rect.Top - rect.Bottom > TextBoxLayout.Height(built) + 0.5 ? PDFinium.Core.Text.TextSizing.Fixed : PDFinium.Core.Text.TextSizing.AutoHeight;
        }

        return built;
    }

    /// <summary>A link's target: /Dest, or a GoTo or URI action; null for anything else.</summary>
    private static LinkTarget? LinkOf(PdfSource source, DictionaryToken dict, Dictionary<long, int> pages)
    {
        if (dict.Data.TryGetValue("Dest", out var dest))
        {
            var (page, top) = Navigation.OutlineReader.Destination(source, dest, pages);
            return LinkTarget.ToPage(page, top);
        }

        if (source.Get<DictionaryToken>(dict, "A") is not { } action)
        {
            return null;
        }

        return source.Get<NameToken>(action, "S")?.Data switch
        {
            "GoTo" when action.Data.TryGetValue("D", out var d) => Navigation.OutlineReader.Destination(source, d, pages) is var (p, t) ? LinkTarget.ToPage(p, t) : null,
            "URI" => LinkTarget.ToWeb(Navigation.OutlineReader.Text(source.Resolve(action.Data.GetValueOrDefault("URI")))),
            _ => null,
        };
    }

    private static int Flags(PdfSource source, DictionaryToken dict) => source.Get<NumericToken>(dict, "F")?.Int ?? 0;

    private static string? Name(PdfSource source, DictionaryToken dict, string key) => source.Get<NameToken>(dict, key)?.Data;

    private static string? Text(PdfSource source, DictionaryToken dict, string key) =>
        dict.Data.TryGetValue(key, out var value) ? source.Resolve(value) switch
        {
            StringToken s => s.Data,
            HexToken h => h.Data,
            _ => null,
        } : null;

    /// <summary>The picture in a stamp's appearance: its one image XObject, JPEG or 8-bit RGB (with an optional mask).</summary>
    internal static ImageData? ReadImage(PdfSource source, DictionaryToken dict)
    {
        var ap = source.Get<DictionaryToken>(dict, "AP");
        if (ap == null || (ap.Data.TryGetValue("N", out var n) ? source.Resolve(n) : null) is not StreamToken form
            || source.Get<DictionaryToken>(form.StreamDictionary, "Resources") is not { } resources
            || source.Get<DictionaryToken>(resources, "XObject") is not { } xobjects
            || xobjects.Data.Values.Select(source.Resolve).OfType<StreamToken>().FirstOrDefault() is not { } image)
        {
            return null;
        }

        var d = image.StreamDictionary;
        var width = source.Get<NumericToken>(d, "Width")?.Int ?? 0;
        var height = source.Get<NumericToken>(d, "Height")?.Int ?? 0;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var filter = d.Data.GetValueOrDefault("Filter") is { } f ? source.Resolve(f) : null;
        if (filter is NameToken { Data: "DCTDecode" } or ArrayToken { Data: [NameToken { Data: "DCTDecode" }] })
        {
            return new ImageData(width, height, null, image.Data.ToArray());
        }

        if (source.Get<NameToken>(d, "ColorSpace")?.Data != "DeviceRGB" || source.Get<NumericToken>(d, "BitsPerComponent")?.Int != 8)
        {
            return null;
        }

        var rgb = PdfStreams.Decode(image);
        var alpha = source.Get<StreamToken>(d, "SMask") is { } mask ? PdfStreams.Decode(mask) : null;
        if (rgb.Length < width * height * 3)
        {
            return null;
        }

        var rgba = new byte[width * height * 4];
        for (int p = 0; p < width * height; p++)
        {
            rgba[p * 4] = rgb[p * 3];
            rgba[p * 4 + 1] = rgb[p * 3 + 1];
            rgba[p * 4 + 2] = rgb[p * 3 + 2];
            rgba[p * 4 + 3] = alpha != null && p < alpha.Length ? alpha[p] : (byte)255;
        }

        return new ImageData(width, height, rgba, null);
    }

    /// <summary>An ink annotation's strokes: /InkList, an array of x, y, x, y... arrays.</summary>
    private static List<IReadOnlyList<(double X, double Y)>> InkList(PdfSource source, DictionaryToken dict)
    {
        var strokes = new List<IReadOnlyList<(double X, double Y)>>();
        foreach (var token in source.Get<ArrayToken>(dict, "InkList")?.Data ?? [])
        {
            if (source.Resolve(token) is not ArrayToken stroke)
            {
                continue;
            }

            var n = stroke.Data.Select(t => (source.Resolve(t) as NumericToken)?.Double ?? 0).ToArray();
            var points = new List<(double X, double Y)>();
            for (var i = 0; i + 1 < n.Length; i += 2)
            {
                points.Add((n[i], n[i + 1]));
            }

            if (points.Count > 0)
            {
                strokes.Add(points);
            }
        }

        return strokes;
    }

    /// <summary>A shape's outline thickness: /BS /W, else the third number of /Border, else 1.</summary>
    private static double LineWidthOf(PdfSource source, DictionaryToken dict)
    {
        if (source.Get<DictionaryToken>(dict, "BS") is { } bs && source.Get<NumericToken>(bs, "W") is { } w)
        {
            return w.Double;
        }

        var border = source.Get<ArrayToken>(dict, "Border")?.Data;
        return border is { Count: >= 3 } && source.Resolve(border[2]) is NumericToken n ? n.Double : 1;
    }

    /// <summary>The fill colour a /DA string sets ("r g b rg" or "g g"), black if none.</summary>
    private static uint TextColor(string? da)
    {
        var parts = (da ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double V(int i) => double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 1) : 0;
        uint B(double v) => (uint)Math.Round(v * 255);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (parts[i] == "rg" && i >= 3)
            {
                return B(V(i - 3)) << 16 | B(V(i - 2)) << 8 | B(V(i - 1));
            }

            if (parts[i] == "g" && i >= 1)
            {
                var g = B(V(i - 1));
                return g << 16 | g << 8 | g;
            }
        }

        return 0;
    }

    private static uint ColorOf(ArrayToken? c, uint fallback)
    {
        var n = c?.Data.OfType<NumericToken>().Select(t => Math.Clamp(t.Double, 0, 1)).ToArray() ?? [];
        var (r, g, b) = n.Length switch
        {
            1 => (n[0], n[0], n[0]),
            3 => (n[0], n[1], n[2]),
            4 => ((1 - n[0]) * (1 - n[3]), (1 - n[1]) * (1 - n[3]), (1 - n[2]) * (1 - n[3])),
            _ => (-1d, -1d, -1d),
        };
        return r < 0 ? fallback : (uint)Math.Round(r * 255) << 16 | (uint)Math.Round(g * 255) << 8 | (uint)Math.Round(b * 255);
    }

    /// <summary>Reads a PDF date, D:YYYYMMDDHHmmSS+HH'mm', where everything after the year is optional.</summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var s = text.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal))
        {
            s = s[2..];
        }

        int Part(int at, int length, int fallback) =>
            s.Length >= at + length && int.TryParse(s.AsSpan(at, length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        var year = Part(0, 4, -1);
        if (year < 1)
        {
            return null;
        }

        var offset = TimeSpan.Zero;
        if (s.Length > 14 && s[14] is '+' or '-')
        {
            var hours = Part(15, 2, 0);
            var minutes = s.Length > 18 && s[17] == '\'' ? Part(18, 2, 0) : Part(17, 2, 0);
            offset = new TimeSpan(hours, minutes, 0) * (s[14] == '-' ? -1 : 1);
        }

        try
        {
            return new DateTimeOffset(year, Math.Clamp(Part(4, 2, 1), 1, 12), Math.Clamp(Part(6, 2, 1), 1, 31),
                Math.Clamp(Part(8, 2, 0), 0, 23), Math.Clamp(Part(10, 2, 0), 0, 59), Math.Clamp(Part(12, 2, 0), 0, 59), offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static string FormatDate(DateTimeOffset date)
    {
        var o = date.Offset;
        var sign = o < TimeSpan.Zero ? '-' : '+';
        o = o.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"D:{date:yyyyMMddHHmmss}{sign}{o.Hours:00}'{o.Minutes:00}'");
    }
}
