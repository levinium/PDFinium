using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Forms;

public static partial class FormReader
{
    /// <summary>What a widget can take from the fields above it.</summary>
    private static readonly string[] FieldKeys = ["FT", "Ff", "DA", "Q", "V", "DV", "Opt", "AA", "TU", "MaxLen"];

    /// <summary>
    /// The file with every field's widgets made whole: each carries its field's full name, type,
    /// flags and value itself, and no link to a parent. Copying a page into another file (PDFium
    /// does) loses those links, so pages are copied from this; widgets that share a name are one
    /// field again on arrival (see <see cref="ReadOrphans"/>).
    /// </summary>
    public static byte[] Unlinked(PdfSource source)
    {
        var read = Read(source);
        var writer = new IncrementalWriter(source);
        var any = false;
        foreach (var node in Nodes(read.Roots).Where(n => n.IsTerminal))
        {
            var line = new List<SourceFieldNode>();
            for (var at = node; at != null; at = at.Parent)
            {
                line.Add(at);
            }

            foreach (var widgetRef in node.Widgets)
            {
                if (source.GetObject(widgetRef) is not DictionaryToken widget || (node.Parent == null && widgetRef.ObjectNumber == node.Reference.ObjectNumber))
                {
                    continue; // A top-level field and its one widget in one dictionary: whole already.
                }

                var dict = PdfDict.FromToken(widget);
                foreach (var key in FieldKeys.Where(k => !widget.Data.ContainsKey(k)))
                {
                    if (line.FirstOrDefault(n => n.Dict.Data.ContainsKey(key)) is { } from)
                    {
                        dict[key] = PdfValue.From(from.Dict.Data[key]);
                    }
                }

                dict["T"] = new PdfTextString(node.FullName);
                dict["Parent"] = null;
                dict["Kids"] = null;
                writer.Set(new PdfRef(widgetRef.ObjectNumber, widgetRef.Generation), dict);
                any = true;
            }
        }

        return any ? writer.Write() : source.Bytes;
    }
}
