using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>
/// Writes a file whole, keeping only the objects still in use, so nothing removed from it can be
/// found in the bytes afterwards: not older versions of objects, nor objects nothing points to.
/// </summary>
internal static class PdfRewriter
{
    /// <summary>
    /// The file written whole after redacting <paramref name="pages"/>: on those pages the pictures
    /// and form objects their content no longer draws are dropped from their resources (pages
    /// sharing those resources keep what they draw), and their thumbnails go.
    /// </summary>
    public static byte[] Redacted(PdfSource source, IReadOnlySet<int> pages)
    {
        var overrides = new Dictionary<long, PdfValue>();
        PdfDict Editable(long number)
        {
            if (!overrides.TryGetValue(number, out var value))
            {
                overrides[number] = value = PdfValue.From(source.GetObject(new IndirectReference(number, 0)));
            }

            return value switch
            {
                PdfStream s => s.Dict,
                PdfDict d => d,
                _ => throw new InvalidDataException("A resource dictionary isn't a dictionary."),
            };
        }

        // Which names each XObject dictionary's users draw; null once a user's content can't be read.
        var used = new Dictionary<Owner, HashSet<string>?>();
        var touched = new HashSet<Owner>();
        foreach (var page in source.Pages)
        {
            if (OwnerOf(source, page) is not { } owner)
            {
                continue;
            }

            if (pages.Contains(page.Index))
            {
                touched.Add(owner);
            }

            var names = Drawn(source, page.Dict, XObjects(source, page.Dict));
            used[owner] = used.TryGetValue(owner, out var before) && (before == null || names == null) ? null
                : names == null ? null : [.. before ?? [], .. names];
        }

        foreach (var owner in touched)
        {
            if (used.GetValueOrDefault(owner) is not { } keep)
            {
                continue;
            }

            PdfDict dict = Editable(owner.Object);
            foreach (var key in owner.Keys)
            {
                if (dict[key] is not PdfDict inner)
                {
                    dict = null!;
                    break;
                }

                dict = inner;
            }

            if (dict == null)
            {
                continue;
            }

            foreach (var name in dict.Entries.Select(e => e.Key).Where(k => !keep.Contains(k)).ToList())
            {
                dict.Set(name, null);
            }
        }

        foreach (var page in source.Pages.Where(p => pages.Contains(p.Index) && p.Dict.Data.ContainsKey("Thumb")))
        {
            Editable(page.Reference.ObjectNumber).Set("Thumb", null);
        }

        return Write(source, overrides);
    }

    /// <summary>The object holding a page's XObject dictionary, and the keys leading to it there.</summary>
    private sealed record Owner(long Object, string Path)
    {
        public string[] Keys => Path.Length == 0 ? [] : Path.Split('/');
    }

    private static Owner? OwnerOf(PdfSource source, SourcePage page)
    {
        // The page's own resources, or the nearest ancestor's.
        var (holder, holderNumber) = (page.Dict, page.Reference.ObjectNumber);
        for (var depth = 0; depth < 32 && !holder.Data.ContainsKey("Resources"); depth++)
        {
            if (holder.Data.GetValueOrDefault("Parent") is not IndirectReferenceToken parent || source.GetObject(parent.Data) is not DictionaryToken up)
            {
                return null;
            }

            (holder, holderNumber) = (up, parent.Data.ObjectNumber);
        }

        var resourcesToken = holder.Data.GetValueOrDefault("Resources");
        var (resources, path, number) = resourcesToken is IndirectReferenceToken r
            ? (source.Resolve(r) as DictionaryToken, "", r.Data.ObjectNumber)
            : (resourcesToken as DictionaryToken, "Resources", holderNumber);
        if (resources == null)
        {
            return null;
        }

        return resources.Data.GetValueOrDefault("XObject") switch
        {
            IndirectReferenceToken x => new Owner(x.Data.ObjectNumber, ""),
            DictionaryToken => new Owner(number, path.Length == 0 ? "XObject" : path + "/XObject"),
            _ => null,
        };
    }

