using System.Globalization;
using System.Text;
using System.Xml.Linq;
using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Document;

/// <summary>The document's description: the four entries people type, and the ones the making program set.</summary>
public sealed record DocumentInfo
{
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Subject { get; init; } = "";

    /// <summary>Words to find the document by, as one line (usually separated by commas).</summary>
    public string Keywords { get; init; } = "";

    /// <summary>The program the document was first made in (read only).</summary>
    public string Creator { get; init; } = "";

    /// <summary>The program that wrote it as a PDF (read only).</summary>
    public string Producer { get; init; } = "";

    public DateTimeOffset? Created { get; init; }

    public DateTimeOffset? Modified { get; init; }

    /// <summary>Whether the typed entries are the same.</summary>
    public bool SameText(DocumentInfo other) =>
        Title == other.Title && Author == other.Author && Subject == other.Subject && Keywords == other.Keywords;
}

/// <summary>
/// Reads and writes the document's description: the trailer's /Info dictionary, and the XMP
/// metadata stream many readers show instead when it is there.
/// </summary>
public static class DocumentInfoIO
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace PdfNs = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    public static DocumentInfo Read(PdfSource source)
    {
        var info = source.Resolve(source.Trailer.Info) as DictionaryToken;
        string Text(string key) => info == null ? "" : Navigation.OutlineReader.Text(source.Resolve(info.Data.GetValueOrDefault(key))).Trim('\0').Trim();
        var result = new DocumentInfo
        {
            Title = Text("Title"), Author = Text("Author"), Subject = Text("Subject"), Keywords = Text("Keywords"),
            Creator = Text("Creator"), Producer = Text("Producer"),
            Created = ParseDate(Text("CreationDate")), Modified = ParseDate(Text("ModDate")),
        };

        // Fill gaps from the XMP: some files carry their description only there.
        if (Xml(source) is { } xmp)
        {
            string FromXmp(XName name) => xmp.Descendants(name).FirstOrDefault() is { } e
                ? (e.Descendants(Rdf + "li").FirstOrDefault()?.Value ?? e.Value).Trim()
                : "";
            result = result with
            {
                Title = result.Title.Length > 0 ? result.Title : FromXmp(Dc + "title"),
                Author = result.Author.Length > 0 ? result.Author : FromXmp(Dc + "creator"),
                Subject = result.Subject.Length > 0 ? result.Subject : FromXmp(Dc + "description"),
                Keywords = result.Keywords.Length > 0 ? result.Keywords : FromXmp(PdfNs + "Keywords"),
            };
        }

        return result;
    }

    /// <summary>
    /// Writes <paramref name="info"/>'s typed entries into the update: the /Info dictionary (its
    /// other entries kept, ModDate now) and, when the file has XMP that can be read, the same
    /// entries there.
    /// </summary>
    public static void Write(PdfSource source, DocumentInfo info, IncrementalWriter writer, Dictionary<string, PdfValue?> catalog)
    {
        var now = DateTimeOffset.Now;
        var dict = source.Resolve(source.Trailer.Info) is DictionaryToken old ? PdfDict.FromToken(old) : new PdfDict();
        void Put(string key, string value) => dict[key] = value.Length == 0 ? null : new PdfTextString(value);
        Put("Title", info.Title);
        Put("Author", info.Author);
        Put("Subject", info.Subject);
        Put("Keywords", info.Keywords);
        dict["ModDate"] = new PdfTextString(FormatDate(now));
        if (source.Trailer.Info is IndirectReferenceToken r)
        {
            writer.Set(new PdfRef(r.Data.ObjectNumber, r.Data.Generation), dict);
        }
        else
        {
            writer.Info = writer.Add(dict);
        }

        if (Xml(source) is { } xmp && source.Get<StreamToken>(source.Catalog, "Metadata") is { } stream)
        {
            var description = xmp.Descendants(Rdf + "Description").FirstOrDefault();
            if (description == null)
            {
                return;
            }

            void Alt(XName name, string value)
            {
                xmp.Descendants(name).ToList().ForEach(e => e.Remove());
                if (value.Length > 0)
                {
                    description.Add(new XElement(name, new XElement(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XmlNs + "lang", "x-default"), value))));
                }
            }

            void Simple(XName name, string value)
            {
                xmp.Descendants(name).ToList().ForEach(e => e.Remove());
                description.Attributes(name).ToList().ForEach(a => a.Remove());
                if (value.Length > 0)
                {
                    description.Add(new XElement(name, value));
                }
            }

            Alt(Dc + "title", info.Title);
            Alt(Dc + "description", info.Subject);
            xmp.Descendants(Dc + "creator").ToList().ForEach(e => e.Remove());
            if (info.Author.Length > 0)
            {
                description.Add(new XElement(Dc + "creator", new XElement(Rdf + "Seq", new XElement(Rdf + "li", info.Author))));
            }

            Simple(PdfNs + "Keywords", info.Keywords);
            Simple(Xmp + "ModifyDate", now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
            Simple(Xmp + "MetadataDate", now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));

            var packet = "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" + xmp.Root!.ToString(SaveOptions.DisableFormatting) + "\n<?xpacket end=\"w\"?>";
            var meta = PdfDict.FromToken(stream.StreamDictionary);
            meta["Filter"] = null;
            meta["DecodeParms"] = null;
            meta["Length"] = null;
            catalog["Metadata"] = writer.Add(new PdfStream(meta, Encoding.UTF8.GetBytes(packet)));
        }
    }

    /// <summary>The XMP metadata, when there is some PDFinium can read.</summary>
    private static XDocument? Xml(PdfSource source)
    {
        if (source.Get<StreamToken>(source.Catalog, "Metadata") is not { } stream)
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(PdfStreams.Decode(stream)).TrimStart('﻿');
            var start = text.IndexOf("<x:xmpmeta", StringComparison.Ordinal);
            if (start < 0)
            {
                start = text.IndexOf("<rdf:RDF", StringComparison.Ordinal);
            }

            var endTag = text.Contains("</x:xmpmeta>", StringComparison.Ordinal) ? "</x:xmpmeta>" : "</rdf:RDF>";
            var end = text.IndexOf(endTag, StringComparison.Ordinal);
            return start < 0 || end < 0 ? null : XDocument.Parse(text[start..(end + endTag.Length)]);
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A PDF date, such as D:20261209143000-05'00'.</summary>
    public static DateTimeOffset? ParseDate(string text)
    {
        var s = text.StartsWith("D:", StringComparison.Ordinal) ? text[2..] : text;
        if (s.Length < 4 || !s[..4].All(char.IsDigit))
        {
            return null;
        }

        int Part(int at, int length, int fallback) =>
            s.Length >= at + length && int.TryParse(s.AsSpan(at, length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        var offset = TimeSpan.Zero;
        if (s.Length > 14 && s[14] is '+' or '-')
        {
            var sign = s[14] == '-' ? -1 : 1;
            var hours = Part(15, 2, 0);
            var minutes = s.Length > 18 && s[17] == '\'' ? Part(18, 2, 0) : Part(17, 2, 0);
            offset = TimeSpan.FromMinutes(sign * (hours * 60 + minutes));
        }

        try
        {
            var (year, month) = (Math.Clamp(Part(0, 4, 1), 1, 9999), Math.Clamp(Part(4, 2, 1), 1, 12));
            var day = Math.Clamp(Part(6, 2, 1), 1, DateTime.DaysInMonth(year, month));
            return new DateTimeOffset(year, month, day, Math.Clamp(Part(8, 2, 0), 0, 23), Math.Clamp(Part(10, 2, 0), 0, 59), Math.Clamp(Part(12, 2, 0), 0, 59), offset);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string FormatDate(DateTimeOffset date)
    {
        var o = date.Offset;
        var sign = o < TimeSpan.Zero ? '-' : '+';
        o = o.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"D:{date:yyyyMMddHHmmss}{sign}{o.Hours:D2}'{o.Minutes:D2}'");
    }
}
