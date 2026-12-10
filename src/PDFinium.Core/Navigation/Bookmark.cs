using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Navigation;

/// <summary>
/// One entry in the document's bookmarks (its outline). Bookmarks never change in place: an
/// edit makes a new tree, which is what undo keeps.
/// </summary>
public sealed record Bookmark(string Title, int PageIndex, double? Top, IReadOnlyList<Bookmark> Children)
{
    /// <summary>Shows its children when the file is opened.</summary>
    public bool Open { get; init; }

    /// <summary>A web address it opens instead of going to a page.</summary>
    public string? Uri { get; init; }

    /// <summary>Its title's colour, 0xRRGGBB; null for the reader's usual colour.</summary>
    public uint? Color { get; init; }

    public bool Bold { get; init; }

    public bool Italic { get; init; }

    /// <summary>An action PDFinium doesn't edit (a script, another file), written back as it was.</summary>
    public IToken? KeptAction { get; init; }

    /// <summary>Where it goes, for a person: "Page 3", a web address, or "No page".</summary>
    public string TargetText => Uri ?? (PageIndex >= 0 ? $"Page {PageIndex + 1}" : KeptAction != null ? "An action" : "No page");
}

/// <summary>Bookmark trees, changed by path (the index at each level, top first).</summary>
public static class Outline
{
    public static Bookmark? At(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path)
    {
        Bookmark? found = null;
        var level = tree;
        foreach (var i in path)
        {
            if (i < 0 || i >= level.Count)
            {
                return null;
            }

            found = level[i];
            level = found.Children;
        }

        return found;
    }

    /// <summary>The tree with the list at <paramref name="parent"/> changed by <paramref name="change"/>.</summary>
    private static IReadOnlyList<Bookmark> Edit(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> parent, Func<List<Bookmark>, List<Bookmark>> change)
    {
        if (parent.Count == 0)
        {
            return change([.. tree]);
        }

        var list = tree.ToList();
        var i = parent[0];
        list[i] = list[i] with { Children = Edit(list[i].Children, [.. parent.Skip(1)], change) };
        return list;
    }

    public static IReadOnlyList<Bookmark> Replace(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path, Bookmark with) =>
        Edit(tree, [.. path.SkipLast(1)], l => { l[path[^1]] = with; return l; });

    public static IReadOnlyList<Bookmark> Insert(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path, Bookmark item) =>
        Edit(tree, [.. path.SkipLast(1)], l => { l.Insert(Math.Clamp(path[^1], 0, l.Count), item); return l; });

    public static IReadOnlyList<Bookmark> Remove(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path) =>
        Edit(tree, [.. path.SkipLast(1)], l => { l.RemoveAt(path[^1]); return l; });

    /// <summary>Moves a bookmark up (-1) or down (+1) among its brothers and sisters; the path it ends at.</summary>
    public static (IReadOnlyList<Bookmark> Tree, IReadOnlyList<int> Path) Move(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path, int step)
    {
        var item = At(tree, path)!;
        var to = path[^1] + step;
        var moved = Insert(Remove(tree, path), [.. path.SkipLast(1), to], item);
        return (moved, [.. path.SkipLast(1), to]);
    }

    /// <summary>Makes a bookmark the last child of the one above it.</summary>
    public static (IReadOnlyList<Bookmark> Tree, IReadOnlyList<int> Path) Indent(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path)
    {
        var item = At(tree, path)!;
        var above = At(tree, [.. path.SkipLast(1), path[^1] - 1])!;
        var abovePath = path.SkipLast(1).Append(path[^1] - 1).ToList();
        var removed = Remove(tree, path);
        var target = abovePath.Append(above.Children.Count).ToList();
        var result = Insert(removed, target, item);
        return (Replace(result, abovePath, At(result, abovePath)! with { Open = true }), target);
    }

    /// <summary>Makes a bookmark the next one after its parent.</summary>
    public static (IReadOnlyList<Bookmark> Tree, IReadOnlyList<int> Path) Outdent(IReadOnlyList<Bookmark> tree, IReadOnlyList<int> path)
    {
        var item = At(tree, path)!;
        var parentPath = path.SkipLast(1).ToList();
        var target = parentPath.SkipLast(1).Append(parentPath[^1] + 1).ToList();
        return (Insert(Remove(tree, path), target, item), target);
    }

    public static int Count(IReadOnlyList<Bookmark> tree) => tree.Sum(b => 1 + Count(b.Children));
}

