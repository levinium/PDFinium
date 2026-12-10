using System.Security.Cryptography;
using System.Text;
using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Document;

/// <summary>
/// A file carried inside the PDF (an embedded file in the document's /EmbeddedFiles list).
/// Read ones keep their file specification as the file has it; added ones hold their bytes.
/// </summary>
public sealed record Attachment(string Name, string Description, long Size, DateTimeOffset? Modified)
{
    /// <summary>The file specification as written in the file (a reference or a dictionary); null for added ones.</summary>
    internal PdfValue? Spec { get; init; }

    /// <summary>An added file's bytes.</summary>
    internal byte[]? Data { get; init; }

    /// <summary>
    /// The page (from 0) whose file attachment pin carries it; null for the document's own list.
    /// A page's files are listed to save or open; they stay with their pin.
    /// </summary>
    public int? Page { get; init; }

    /// <summary>A page attachment's file specification, as read.</summary>
    internal DictionaryToken? PageSpec { get; init; }

    public bool IsAdded => Data != null;
}

/// <summary>Reads and writes the document's attached files.</summary>
public static class AttachmentIO
{
    public static IReadOnlyList<Attachment> Read(PdfSource source)
    {
        var result = new List<Attachment>();
        var names = source.Get<DictionaryToken>(source.Catalog, "Names");
        if (names != null && source.Get<DictionaryToken>(names, "EmbeddedFiles") is { } tree)
        {
            Walk(source, tree, result, 0);
        }

        // Files pinned to pages (file attachment annotations).
        for (var page = 0; page < source.Pages.Count; page++)
        {
            foreach (var entry in source.Get<ArrayToken>(source.Pages[page].Dict, "Annots")?.Data ?? [])
            {
                if (source.Resolve(entry) is DictionaryToken annot && source.Resolve(annot.Data.GetValueOrDefault("Subtype")) is NameToken { Data: "FileAttachment" }
                    && source.Resolve(annot.Data.GetValueOrDefault("FS")) is DictionaryToken spec && File(source, spec) != null)
                {
                    var found = FromSpec(source, "", spec);
                    var contents = Navigation.OutlineReader.Text(source.Resolve(annot.Data.GetValueOrDefault("Contents")));
                    result.Add(found with
                    {
                        Page = page,
                        PageSpec = spec,
                        Description = found.Description.Length > 0 ? found.Description : contents,
                    });
                }
            }
        }

        return result;
    }

    private static void Walk(PdfSource source, DictionaryToken node, List<Attachment> into, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        if (source.Get<ArrayToken>(node, "Names") is { } pairs)
        {
            for (var i = 0; i + 1 < pairs.Data.Count; i += 2)
            {
                var key = Navigation.OutlineReader.Text(source.Resolve(pairs.Data[i]));
                if (source.Resolve(pairs.Data[i + 1]) is DictionaryToken spec)
                {
                    into.Add(FromSpec(source, key, spec) with { Spec = PdfValue.From(pairs.Data[i + 1]) });
                }
            }
        }

        foreach (var kid in source.Get<ArrayToken>(node, "Kids")?.Data ?? [])
        {
            if (source.Resolve(kid) is DictionaryToken k)
            {
                Walk(source, k, into, depth + 1);
            }
        }
    }

    private static Attachment FromSpec(PdfSource source, string key, DictionaryToken spec)
    {
        string Text(string k) => Navigation.OutlineReader.Text(source.Resolve(spec.Data.GetValueOrDefault(k)));
        var name = new[] { Text("UF"), Text("F"), key }.FirstOrDefault(n => n.Length > 0) ?? "attachment";
        name = Path.GetFileName(name.Replace('\\', '/'));
        long size = 0;
        DateTimeOffset? modified = null;
        if (File(source, spec) is { } stream)
        {
            var p = source.Get<DictionaryToken>(stream.StreamDictionary, "Params");
            size = p != null && source.Resolve(p.Data.GetValueOrDefault("Size")) is NumericToken n ? n.Long : stream.Data.Length;
            modified = p == null ? null : DocumentInfoIO.ParseDate(Navigation.OutlineReader.Text(source.Resolve(p.Data.GetValueOrDefault("ModDate"))));
        }

        return new Attachment(name, Text("Desc"), size, modified);
    }

    private static StreamToken? File(PdfSource source, DictionaryToken spec)
    {
        var ef = source.Get<DictionaryToken>(spec, "EF");
        return ef == null ? null : source.Get<StreamToken>(ef, "UF") ?? source.Get<StreamToken>(ef, "F");
    }

