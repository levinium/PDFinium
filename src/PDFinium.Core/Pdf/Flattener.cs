using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>What flattening did: fields and comments drawn into their pages, and those kept because they had nothing to draw.</summary>
public sealed record FlattenResult(byte[] Bytes, int Fields, int Comments, int Kept);

/// <summary>
/// Draws form fields and comments into their pages as ordinary content, so they show and print the
/// same everywhere and can no longer be changed. Each one's appearance is drawn where it sits; the
/// annotation (and its pop-up note) then leaves the page. Links stay. Ones with no appearance are
/// kept as they are rather than lost.
/// </summary>
internal static class Flattener
{
    /// <param name="printing">
    /// For paper: only what is set to print is drawn, as Acrobat and Chrome print (a Print or
    /// Reset button usually isn't). Otherwise what shows on screen is drawn.
    /// </param>
    public static FlattenResult Flatten(PdfSource source, bool forms, bool comments, bool printing = false)
    {
        var writer = new IncrementalWriter(source);
        int fields = 0, notes = 0, kept = 0, keptWidgets = 0;
        var anyWidgetGone = false;
        foreach (var page in source.Pages)
        {
            if (source.Get<ArrayToken>(page.Dict, "Annots") is not { } annots)
            {
                continue;
            }

            var keep = new List<IToken>();
            var gone = new HashSet<long>();
            var popups = new List<(IToken Entry, DictionaryToken Dict)>();
            var draw = new StringBuilder();
            var xobjects = new List<(string Name, PdfValue Value)>();
            foreach (var entry in annots.Data)
            {
                if (source.Resolve(entry) is not DictionaryToken dict)
                {
                    continue;
                }

                var subtype = source.Get<NameToken>(dict, "Subtype")?.Data;
                if (subtype == "Popup")
                {
                    popups.Add((entry, dict));
                    continue;
                }

                var widget = subtype == "Widget";
                if (!(widget ? forms : comments && subtype != "Link"))
                {
                    keep.Add(entry);
                    continue;
                }

                var flags = source.Resolve(dict.Data.GetValueOrDefault("F")) is NumericToken f ? f.Int : 0;
                // Hidden (2) never shows; No View (32) only prints; Print (4) unset never prints.
                var hidden = printing ? (flags & 2) != 0 || (flags & 4) == 0 : (flags & (2 | 32)) != 0;
                if (!hidden)
                {
                    if (Appearance(source, dict, writer) is not { } ap || Placement(source, dict, ap.Stream) is not { } matrix)
                    {
                        keep.Add(entry);
                        kept++;
                        keptWidgets += widget ? 1 : 0;
                        continue;
                    }

                    var name = "PdfnFlat" + xobjects.Count.ToString(CultureInfo.InvariantCulture);
                    xobjects.Add((name, ap.Reference));
                    draw.Append(CultureInfo.InvariantCulture, $"q {matrix} cm /{name} Do Q\n");
                }

                if (entry is IndirectReferenceToken r)
                {
                    gone.Add(r.Data.ObjectNumber);
                }

                if (widget)
                {
                    fields++;
                    anyWidgetGone = true;
                }
                else
                {
                    notes++;
                }
            }

            // A pop-up goes with the comment it belongs to.
            foreach (var (entry, dict) in popups)
            {
                if (!(dict.Data.GetValueOrDefault("Parent") is IndirectReferenceToken parent && gone.Contains(parent.Data.ObjectNumber)))
                {
                    keep.Add(entry);
                }
            }

            if (keep.Count == annots.Data.Count)
            {
                continue;
            }

            var pageDict = PdfDict.FromToken(page.Dict);
            pageDict["Annots"] = keep.Count == 0 ? null : new PdfArray([.. keep.Select(PdfValue.From)]);
            if (xobjects.Count > 0)
            {
                var open = writer.Add(new PdfStream(new PdfDict(), Encoding.ASCII.GetBytes("q\n")));
                var close = writer.Add(new PdfStream(new PdfDict(), Encoding.ASCII.GetBytes("Q\n" + draw)));
                var contents = new PdfArray([open]);
                switch (page.Dict.Data.GetValueOrDefault("Contents"))
                {
                    case ArrayToken a:
                        contents.Items.AddRange(a.Data.Select(PdfValue.From));
                        break;
                    case IndirectReferenceToken r when source.Resolve(r) is ArrayToken a:
                        contents.Items.AddRange(a.Data.Select(PdfValue.From));
                        break;
                    case { } one:
                        contents.Items.Add(PdfValue.From(one));
                        break;
                }

                contents.Items.Add(close);
                pageDict["Contents"] = contents;
                var resources = Resources(source, page.Dict);
                var xobject = resources["XObject"] switch
                {
                    PdfDict d => d,
                    PdfRef r when source.Resolve(new IndirectReferenceToken(r.ToIndirect())) is DictionaryToken t => PdfDict.FromToken(t),
                    _ => new PdfDict(),
                };
                foreach (var (name, value) in xobjects)
                {
                    xobject[name] = value;
                }

                resources["XObject"] = xobject;
                pageDict["Resources"] = resources;
            }

            writer.Set(new PdfRef(page.Reference.ObjectNumber, page.Reference.Generation), pageDict);
        }

        // With every field drawn, the form itself goes.
        if (forms && anyWidgetGone && keptWidgets == 0 && source.Catalog.Data.ContainsKey("AcroForm"))
        {
            var catalog = PdfDict.FromToken(source.Catalog);
            catalog["AcroForm"] = null;
            writer.Set(new PdfRef(source.RootReference.ObjectNumber, source.RootReference.Generation), catalog);
        }

        return new FlattenResult(fields + notes > 0 ? writer.Write() : source.Bytes, fields, notes, kept);
    }

