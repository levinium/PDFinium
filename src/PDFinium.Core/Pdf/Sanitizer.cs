using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>What a sanitized copy leaves out, besides what it always drops.</summary>
[Flags]
public enum SanitizeParts
{
    None = 0,

    /// <summary>Title, author and the other document properties, and XMP metadata anywhere in the file.</summary>
    Properties = 1,

    /// <summary>JavaScript, and actions that open programs or import data.</summary>
    Scripts = 2,

    /// <summary>Files attached to the document or pinned to its pages.</summary>
    Attachments = 4,

    /// <summary>Comments and markup (form fields and links stay).</summary>
    Comments = 8,

    All = Properties | Scripts | Attachments | Comments,
}

/// <summary>The cleaned file, and what was found and taken out (in plain words).</summary>
public sealed record SanitizeResult(byte[] Bytes, IReadOnlyList<string> Removed);

/// <summary>
/// Writes a file whole without what it carries out of sight: always earlier saved versions,
/// objects nothing uses, page thumbnails and private data left by other programs; and, as asked,
/// properties and metadata, scripts, attached files and comments.
/// </summary>
internal static class Sanitizer
{
    private static readonly HashSet<string> RiskyActions = ["JavaScript", "Launch", "ImportData", "Rendition"];

    private static readonly HashSet<string> KeptAnnotations = ["Link", "Widget"];

    public static SanitizeResult Clean(byte[] bytes, SanitizeParts parts)
    {
        using var source = PdfSource.Open(bytes);
        var removed = new SortedSet<string>(StringComparer.Ordinal);
        long info = source.Trailer.Info is IndirectReferenceToken i ? i.Data.ObjectNumber : -1;

        PdfValue? Resolve(PdfValue? value)
        {
            if (value is not PdfRef r)
            {
                return value;
            }

            try
            {
                return PdfValue.From(source.GetObject(r.ToIndirect()));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return null;
            }
        }

        bool Risky(PdfValue? action) => Resolve(action) is PdfDict a && a["S"] is PdfName { Value: var kind } && RiskyActions.Contains(kind);

        void Drop(PdfDict d, string key, string what)
        {
            if (d[key] != null)
            {
                d[key] = null;
                removed.Add(what);
            }
        }

        // Keeps form fields and links; drops comments and file pins as asked.
        bool Keep(PdfValue entry)
        {
            var subtype = (Resolve(entry) as PdfDict)?["Subtype"] is PdfName n ? n.Value : "";
            if (subtype == "FileAttachment" && parts.HasFlag(SanitizeParts.Attachments))
            {
                removed.Add("Attached files");
                return false;
            }

            if (!KeptAnnotations.Contains(subtype) && parts.HasFlag(SanitizeParts.Comments))
            {
                removed.Add("Comments");
                return false;
            }

            return true;
        }

        void Clean(PdfValue value)
        {
            switch (value)
            {
                case PdfStream s:
                    Clean(s.Dict);
                    break;
                case PdfArray a:
                    a.Items.ForEach(Clean);
                    break;
                case PdfDict d:
                    Drop(d, "PieceInfo", "Private data left by other programs");
                    if (d["Type"] is PdfName { Value: "Page" })
                    {
                        Drop(d, "Thumb", "Page thumbnails");
                        if (Resolve(d["Annots"]) is PdfArray annots && (parts & (SanitizeParts.Comments | SanitizeParts.Attachments)) != 0)
                        {
                            var kept = annots.Items.Where(Keep).ToList();
                            d["Annots"] = kept.Count == 0 ? null : new PdfArray(kept);
                        }
                    }

                    if (parts.HasFlag(SanitizeParts.Properties))
                    {
                        Drop(d, "Metadata", "Title, author and other properties");
                    }

                    if (parts.HasFlag(SanitizeParts.Scripts))
                    {
                        Drop(d, "JavaScript", "Scripts and risky actions");
                        Drop(d, "JS", "Scripts and risky actions");
                        Drop(d, "AA", "Scripts and risky actions");
                        Drop(d, "XFA", "Scripts and risky actions");
                        foreach (var key in (string[])["OpenAction", "A", "Next", "PA"])
                        {
                            if (Risky(d[key]))
                            {
                                Drop(d, key, "Scripts and risky actions");
                            }
                        }
                    }

                    if (parts.HasFlag(SanitizeParts.Attachments))
                    {
                        Drop(d, "EmbeddedFiles", "Attached files");
                        Drop(d, "AF", "Attached files");
                    }

                    foreach (var entry in d.Entries.ToList())
                    {
                        Clean(entry.Value);
                    }

                    break;
            }
        }

        PdfValue Transform(long number, PdfValue value)
        {
            if (number == info && parts.HasFlag(SanitizeParts.Properties))
            {
                if (value is PdfDict { Entries: var entries } && entries.Any())
                {
                    removed.Add("Title, author and other properties");
                }

                return new PdfDict();
            }

            Clean(value);
            return value;
        }

        var output = PdfRewriter.Write(source, new Dictionary<long, PdfValue>(), null, Transform);
        return new SanitizeResult(output, [.. removed]);
    }
}