    private static DictionaryToken? XObjects(PdfSource source, DictionaryToken page)
    {
        var holder = page;
        for (var depth = 0; depth < 32 && !holder.Data.ContainsKey("Resources"); depth++)
        {
            if (source.Get<DictionaryToken>(holder, "Parent") is not { } up)
            {
                return null;
            }

            holder = up;
        }

        return source.Get<DictionaryToken>(holder, "Resources") is { } resources ? source.Get<DictionaryToken>(resources, "XObject") : null;
    }

    /// <summary>
    /// The names the page draws from its XObject dictionary, counting those drawn by its form
    /// objects that have no resources of their own; null when some content can't be read.
    /// </summary>
    private static HashSet<string>? Drawn(PdfSource source, DictionaryToken page, DictionaryToken? xobjects)
    {
        if (Readable(source, source.Resolve(page.Data.GetValueOrDefault("Contents"))) is not { } content)
        {
            return null;
        }

        var names = ContentMarks.DrawnObjects(content);
        var queue = new Queue<string>(names);
        while (queue.Count > 0 && xobjects != null)
        {
            if (source.Get<StreamToken>(xobjects, queue.Dequeue()) is not { } form
                || form.StreamDictionary.Data.GetValueOrDefault("Subtype") is not NameToken { Data: "Form" }
                || form.StreamDictionary.Data.ContainsKey("Resources"))
            {
                continue;
            }

            if (Readable(source, form) is not { } inner)
            {
                return null;
            }

            foreach (var n in ContentMarks.DrawnObjects(inner).Where(names.Add))
            {
                queue.Enqueue(n);
            }
        }

        return names;
    }

    /// <summary>Content bytes, decoded; null when a stream uses a filter other than FlateDecode.</summary>
    private static byte[]? Readable(PdfSource source, IToken? contents)
    {
        var streams = contents switch
        {
            StreamToken s => [s],
            ArrayToken a => a.Data.Select(source.Resolve).OfType<StreamToken>().ToList(),
            _ => new List<StreamToken>(),
        };
        var all = new MemoryStream();
        foreach (var s in streams)
        {
            var filter = source.Resolve(s.StreamDictionary.Data.GetValueOrDefault("Filter"));
            if (filter is not (null or NameToken { Data: "FlateDecode" } or ArrayToken { Data: [] } or ArrayToken { Data: [NameToken { Data: "FlateDecode" }] }))
            {
                return null;
            }

            try
            {
                all.Write(PdfStreams.Decode(s));
                all.WriteByte((byte)' ');
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        return all.ToArray();
    }

    /// <summary>
    /// The file written whole: every object reachable from the trailer's /Root and /Info, as it is
    /// now (or as <paramref name="overrides"/> has it), under its own number, with a plain xref table.
    /// </summary>
    public static byte[] Write(PdfSource source, IReadOnlyDictionary<long, PdfValue> overrides, StandardSecurity? security = null, Func<long, PdfValue, PdfValue>? transform = null)
    {
        var trailer = source.Trailer;
        var values = new SortedDictionary<long, (int Generation, PdfValue Value)>();
        var queue = new Queue<PdfRef>();
        void Reach(PdfValue value)
        {
            switch (value)
            {
                case PdfRef r when !values.ContainsKey(r.Number):
                    values[r.Number] = (r.Generation, PdfNull.Instance);
                    queue.Enqueue(r);
                    break;
                case PdfArray a:
                    a.Items.ForEach(Reach);
                    break;
                case PdfStream s:
                    Reach(s.Dict);
                    break;
                case PdfDict d:
                    foreach (var e in d.Entries)
                    {
                        Reach(e.Value);
                    }

                    break;
            }
        }

        var root = new PdfRef(trailer.Root.ObjectNumber, trailer.Root.Generation);
        PdfRef? info = trailer.Info is IndirectReferenceToken i ? new PdfRef(i.Data.ObjectNumber, i.Data.Generation) : null;
        Reach(root);
        if (info != null)
        {
            Reach(info);
        }

        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            PdfValue value;
            if (overrides.TryGetValue(r.Number, out var replaced))
            {
                value = replaced;
            }
            else
            {
                try
                {
                    value = PdfValue.From(source.GetObject(r.ToIndirect()));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    value = PdfNull.Instance; // An object the file points to but doesn't hold.
                }
            }

            if (transform != null)
            {
                value = transform(r.Number, value);
            }

            values[r.Number] = (r.Generation, value);
            Reach(value);
        }

        var size = values.Count == 0 ? 1 : values.Keys.Max() + 1;
        PdfRef? encryptRef = null;
        if (security != null)
        {
            foreach (var number in values.Keys.ToList())
            {
                var (generation, value) = values[number];
                values[number] = (generation, Encrypted(value, number, generation, security));
            }

            encryptRef = new PdfRef(size);
            values[size] = (0, security.Dict);
            size++;
        }

        var output = new MemoryStream();
        Ascii(output, security?.Revision >= 5 ? "%PDF-2.0\n%" : "%PDF-1.7\n%");
        output.Write([0xE2, 0xE3, 0xCF, 0xD3]);
        Ascii(output, "\n");
        var offsets = new Dictionary<long, (long Offset, int Generation)>();
        foreach (var (number, (generation, value)) in values)
        {
            offsets[number] = (output.Position, generation);
            Ascii(output, $"{number} {generation} obj\n");
            value.WriteTo(output);
            Ascii(output, "\nendobj\n");
        }

        var xref = output.Position;
        var table = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {size}\n0000000000 65535 f\r\n"));
        for (long n = 1; n < size; n++)
        {
            table.Append(offsets.TryGetValue(n, out var at)
                ? string.Create(CultureInfo.InvariantCulture, $"{at.Offset:D10} {at.Generation:D5} n\r\n")
                : "0000000000 00001 f\r\n");
        }

        Ascii(output, table.ToString());
        var trailerDict = new PdfDict().Set("Size", PdfNumber.Int(size)).Set("Root", root);
        if (info != null)
        {
            trailerDict.Set("Info", info);
        }

        if (security != null)
        {
            trailerDict.Set("Encrypt", encryptRef!);
            if (security.FileId.Length > 0)
            {
                trailerDict.Set("ID", PdfArray.Of(new PdfHexString(security.FileId), new PdfHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))));
            }
        }
        else if (trailer.Identifier is { Count: > 0 } id)
        {
            trailerDict.Set("ID", new PdfArray([.. id.Select(PdfValue.From)]));
        }