    /// <summary>The attached file's bytes.</summary>
    /// <exception cref="InvalidDataException">It isn't there, or is compressed in a way PDFinium can't read.</exception>
    public static byte[] Bytes(PdfSource source, Attachment a)
    {
        if (a.Data != null)
        {
            return a.Data;
        }

        var spec = a.PageSpec ?? (a.Spec is PdfRef r ? source.GetObject(r.ToIndirect()) as DictionaryToken : FindDirect(source, a.Name));
        if (spec == null || File(source, spec) is not { } stream)
        {
            throw new InvalidDataException($"The file \"{a.Name}\" isn't in this PDF.");
        }

        var filter = source.Resolve(stream.StreamDictionary.Data.GetValueOrDefault("Filter"));
        if (filter is not (null or NameToken { Data: "FlateDecode" } or ArrayToken { Data: [] } or ArrayToken { Data: [NameToken { Data: "FlateDecode" }] }))
        {
            throw new InvalidDataException($"\"{a.Name}\" is stored in a way PDFinium can't unpack.");
        }

        return PdfStreams.Decode(stream);
    }

    private static DictionaryToken? FindDirect(PdfSource source, string name)
    {
        var names = source.Get<DictionaryToken>(source.Catalog, "Names");
        var tree = names == null ? null : source.Get<DictionaryToken>(names, "EmbeddedFiles");
        var found = new List<(string, DictionaryToken)>();
        void Walk(DictionaryToken node, int depth)
        {
            if (depth > 32)
            {
                return;
            }

            if (source.Get<ArrayToken>(node, "Names") is { } pairs)
            {
                for (var i = 0; i + 1 < pairs.Data.Count; i += 2)
                {
                    if (source.Resolve(pairs.Data[i + 1]) is DictionaryToken spec && FromSpec(source, "", spec).Name == name)
                    {
                        found.Add((name, spec));
                    }
                }
            }

            foreach (var kid in source.Get<ArrayToken>(node, "Kids")?.Data ?? [])
            {
                if (source.Resolve(kid) is DictionaryToken k)
                {
                    Walk(k, depth + 1);
                }
            }
        }

        if (tree != null)
        {
            Walk(tree, 0);
        }

        return found.Count > 0 ? found[0].Item2 : null;
    }

    /// <summary>A new attachment from a file's bytes, named after it.</summary>
    public static Attachment New(string name, byte[] data, string description = "") =>
        new(Path.GetFileName(name), description, data.LongLength, DateTimeOffset.Now) { Data = data };

    /// <summary>
    /// The catalog's /Names dictionary with <paramref name="attachments"/> as its /EmbeddedFiles
    /// (its other name trees kept); null when nothing is left in it.
    /// </summary>
    public static PdfValue? Names(PdfSource source, IReadOnlyList<Attachment> attachments, IncrementalWriter writer)
    {
        var names = source.Get<DictionaryToken>(source.Catalog, "Names") is { } old ? PdfDict.FromToken(old) : new PdfDict();
        attachments = [.. attachments.Where(a => a.Page == null)]; // Page files stay in their pins.
        if (attachments.Count == 0)
        {
            names["EmbeddedFiles"] = null;
        }
        else
        {
            var pairs = new PdfArray();
            foreach (var a in attachments.OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                pairs.Items.Add(new PdfTextString(a.Name));
                pairs.Items.Add(a.Spec ?? writer.Add(NewSpec(a, writer)));
            }

            names["EmbeddedFiles"] = new PdfDict().Set("Names", pairs);
        }

        return names.Entries.Any() ? names : null;
    }

    private static PdfDict NewSpec(Attachment a, IncrementalWriter writer)
    {
        var data = a.Data!;
        var file = new PdfDict()
            .Name("Type", "EmbeddedFile")
            .Name("Filter", "FlateDecode")
            .Set("Params", new PdfDict()
                .Set("Size", PdfNumber.Int(data.LongLength))
                .Set("ModDate", new PdfTextString(DocumentInfoIO.FormatDate(a.Modified ?? DateTimeOffset.Now)))
                .Set("CheckSum", new PdfHexString(MD5.HashData(data))));
        if (Mime(a.Name) is { } mime)
        {
            file.Name("Subtype", mime);
        }

        var stream = writer.Add(new PdfStream(file, PdfStreams.Compress(data)));
        var ascii = new string(a.Name.Select(c => c is >= ' ' and <= '~' ? c : '_').ToArray());
        var spec = new PdfDict()
            .Name("Type", "Filespec")
            .Set("F", new PdfTextString(ascii))
            .Set("UF", new PdfTextString(a.Name))
            .Set("EF", new PdfDict().Set("F", stream).Set("UF", stream));
        if (a.Description.Length > 0)
        {
            spec["Desc"] = new PdfTextString(a.Description);
        }

        return spec;
    }

    private static string? Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".xml" => "text/xml",
        ".json" => "application/json",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => null,
    };

    /// <summary>A name not yet used by <paramref name="taken"/>: "report.pdf", then "report (2).pdf", and so on.</summary>
    public static string Unique(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name))
        {
            return name;
        }

        var (stem, ext) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){ext}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