/// <summary>Reads a file's bookmarks.</summary>
public static class OutlineReader
{
    public static IReadOnlyList<Bookmark> Read(PdfSource source)
    {
        var outlines = source.Get<DictionaryToken>(source.Catalog, "Outlines");
        if (outlines == null)
        {
            return [];
        }

        var pages = source.Pages.ToDictionary(p => p.Reference.ObjectNumber, p => p.Index);
        var seen = new HashSet<long>();
        return Level(source, outlines, pages, seen, 0);
    }

    private static List<Bookmark> Level(PdfSource source, DictionaryToken parent, Dictionary<long, int> pages, HashSet<long> seen, int depth)
    {
        var result = new List<Bookmark>();
        if (depth > 32 || !parent.Data.TryGetValue("First", out var first))
        {
            return result;
        }

        var next = first as IndirectReferenceToken;
        while (next != null && seen.Add(next.Data.ObjectNumber) && source.GetObject(next.Data) is DictionaryToken item)
        {
            result.Add(Item(source, item, pages, seen, depth));
            next = item.Data.TryGetValue("Next", out var n) ? n as IndirectReferenceToken : null;
        }

        return result;
    }

    private static Bookmark Item(PdfSource source, DictionaryToken item, Dictionary<long, int> pages, HashSet<long> seen, int depth)
    {
        var title = Text(source.Resolve(item.Data.GetValueOrDefault("Title"))).Trim();
        var (page, top) = (-1, (double?)null);
        string? uri = null;
        IToken? kept = null;
        if (item.Data.TryGetValue("Dest", out var dest))
        {
            (page, top) = Destination(source, dest, pages);
        }
        else if (source.Get<DictionaryToken>(item, "A") is { } action)
        {
            switch (source.Get<NameToken>(action, "S")?.Data)
            {
                case "GoTo" when action.Data.TryGetValue("D", out var d):
                    (page, top) = Destination(source, d, pages);
                    break;
                case "URI":
                    uri = Text(source.Resolve(action.Data.GetValueOrDefault("URI")));
                    break;
                default:
                    kept = item.Data["A"];
                    break;
            }
        }

        var flags = source.Get<NumericToken>(item, "F")?.Int ?? 0;
        var color = source.Get<ArrayToken>(item, "C")?.Data.Select(t => (source.Resolve(t) as NumericToken)?.Double ?? 0).ToArray();
        return new Bookmark(title.Length > 0 ? title : "Untitled", page, top, Level(source, item, pages, seen, depth + 1))
        {
            Open = (source.Get<NumericToken>(item, "Count")?.Int ?? 0) > 0,
            Uri = uri,
            KeptAction = kept,
            Italic = (flags & 1) != 0,
            Bold = (flags & 2) != 0,
            Color = color is { Length: 3 } && color.Any(c => c > 0)
                ? ((uint)Math.Round(Math.Clamp(color[0], 0, 1) * 255) << 16) | ((uint)Math.Round(Math.Clamp(color[1], 0, 1) * 255) << 8) | (uint)Math.Round(Math.Clamp(color[2], 0, 1) * 255)
                : null,
        };
    }

    /// <summary>A destination's page and top edge: an array, or a name looked up in the file's destinations.</summary>
    internal static (int Page, double? Top) Destination(PdfSource source, IToken? dest, Dictionary<long, int> pages)
    {
        var resolved = source.Resolve(dest);
        if (resolved is NameToken or StringToken)
        {
            resolved = Named(source, resolved is NameToken n ? n.Data : Text(resolved));
        }

        if (resolved is DictionaryToken withD)
        {
            resolved = source.Resolve(withD.Data.GetValueOrDefault("D"));
        }

        if (resolved is not ArrayToken { Data.Count: > 0 } array)
        {
            return (-1, null);
        }

        var page = array.Data[0] switch
        {
            IndirectReferenceToken r when pages.TryGetValue(r.Data.ObjectNumber, out var i) => i,
            NumericToken number when number.Int >= 0 && number.Int < pages.Count => number.Int,
            _ => -1,
        };
        var kind = array.Data.Count > 1 ? (source.Resolve(array.Data[1]) as NameToken)?.Data : null;
        var topAt = kind switch { "XYZ" => 3, "FitH" or "FitBH" => 2, _ => -1 };
        double? top = topAt > 0 && array.Data.Count > topAt && source.Resolve(array.Data[topAt]) is NumericToken t ? t.Double : null;
        return (page, top);
    }