    /// <summary>The page's resources (its own or inherited), as a dictionary to change.</summary>
    private static PdfDict Resources(PdfSource source, DictionaryToken page)
    {
        var holder = page;
        for (var depth = 0; depth < 32 && !holder.Data.ContainsKey("Resources"); depth++)
        {
            if (source.Get<DictionaryToken>(holder, "Parent") is not { } up)
            {
                return new PdfDict();
            }

            holder = up;
        }

        return source.Get<DictionaryToken>(holder, "Resources") is { } r ? PdfDict.FromToken(r) : new PdfDict();
    }

    /// <summary>The normal appearance (for the current state), as something to name in a page's resources.</summary>
    private static (PdfValue Reference, StreamToken Stream)? Appearance(PdfSource source, DictionaryToken annot, IncrementalWriter writer)
    {
        if (source.Get<DictionaryToken>(annot, "AP") is not { } ap || !ap.Data.TryGetValue("N", out var normal))
        {
            return null;
        }

        var token = normal;
        if (source.Resolve(normal) is DictionaryToken states)
        {
            var state = source.Get<NameToken>(annot, "AS")?.Data;
            if (state == null || !states.Data.TryGetValue(state, out var chosen))
            {
                return null;
            }

            token = chosen;
        }

        if (source.Resolve(token) is not StreamToken stream)
        {
            return null;
        }

        var isForm = stream.StreamDictionary.Data.GetValueOrDefault("Subtype") is NameToken { Data: "Form" };
        if (token is IndirectReferenceToken r && isForm)
        {
            return (new PdfRef(r.Data.ObjectNumber, r.Data.Generation), stream);
        }

        // A direct stream, or one missing its form subtype, is written again as a form object.
        var copy = (PdfStream)PdfValue.From(stream);
        copy.Dict.Name("Type", "XObject").Name("Subtype", "Form");
        return (writer.Add(copy), stream);
    }

    /// <summary>The matrix that puts the appearance's box onto the annotation's rectangle (ISO 32000, 12.5.5).</summary>
    private static string? Placement(PdfSource source, DictionaryToken annot, StreamToken appearance)
    {
        double[]? Numbers(IToken? token, int count) =>
            source.Resolve(token) is ArrayToken { Data.Count: var n } a && n >= count
                ? [.. a.Data.Take(count).Select(t => source.Resolve(t) is NumericToken x ? x.Double : 0)]
                : null;

        if (Numbers(annot.Data.GetValueOrDefault("Rect"), 4) is not { } rect || Numbers(appearance.StreamDictionary.Data.GetValueOrDefault("BBox"), 4) is not { } box)
        {
            return null;
        }

        var m = Numbers(appearance.StreamDictionary.Data.GetValueOrDefault("Matrix"), 6) ?? [1, 0, 0, 1, 0, 0];
        var corners = new[] { (box[0], box[1]), (box[2], box[1]), (box[0], box[3]), (box[2], box[3]) }
            .Select(p => (X: p.Item1 * m[0] + p.Item2 * m[2] + m[4], Y: p.Item1 * m[1] + p.Item2 * m[3] + m[5])).ToList();
        var (left, right) = (corners.Min(c => c.X), corners.Max(c => c.X));
        var (bottom, top) = (corners.Min(c => c.Y), corners.Max(c => c.Y));
        var (rl, rr) = (Math.Min(rect[0], rect[2]), Math.Max(rect[0], rect[2]));
        var (rb, rt) = (Math.Min(rect[1], rect[3]), Math.Max(rect[1], rect[3]));
        if (right - left < 1e-6 || top - bottom < 1e-6)
        {
            return null;
        }

        var sx = (rr - rl) / (right - left);
        var sy = (rt - rb) / (top - bottom);
        return string.Create(CultureInfo.InvariantCulture, $"{sx:0.######} 0 0 {sy:0.######} {rl - left * sx:0.###} {rb - bottom * sy:0.###}");
    }
}
