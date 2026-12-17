using System.Text.RegularExpressions;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Forms;

/// <summary>A field node from the file's AcroForm tree.</summary>
public sealed class SourceFieldNode
{
    public required IndirectReference Reference { get; init; }
    public required DictionaryToken Dict { get; init; }
    public required string FullName { get; init; }
    public SourceFieldNode? Parent { get; init; }
    public List<SourceFieldNode> Children { get; } = [];

    /// <summary>Widget annotations of a terminal field (the field itself when merged).</summary>
    public List<IndirectReference> Widgets { get; } = [];

    public bool IsTerminal { get; set; }

    /// <summary>False for fields PDFinium leaves exactly as they are (push buttons, signed signatures).</summary>
    public bool Editable { get; set; }
}

/// <summary>What the reader found: editable fields as the model, plus the tree the writer needs.</summary>
public sealed record FormReadResult(
    List<FormField> Fields,
    List<SourceFieldNode> Roots,
    int KeptFieldCount,
    bool HasXfa)
{
    /// <summary>
    /// Widgets on the pages that no field of the form owns, such as those a copied or inserted
    /// page brings with it. They are read as new fields; saving takes these widgets off their
    /// pages and writes the fields into the form in their place.
    /// </summary>
    public IReadOnlyList<long> Orphans { get; init; } = [];

    /// <summary>
    /// Fields with scripts PDFinium doesn't run: calculations, checks and formats (other than the
    /// date formats it understands), which Acrobat runs as the form is filled.
    /// </summary>
    public int ScriptedFieldCount { get; init; }
}

/// <summary>Reads a file's AcroForm into <see cref="FormField"/>s.</summary>
public static partial class FormReader
{
    private const int FlagReadOnly = 1;
    private const int FlagRequired = 1 << 1;
    private const int FlagMultiline = 1 << 12;
    private const int FlagRadio = 1 << 15;
    private const int FlagPushButton = 1 << 16;
    private const int FlagCombo = 1 << 17;

    public static FormReadResult Read(PdfSource source)
    {
        var fields = new List<FormField>();
        var roots = new List<SourceFieldNode>();
        var acroForm = source.Get<DictionaryToken>(source.Catalog, "AcroForm");
        var top = acroForm == null ? null : source.Get<ArrayToken>(acroForm, "Fields");
        var hasXfa = acroForm?.Data.ContainsKey("XFA") == true;
        var widgetPage = new Dictionary<long, (int Page, int Order)>();
        foreach (var page in source.Pages)
        {
            if (source.Get<ArrayToken>(page.Dict, "Annots") is { } annots)
            {
                var order = 0;
                foreach (var a in annots.Data.OfType<IndirectReferenceToken>())
                {
                    widgetPage.TryAdd(a.Data.ObjectNumber, (page.Index, order++));
                }
            }
        }

        var seen = new HashSet<long>();
        var kept = 0;
        var ordered = new List<(int Page, int Order, FormField Field)>();
        foreach (var r in top?.Data.OfType<IndirectReferenceToken>() ?? [])
        {
            var node = Walk(source, r.Data, null, new Inherited(), seen, widgetPage, ordered, ref kept);
            if (node != null)
            {
                roots.Add(node);
            }
        }

        var orphans = ReadOrphans(source, roots, widgetPage, ordered);

        // Tab order as the file has it: page by page, in each page's annotation order.
        fields.AddRange(ordered.OrderBy(o => o.Page).ThenBy(o => o.Order).Select(o => o.Field));
        var scripted = Nodes(roots).Count(n => n.IsTerminal && HasScriptsNotRun(source, n));
        return new FormReadResult(fields, roots, kept, hasXfa) { Orphans = orphans, ScriptedFieldCount = scripted };
    }

    private static IEnumerable<SourceFieldNode> Nodes(IEnumerable<SourceFieldNode> nodes) => nodes.SelectMany(n => Nodes(n.Children).Prepend(n));