    private static IToken? Named(PdfSource source, string name)
    {
        if (source.Get<DictionaryToken>(source.Catalog, "Dests") is { } old && old.Data.TryGetValue(name, out var found))
        {
            return source.Resolve(found);
        }

        var names = source.Get<DictionaryToken>(source.Catalog, "Names");
        var tree = names == null ? null : source.Get<DictionaryToken>(names, "Dests");
        return tree == null ? null : Lookup(source, tree, name, 0);
    }

    /// <summary>A name tree's value for <paramref name="key"/>.</summary>
    private static IToken? Lookup(PdfSource source, DictionaryToken node, string key, int depth)
    {
        if (depth > 32)
        {
            return null;
        }

        if (source.Get<ArrayToken>(node, "Names") is { } pairs)
        {
            for (var i = 0; i + 1 < pairs.Data.Count; i += 2)
            {
                if (Text(source.Resolve(pairs.Data[i])) == key)
                {
                    return source.Resolve(pairs.Data[i + 1]);
                }
            }
        }

        foreach (var kid in source.Get<ArrayToken>(node, "Kids")?.Data ?? [])
        {
            if (source.Resolve(kid) is DictionaryToken k && Lookup(source, k, key, depth + 1) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    internal static string Text(IToken? token) => token switch
    {
        StringToken s => s.Data,
        HexToken h => h.Data,
        NameToken n => n.Data,
        _ => "",
    };
}

/// <summary>Writes bookmarks as a new outline.</summary>
public static class OutlineWriter
{
    /// <summary>The outline's root object, or null when there are no bookmarks.</summary>
    public static PdfRef? Write(PdfSource source, IReadOnlyList<Bookmark> tree, IncrementalWriter writer)
    {
        if (tree.Count == 0)
        {
            return null;
        }

        var root = writer.Allocate();
        var (first, last) = Emit(source, tree, root, writer);
        writer.Set(root, new PdfDict().Name("Type", "Outlines").Set("First", first).Set("Last", last).Set("Count", new PdfNumber(Visible(tree), false)));
        return root;
    }

    /// <summary>How many bookmarks show below these when they are all as open as they are.</summary>
    private static int Visible(IReadOnlyList<Bookmark> level) => level.Count + level.Where(b => b.Open).Sum(b => Visible(b.Children));

    private static (PdfRef First, PdfRef Last) Emit(PdfSource source, IReadOnlyList<Bookmark> level, PdfRef parent, IncrementalWriter writer)
    {
        var refs = level.Select(_ => writer.Allocate()).ToList();
        for (var i = 0; i < level.Count; i++)
        {
            var b = level[i];
            var dict = new PdfDict().Set("Title", new PdfTextString(b.Title)).Set("Parent", parent);
            if (i > 0)
            {
                dict["Prev"] = refs[i - 1];
            }

            if (i + 1 < level.Count)
            {
                dict["Next"] = refs[i + 1];
            }

            if (b.Children.Count > 0)
            {
                var (first, last) = Emit(source, b.Children, refs[i], writer);
                dict["First"] = first;
                dict["Last"] = last;
                dict["Count"] = new PdfNumber(b.Open ? Visible(b.Children) : -Visible(b.Children), false);
            }

            if (b.Uri is { } uri)
            {
                dict["A"] = new PdfDict().Name("S", "URI").Set("URI", new PdfTextString(uri));
            }
            else if (b.PageIndex >= 0 && b.PageIndex < source.Pages.Count)
            {
                var page = source.Pages[b.PageIndex].Reference;
                PdfValue pageRef = new PdfRef(page.ObjectNumber, page.Generation);
                dict["Dest"] = b.Top is { } top
                    ? new PdfArray([pageRef, new PdfName("XYZ"), PdfNull.Instance, new PdfNumber(top), PdfNull.Instance])
                    : new PdfArray([pageRef, new PdfName("Fit")]);
            }
            else if (b.KeptAction != null)
            {
                dict["A"] = PdfValue.From(b.KeptAction);
            }

            if (b.Color is { } c)
            {
                dict["C"] = new PdfArray([new PdfNumber(((c >> 16) & 0xFF) / 255.0), new PdfNumber(((c >> 8) & 0xFF) / 255.0), new PdfNumber((c & 0xFF) / 255.0)]);
            }

            var flags = (b.Italic ? 1 : 0) | (b.Bold ? 2 : 0);
            if (flags != 0)
            {
                dict["F"] = new PdfNumber(flags, false);
            }

            writer.Set(refs[i], dict);
        }

        return (refs[0], refs[^1]);
    }
}