        Ascii(output, "trailer\n");
        trailerDict.WriteTo(output);
        Ascii(output, string.Create(CultureInfo.InvariantCulture, $"\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    /// <summary>The file written whole and protected with <paramref name="security"/>.</summary>
    public static byte[] Encrypted(PdfSource source, StandardSecurity security) => Write(source, new Dictionary<long, PdfValue>(), security);

    /// <summary>An object with its strings and stream data encrypted for object <paramref name="number"/>.</summary>
    private static PdfValue Encrypted(PdfValue value, long number, int generation, StandardSecurity security)
    {
        switch (value)
        {
            case PdfRawString s:
                return new PdfHexString(security.EncryptString(number, generation, s.Bytes));
            case PdfHexString h:
                return new PdfHexString(security.EncryptString(number, generation, h.Bytes));
            case PdfTextString t:
                return new PdfHexString(security.EncryptString(number, generation, t.Encoded()));
            case PdfArray a:
                return new PdfArray([.. a.Items.Select(i => Encrypted(i, number, generation, security))]);
            case PdfStream st:
            {
                var type = (st.Dict["Type"] as PdfName)?.Value;
                var dict = (PdfDict)Encrypted(st.Dict, number, generation, security);
                var plain = type == "XRef" || (type == "Metadata" && !security.EncryptMetadata);
                return new PdfStream(dict, plain ? st.Data : security.EncryptStream(number, generation, st.Data));
            }

            case PdfDict d:
            {
                var copy = new PdfDict();
                foreach (var (key, item) in d.Entries)
                {
                    copy[key] = Encrypted(item, number, generation, security);
                }

                return copy;
            }

            default:
                return value;
        }
    }

    private static void Ascii(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));
}