    /// <summary>
    /// Fields for the widgets no field owns. Widgets that were one field stay one (a radio
    /// group's buttons); a name the form already uses gets a number on the end, so a copied
    /// page's fields are filled in apart from the originals.
    /// </summary>
    private static List<long> ReadOrphans(PdfSource source, List<SourceFieldNode> roots, Dictionary<long, (int Page, int Order)> widgetPage, List<(int, int, FormField)> output)
    {
        var owned = Nodes(roots).SelectMany(n => n.Widgets.Select(w => w.ObjectNumber).Append(n.Reference.ObjectNumber)).ToHashSet();
        var used = Nodes(roots).Select(n => n.FullName).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
        // Each widget with the line of fields above it, top first; widgets of one name are one field.
        var groups = new Dictionary<string, (List<DictionaryToken> Chain, List<IndirectReference> Widgets)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var page in source.Pages)
        {
            foreach (var a in source.Get<ArrayToken>(page.Dict, "Annots")?.Data.OfType<IndirectReferenceToken>() ?? [])
            {
                if (owned.Contains(a.Data.ObjectNumber) || source.GetObject(a.Data) is not DictionaryToken w
                    || source.Get<NameToken>(w, "Subtype")?.Data != "Widget")
                {
                    continue;
                }

                var chain = new List<DictionaryToken> { w };
                var guard = new HashSet<long> { a.Data.ObjectNumber };
                var at = w;
                while (at.Data.TryGetValue("Parent", out var up) && up is IndirectReferenceToken upRef && guard.Add(upRef.Data.ObjectNumber)
                    && source.GetObject(upRef.Data) is DictionaryToken parent && !parent.Data.ContainsKey("Subtype"))
                {
                    chain.Insert(0, parent);
                    at = parent;
                }

                var key = string.Join(".", chain.Select(d => source.Get<StringToken>(d, "T")?.Data).OfType<string>());
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = (chain, []);
                    order.Add(key);
                }

                group.Widgets.Add(a.Data);
            }
        }

        var orphans = new List<long>();
        foreach (var key in order)
        {
            var (chain, widgets) = groups[key];
            var inherited = new Inherited();
            foreach (var d in chain)
            {
                inherited = inherited with
                {
                    FieldType = source.Get<NameToken>(d, "FT")?.Data ?? inherited.FieldType,
                    Flags = source.Get<NumericToken>(d, "Ff")?.Int ?? inherited.Flags,
                    Da = source.Get<StringToken>(d, "DA")?.Data ?? inherited.Da,
                    Q = source.Get<NumericToken>(d, "Q")?.Int ?? inherited.Q,
                    V = d.Data.TryGetValue("V", out var v) ? source.Resolve(v) : inherited.V,
                    Dv = d.Data.TryGetValue("DV", out var dv) ? source.Resolve(dv) : inherited.Dv,
                    Opt = source.Get<ArrayToken>(d, "Opt") ?? inherited.Opt,
                    Aa = source.Get<DictionaryToken>(d, "AA") ?? inherited.Aa,
                };
            }

            var fieldRef = widgets[0];
            var name = Unused(key.Length > 0 ? key : "Field", used);
            var node = new SourceFieldNode { Reference = fieldRef, Dict = chain[^1], FullName = name, IsTerminal = true };
            node.Widgets.AddRange(widgets);
            if (MakeFields(source, node, inherited, widgetPage) is not { } made)
            {
                continue; // A push button or a signed signature: left on the page as it is.
            }

            used.Add(name);
            foreach (var (_, _, f) in made)
            {
                f.OriginalName = null;
            }

            output.AddRange(made);
            orphans.AddRange(widgets.Select(w => w.ObjectNumber));
        }

        return orphans;
    }

    /// <summary><paramref name="name"/>, or with the next free number on the end; never the start of a name in use, nor in use's.</summary>
    private static string Unused(string name, HashSet<string> used)
    {
        bool Clashes(string n) => used.Any(u => u == n || u.StartsWith(n + ".", StringComparison.Ordinal) || n.StartsWith(u + ".", StringComparison.Ordinal));
        if (!Clashes(name))
        {
            return name;
        }

        var stem = name.TrimEnd("0123456789".ToCharArray());
        stem = stem.Length == 0 || stem.EndsWith('.') ? stem + "Field" : stem;
        for (var i = 2; ; i++)
        {
            if (!Clashes(stem + i))
            {
                return stem + i;
            }
        }
    }

    private sealed record Inherited(string? FieldType = null, int Flags = 0, string? Da = null, int? Q = null, IToken? V = null, IToken? Dv = null, ArrayToken? Opt = null, DictionaryToken? Aa = null);

    private static SourceFieldNode? Walk(
        PdfSource source,
        IndirectReference reference,
        SourceFieldNode? parent,
        Inherited inherited,
        HashSet<long> seen,
        Dictionary<long, (int Page, int Order)> widgetPage,
        List<(int, int, FormField)> output,
        ref int kept)
    {
        if (!seen.Add(reference.ObjectNumber) || source.GetObject(reference) is not DictionaryToken dict)
        {
            return null;
        }

        var partial = source.Get<StringToken>(dict, "T")?.Data;
        var fullName = parent == null || parent.FullName.Length == 0 ? partial ?? "" : partial == null ? parent.FullName : parent.FullName + "." + partial;
        var here = inherited with
        {
            FieldType = source.Get<NameToken>(dict, "FT")?.Data ?? inherited.FieldType,
            Flags = source.Get<NumericToken>(dict, "Ff")?.Int ?? inherited.Flags,
            Da = source.Get<StringToken>(dict, "DA")?.Data ?? inherited.Da,
            Q = source.Get<NumericToken>(dict, "Q")?.Int ?? inherited.Q,
            V = dict.Data.TryGetValue("V", out var v) ? source.Resolve(v) : inherited.V,
            Dv = dict.Data.TryGetValue("DV", out var dv) ? source.Resolve(dv) : inherited.Dv,
            Opt = source.Get<ArrayToken>(dict, "Opt") ?? inherited.Opt,
            Aa = source.Get<DictionaryToken>(dict, "AA") ?? inherited.Aa,
        };

        var node = new SourceFieldNode { Reference = reference, Dict = dict, FullName = fullName, Parent = parent };
        var kids = source.Get<ArrayToken>(dict, "Kids")?.Data.OfType<IndirectReferenceToken>().ToList() ?? [];
        var kidFields = kids.Where(k => source.GetObject(k.Data) is DictionaryToken kd && kd.Data.ContainsKey("T")).ToList();

        if (kidFields.Count > 0)
        {
            foreach (var k in kidFields)
            {
                if (Walk(source, k.Data, node, here, seen, widgetPage, output, ref kept) is { } child)
                {
                    node.Children.Add(child);
                }
            }

            return node;
        }

        node.IsTerminal = true;
        if (kids.Count == 0)
        {
            node.Widgets.Add(reference);
        }
        else
        {
            node.Widgets.AddRange(kids.Select(k => k.Data));
        }

        var made = MakeFields(source, node, here, widgetPage);
        node.Editable = made != null;
        if (made == null)
        {
            kept++;
        }
        else
        {
            output.AddRange(made);
        }

        return node;
    }

    private static List<(int, int, FormField)>? MakeFields(PdfSource source, SourceFieldNode node, Inherited at, Dictionary<long, (int Page, int Order)> widgetPage)
    {
        var flags = at.Flags;
        FieldKind kind;
        switch (at.FieldType)
        {
            case "Tx":
                kind = DateFormatOf(source, at.Aa) != null ? FieldKind.Date : FieldKind.Text;
                break;
            case "Btn" when (flags & FlagPushButton) != 0:
                return null;
            case "Btn":
                kind = (flags & FlagRadio) != 0 ? FieldKind.Radio : FieldKind.CheckBox;
                break;
            case "Ch":
                kind = (flags & FlagCombo) != 0 ? FieldKind.Dropdown : FieldKind.ListBox;
                break;
            case "Sig" when at.V != null:
                return null; // Already signed: rewriting it would invalidate the signature.
            case "Sig":
                kind = FieldKind.Signature;
                break;
            default:
                return null;
        }

        var (font, size) = ParseDa(at.Da);
        var value = TextOf(at.V);
        var result = new List<(int, int, FormField)>();
        foreach (var widgetRef in node.Widgets)
        {
            if (source.GetObject(widgetRef) is not DictionaryToken w || source.Rect(source.Get<ArrayToken>(w, "Rect")) is not { } rect)
            {
                continue;
            }

            var (page, order) = PageOf(source, w, widgetRef, widgetPage);
            if (page < 0)
            {
                continue;
            }

            var mk = source.Get<DictionaryToken>(w, "MK");
            var field = new FormField
            {
                OriginalName = node.FullName,
                Name = node.FullName,
                Kind = kind,
                PageIndex = page,
                Rect = rect,
                Tooltip = source.Get<StringToken>(node.Dict, "TU")?.Data ?? "",
                Required = (flags & FlagRequired) != 0,
                ReadOnly = (flags & FlagReadOnly) != 0,
                Font = font,
                FontSize = size,
                Align = at.Q switch { 1 => TextAlign.Center, 2 => TextAlign.Right, _ => TextAlign.Left },
                Multiline = (flags & FlagMultiline) != 0,
                MaxLength = source.Get<NumericToken>(node.Dict, "MaxLen")?.Int ?? 0,
                ShowBorder = mk != null && source.Get<ArrayToken>(mk, "BC") is { Data.Count: > 0 },
                // A check box's or radio button's style: the first character of its caption, as Acrobat and Chrome read it.
                Mark = kind is FieldKind.CheckBox or FieldKind.Radio && mk != null && source.Get<StringToken>(mk, "CA")?.Data is { Length: > 0 } ca
                    && FormField.Marks.Contains(ca[0]) ? ca[0] : '\0',
            };

            if (kind == FieldKind.Date)
            {
                field.DateFormat = DateFormatOf(source, at.Aa)!;
            }

            if (kind is FieldKind.CheckBox or FieldKind.Radio)
            {
                var on = OnState(source, w) ?? "Yes";
                field.ExportValue = on;
                var state = (at.V as NameToken)?.Data ?? source.Get<NameToken>(w, "AS")?.Data;
                field.Value = state == on ? on : "";
                field.DefaultValue = (at.Dv as NameToken)?.Data == on ? on : "";
                if (kind == FieldKind.Radio)
                {
                    field.GroupBox = source.Rect(source.Get<ArrayToken>(w, FormWriter.GroupBoxKey));
                }
            }
            else
            {
                field.Value = value;
                field.DefaultValue = TextOf(at.Dv);
            }

            if (kind == FieldKind.Signature && source.Get<BooleanToken>(w, FormWriter.SignedKey) is { Data: true })
            {
                field.SignatureImage = PDFinium.Core.Annotations.CommentReader.ReadImage(source, w);
            }
            else if (kind == FieldKind.Signature && source.Get<DictionaryToken>(w, "AP") is { } ap
                && ap.Data.TryGetValue("N", out var normal) && normal is IndirectReferenceToken look)
            {
                field.FileLook = new FileAppearance(look.Data.ObjectNumber, look.Data.Generation,
                    Math.Abs(rect.Right - rect.Left), Math.Abs(rect.Top - rect.Bottom), field.ShowBorder);
            }

            if (kind is FieldKind.Dropdown or FieldKind.ListBox && at.Opt != null)
            {
                foreach (var o in at.Opt.Data.Select(source.Resolve))
                {
                    var text = o is ArrayToken pair && pair.Data.Count > 0 ? TextOf(source.Resolve(pair.Data[0])) : TextOf(o);
                    field.Options.Add(text);
                }
            }

            result.Add((page, order, field));
        }

        return result;
    }

    private static (int Page, int Order) PageOf(PdfSource source, DictionaryToken widget, IndirectReference reference, Dictionary<long, (int Page, int Order)> widgetPage)
    {
        if (widgetPage.TryGetValue(reference.ObjectNumber, out var found))
        {
            return found;
        }

        if (widget.Data.TryGetValue("P", out var p) && p is IndirectReferenceToken pr)
        {
            var page = source.Pages.FirstOrDefault(sp => sp.Reference.ObjectNumber == pr.Data.ObjectNumber);
            if (page != null)
            {
                return (page.Index, int.MaxValue);
            }
        }

        return (-1, 0);
    }

    private static string? OnState(PdfSource source, DictionaryToken widget)
    {
        var ap = source.Get<DictionaryToken>(widget, "AP");
        var normal = ap == null ? null : source.Get<DictionaryToken>(ap, "N");
        return normal?.Data.Keys.FirstOrDefault(k => k != "Off");
    }

    private static string TextOf(IToken? token) => token switch
    {
        StringToken s => s.Data,
        HexToken h => h.Data,
        NameToken n => n.Data,
        ArrayToken a when a.Data.Count > 0 => TextOf(a.Data[0]),
        _ => "",
    };

    public static (FieldFont Font, double Size) ParseDa(string? da)
    {
        if (da == null)
        {
            return (FieldFont.Helvetica, 0);
        }

        var match = DaFont().Match(da);
        if (!match.Success)
        {
            return (FieldFont.Helvetica, 0);
        }

        var size = double.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 0;
        return (FontMetrics.FromResourceName(match.Groups[1].Value), size);
    }

    internal static string? DateFormatOf(PdfSource source, DictionaryToken? aa)
    {
        if (aa == null)
        {
            return null;
        }

        foreach (var key in new[] { "F", "K" })
        {
            if (ScriptOf(source, aa, key) is { } text && DateScript().Match(text) is { Success: true } m)
            {
                return m.Groups[1].Value;
            }
        }

        return null;
    }

    /// <summary>The JavaScript of one of a field's additional actions, or null.</summary>
    private static string? ScriptOf(PdfSource source, DictionaryToken aa, string key)
    {
        var action = source.Get<DictionaryToken>(aa, key);
        var js = action == null ? null : source.Resolve(action.Data.GetValueOrDefault("JS"));
        return js switch
        {
            StringToken s => s.Data,
            StreamToken st => System.Text.Encoding.Latin1.GetString(PdfStreams.Decode(st)),
            _ => null,
        };
    }

    /// <summary>
    /// Whether the field (or the field above it it inherits from) calculates, checks, or formats
    /// its value with a script PDFinium doesn't run. Date formats don't count: PDFinium keeps them.
    /// </summary>
    private static bool HasScriptsNotRun(PdfSource source, SourceFieldNode node)
    {
        DictionaryToken? aa = null;
        for (var n = node; n != null && aa == null; n = n.Parent)
        {
            aa = source.Get<DictionaryToken>(n.Dict, "AA");
        }

        if (aa == null)
        {
            return false;
        }

        foreach (var key in new[] { "C", "V", "F", "K" })
        {
            var text = ScriptOf(source, aa, key);
            if (string.IsNullOrWhiteSpace(text) || (key is "F" or "K" && DateScript().IsMatch(text)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    [GeneratedRegex(@"/([^\s/]+)\s+([\d.]+)\s+Tf")]
    private static partial Regex DaFont();

    [GeneratedRegex(@"AFDate_\w+Ex\(\s*""([^""]+)""")]
    private static partial Regex DateScript();
}
