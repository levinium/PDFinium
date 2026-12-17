using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Forms;

/// <summary>
/// Writes the form model back into the file as a standard AcroForm, as an incremental update.
///
/// Fields read from the file that PDFinium can edit are replaced as a whole by the model; fields
/// it leaves alone (push buttons, signed signatures, unknown kinds) and every non-form annotation
/// stay exactly as they were. Every new widget carries appearance streams, so viewers that ignore
/// NeedAppearances (macOS Preview) show it correctly.
/// </summary>
public static class FormWriter
{
    private const int FlagReadOnly = 1;
    private const int FlagRequired = 1 << 1;
    private const int FlagMultiline = 1 << 12;
    private const int FlagNoToggleToOff = 1 << 14;
    private const int FlagRadio = 1 << 15;
    private const int FlagCombo = 1 << 17;

    /// <summary>Flag bits the model owns; other bits read from the file (comb, password...) are kept.</summary>
    private const int ModelledFlags = FlagReadOnly | FlagRequired | FlagMultiline | FlagNoToggleToOff | FlagRadio | (1 << 16) | FlagCombo;

    private static readonly string[] OurFonts = ["Helv", "TiRo", "Cour", "ZaDb"];

    /// <summary>Problems that would stop the form from saving, in words for the user.</summary>
    public static List<string> Validate(IReadOnlyList<FormField> fields)
    {
        var problems = new List<string>();
        var kinds = new Dictionary<string, FieldKind>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            var name = f.Name.Trim();
            if (name.Length == 0)
            {
                problems.Add("Every field needs a name.");
                continue;
            }

            if (name.Split('.').Any(p => p.Length == 0))
            {
                problems.Add($"\"{name}\" has an empty part between dots.");
            }

            if (kinds.TryGetValue(name, out var kind) && kind != f.Kind)
            {
                problems.Add($"\"{name}\" is used by fields of different types. Rename one of them.");
            }

            kinds.TryAdd(name, f.Kind);
            if (f.Kind is FieldKind.CheckBox or FieldKind.Radio && f.ExportValue.Trim().Length == 0)
            {
                problems.Add($"\"{name}\" needs an export value.");
            }
        }

        foreach (var name in kinds.Keys)
        {
            if (kinds.Keys.Any(other => other.StartsWith(name + ".", StringComparison.Ordinal)))
            {
                problems.Add($"\"{name}\" is a field and also the start of another field's name. Rename one of them.");
            }
        }

        return [.. problems.Distinct()];
    }

    /// <param name="annotations">Adds other annotations (comments) to the same update.</param>
    public static byte[] Save(PdfSource source, FormReadResult read, IReadOnlyList<FormField> fields,
        Action<IncrementalWriter, Annotations.PageAnnotEdits>? annotations = null)
    {
        var problems = Validate(fields);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(problems[0]);
        }

        var writer = new IncrementalWriter(source);
        var edits = new Annotations.PageAnnotEdits();
        annotations?.Invoke(writer, edits);
        var fonts = OurFonts.ToDictionary(f => f, f => writer.Add(FontObject(f)));
        var originals = new Dictionary<string, SourceFieldNode>(StringComparer.Ordinal);
        foreach (var node in Terminals(read.Roots).Where(n => n.Editable))
        {
            originals.TryAdd(node.FullName, node);
        }

        // Widgets of replaced fields leave their pages; everything else on the page stays.
        var removed = new HashSet<long>(Terminals(read.Roots).Where(n => n.Editable).SelectMany(n => n.Widgets).Select(w => w.ObjectNumber));
        removed.UnionWith(edits.Remove);
        removed.UnionWith(read.Orphans);

        // The output field tree: kept parts of the original, then the model's fields merged in by name.
        var top = new OutNode("", null);
        foreach (var root in read.Roots)
        {
            if (Keep(root) is { } kept)
            {
                top.Kids.Add(kept);
            }
        }

        foreach (var group in fields.GroupBy(f => f.Name.Trim(), StringComparer.Ordinal))
        {
            var node = top;
            foreach (var part in group.Key.Split('.'))
            {
                var next = node.Kids.FirstOrDefault(k => k.Partial == part);
                if (next == null)
                {
                    next = new OutNode(part, null);
                    node.Kids.Add(next);
                }
                else if (next.Original is { IsTerminal: true })
                {
                    throw new InvalidOperationException($"\"{group.Key}\" clashes with a field PDFinium keeps as it was. Rename it.");
                }

                node = next;
            }

            node.Widgets.AddRange(group);
        }

        var pageWidgets = source.Pages.ToDictionary(p => p.Index, _ => new List<PdfRef>());
        var fieldRefs = new List<PdfRef>();
        var cx = new Context(source, writer, originals, pageWidgets, fonts);
        foreach (var kid in top.Kids)
        {
            fieldRefs.Add(Emit(kid, null, cx));
        }

        // Pages: original annotations minus replaced widgets, then the new widgets in tab order.
        foreach (var page in source.Pages)
        {
            var annots = source.Get<ArrayToken>(page.Dict, "Annots")?.Data ?? [];
            var keep = annots.Where(a => a is not IndirectReferenceToken r || !removed.Contains(r.Data.ObjectNumber)).ToList();
            List<PdfRef> added = [.. pageWidgets[page.Index], .. edits.Add.GetValueOrDefault(page.Index) ?? []];
            if (added.Count == 0 && keep.Count == annots.Count)
            {
                continue;
            }

            var dict = PdfDict.FromToken(page.Dict);
            var list = new PdfArray([.. keep.Select(PdfValue.From), .. added]);
            dict["Annots"] = list.Items.Count > 0 ? list : null;
            dict["Tabs"] = null; // Tab order is the annotation order written above.
            writer.Set(new PdfRef(page.Reference.ObjectNumber, page.Reference.Generation), dict);
        }

        // The AcroForm dictionary, always as its own object, and the catalog pointing at it.
        var acroToken = source.Get<DictionaryToken>(source.Catalog, "AcroForm");
        var acro = acroToken == null ? new PdfDict() : PdfDict.FromToken(acroToken);
        acro["Fields"] = new PdfArray([.. fieldRefs]);
        acro["NeedAppearances"] = null;
        acro["XFA"] = null;
        acro["DA"] = new PdfTextString("/Helv 0 Tf 0 g");
        var dr = acroToken != null && source.Get<DictionaryToken>(acroToken, "DR") is { } drToken ? PdfDict.FromToken(drToken) : new PdfDict();
        var drFonts = dr["Font"] switch
        {
            PdfDict d => d,
            PdfRef r when source.Resolve(new IndirectReferenceToken(r.ToIndirect())) is DictionaryToken t => PdfDict.FromToken(t),
            _ => new PdfDict(),
        };
        foreach (var (name, reference) in fonts)
        {
            drFonts[name] = reference;
        }

        dr["Font"] = drFonts;
        acro["DR"] = dr;
        var catalog = PdfDict.FromToken(source.Catalog);
        // A form with no fields left is dropped, so readers don't offer to fill one in.
        catalog["AcroForm"] = fieldRefs.Count == 0 ? null : writer.Add(acro);
        foreach (var (key, value) in edits.Catalog)
        {
            catalog[key] = value;
        }

        writer.Set(new PdfRef(source.RootReference.ObjectNumber, source.RootReference.Generation), catalog);
        return writer.Write();
    }

    private static IEnumerable<SourceFieldNode> Terminals(IEnumerable<SourceFieldNode> nodes) =>
        nodes.SelectMany(n => n.IsTerminal ? [n] : Terminals(n.Children));

    /// <summary>The part of an original subtree that stays: kept terminals and the parents above them.</summary>
    private static OutNode? Keep(SourceFieldNode node)
    {
        var partial = node.Parent == null || node.Parent.FullName.Length == 0
            ? node.FullName
            : node.FullName.Length > node.Parent.FullName.Length ? node.FullName[(node.Parent.FullName.Length + 1)..] : "";
        if (node.IsTerminal)
        {
            return node.Editable ? null : new OutNode(partial, node);
        }

        var result = new OutNode(partial, node);
        foreach (var child in node.Children)
        {
            if (Keep(child) is { } kept)
            {
                result.Kids.Add(kept);
            }
        }

        return result.Kids.Count > 0 ? result : null;
    }

    private sealed record Context(
        PdfSource Source,
        IncrementalWriter Writer,
        Dictionary<string, SourceFieldNode> Originals,
        Dictionary<int, List<PdfRef>> PageWidgets,
        Dictionary<string, PdfRef> Fonts);

    private sealed class OutNode(string partial, SourceFieldNode? original)
    {
        public string Partial { get; } = partial;
        public SourceFieldNode? Original { get; } = original;
        public List<OutNode> Kids { get; } = [];
        public List<FormField> Widgets { get; } = [];
    }

    private static PdfRef Emit(OutNode node, PdfRef? parent, Context cx)
    {
        if (node.Original is { IsTerminal: true } keptTerminal)
        {
            // Unchanged except for /Parent, which may now point at a rewritten node with the same number.
            return new PdfRef(keptTerminal.Reference.ObjectNumber, keptTerminal.Reference.Generation);
        }

        if (node.Widgets.Count > 0)
        {
            return EmitField(node, parent, cx);
        }

        // A non-terminal: the original node rewritten with its new kids, or a new one.
        var self = node.Original == null
            ? cx.Writer.Allocate()
            : new PdfRef(node.Original.Reference.ObjectNumber, node.Original.Reference.Generation);
        var dict = node.Original == null ? new PdfDict() : PdfDict.FromToken(node.Original.Dict);
        dict["T"] = node.Original == null ? new PdfTextString(node.Partial) : dict["T"];
        dict["Parent"] = parent;
        dict["Kids"] = new PdfArray([.. node.Kids.Select(k => (PdfValue)Emit(k, self, cx))]);
        cx.Writer.Set(self, dict);
        return self;
    }

    private static PdfRef EmitField(OutNode node, PdfRef? parent, Context cx)
    {
        var widgets = node.Widgets.Where(w => w.PageIndex >= 0 && w.PageIndex < cx.Source.Pages.Count).ToList();
        var first = node.Widgets[0];
        var original = first.OriginalName is { } on && cx.Originals.TryGetValue(on, out var o) ? o : null;
        var field = FieldDict(first, widgets, node.Partial, cx.Source, original);
        field["Parent"] = parent;

        var self = cx.Writer.Allocate();
        if (widgets.Count == 1 && first.Kind != FieldKind.Radio)
        {
            // One box: field and widget merged into one object, as most forms do it.
            WidgetInto(field, first, cx, null);
            cx.PageWidgets[first.PageIndex].Add(self);
        }
        else
        {
            var kids = new PdfArray();
            foreach (var w in widgets)
            {
                var widget = new PdfDict();
                WidgetInto(widget, w, cx, self);
                var r = cx.Writer.Add(widget);
                kids.Items.Add(r);
                cx.PageWidgets[w.PageIndex].Add(r);
            }

            field["Kids"] = kids;
        }

        cx.Writer.Set(self, field);
        return self;
    }

    private static PdfDict FieldDict(FormField first, List<FormField> widgets, string partial, PdfSource source, SourceFieldNode? original)
    {
        var dict = new PdfDict();
        dict["T"] = new PdfTextString(partial);
        if (first.Tooltip.Length > 0)
        {
            dict["TU"] = new PdfTextString(first.Tooltip);
        }

        var keptFlags = original == null ? 0 : (Inherited<NumericToken>(source, original, "Ff")?.Int ?? 0) & ~ModelledFlags;
        var flags = keptFlags | (first.ReadOnly ? FlagReadOnly : 0) | (first.Required ? FlagRequired : 0);
        switch (first.Kind)
        {
            case FieldKind.Text or FieldKind.Date:
                dict.Name("FT", "Tx");
                flags |= first.Multiline ? FlagMultiline : 0;
                dict["V"] = new PdfTextString(first.Value);
                dict["DV"] = first.DefaultValue.Length > 0 ? new PdfTextString(first.DefaultValue) : null;
                dict["MaxLen"] = first.MaxLength > 0 ? PdfNumber.Int(first.MaxLength) : null;
                break;
            case FieldKind.CheckBox or FieldKind.Radio:
                dict.Name("FT", "Btn");
                flags |= first.Kind == FieldKind.Radio ? FlagRadio | FlagNoToggleToOff : 0;
                dict.Name("V", widgets.FirstOrDefault(w => w.IsOn)?.ExportValue.Trim() ?? "Off");
                var dv = widgets.FirstOrDefault(w => w.DefaultValue.Length > 0 && w.DefaultValue == w.ExportValue);
                dict["DV"] = dv == null ? null : new PdfName(dv.ExportValue.Trim());
                break;
            case FieldKind.Dropdown or FieldKind.ListBox:
                dict.Name("FT", "Ch");
                flags |= first.Kind == FieldKind.Dropdown ? FlagCombo : 0;
                dict["Opt"] = new PdfArray([.. first.Options.Select(t => (PdfValue)new PdfTextString(t))]);
                dict["V"] = first.Value.Length > 0 ? new PdfTextString(first.Value) : null;
                dict["DV"] = first.DefaultValue.Length > 0 ? new PdfTextString(first.DefaultValue) : null;
                break;
            case FieldKind.Signature:
                dict.Name("FT", "Sig");
                break;
        }

        dict["Ff"] = PdfNumber.Int(flags);
        if (first.Kind != FieldKind.Signature)
        {
            dict["DA"] = new PdfTextString(Da(first));
            dict["Q"] = PdfNumber.Int((int)first.Align);
        }

        dict["AA"] = Actions(first, source, original);
        return dict;
    }

    /// <summary>The original's additional actions (calculations, validation...), with the date scripts set to match the model.</summary>
    private static PdfDict? Actions(FormField field, PdfSource source, SourceFieldNode? original)
    {
        var aa = original != null && Inherited<DictionaryToken>(source, original, "AA") is { } token ? PdfDict.FromToken(token) : new PdfDict();
        var wasDate = original != null && IsDateScript(source, original);
        if (field.Kind == FieldKind.Date)
        {
            var format = field.DateFormat.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            aa["K"] = Script($"AFDate_KeystrokeEx(\"{format}\");");
            aa["F"] = Script($"AFDate_FormatEx(\"{format}\");");
        }
        else if (wasDate)
        {
            aa["K"] = null;
            aa["F"] = null;
        }

        return aa.Entries.Any() ? aa : null;
    }

    private static bool IsDateScript(PdfSource source, SourceFieldNode token)
    {
        var aa = Inherited<DictionaryToken>(source, token, "AA");
        return aa != null && FormReader.DateFormatOf(source, aa) != null;
    }

    private static PdfDict Script(string js) => new PdfDict().Name("S", "JavaScript").Set("JS", new PdfTextString(js));

    private static T? Inherited<T>(PdfSource source, SourceFieldNode node, string key) where T : class, IToken
    {
        for (var n = node; n != null; n = n.Parent)
        {
            if (source.Get<T>(n.Dict, key) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static string Da(FormField field) =>
        $"/{FontMetrics.ResourceName(field.Font)} {AppearanceBuilder.N(field.FontSize)} Tf 0 g";

    /// <summary>Adds the widget annotation entries (rectangle, page, look, appearances) to a dictionary.</summary>
    /// <summary>A radio button's group box (see <see cref="FormField.GroupBox"/>); other apps ignore it.</summary>
    internal const string GroupBoxKey = "PDFiniumGroupBox";

    /// <summary>Marks a signature field signed in PDFinium, whose appearance holds the signature picture.</summary>
    internal const string SignedKey = "PDFiniumSigned";

    private static void WidgetInto(PdfDict dict, FormField field, Context cx, PdfRef? parent)
    {
        var source = cx.Source;
        var page = source.Pages[field.PageIndex];
        var rotate = page.Geometry.Rotate;
        var r = field.Rect;
        var (w, h) = rotate is 90 or 270 ? (r.Top - r.Bottom, r.Right - r.Left) : (r.Right - r.Left, r.Top - r.Bottom);

        dict.Name("Type", "Annot").Name("Subtype", "Widget");
        if (parent != null)
        {
            dict["Parent"] = parent; // A kid widget; a merged field keeps its own /Parent.
        }
        dict["Rect"] = PdfArray.Numbers(r.Left, r.Bottom, r.Right, r.Top);
        dict["P"] = new PdfRef(page.Reference.ObjectNumber, page.Reference.Generation);
        dict["F"] = PdfNumber.Int(4); // Print.
        if (field is { Kind: FieldKind.Radio, GroupBox: { } box })
        {
            dict[GroupBoxKey] = PdfArray.Numbers(box.Left, box.Bottom, box.Right, box.Top);
        }

        var mk = new PdfDict();
        if (field.ShowBorder)
        {
            mk["BC"] = PdfArray.Numbers(0.55, 0.55, 0.55);
            mk["BG"] = PdfArray.Numbers(1);
            dict["BS"] = new PdfDict().Set("W", PdfNumber.Int(1)).Name("S", "S");
        }

        if (rotate != 0)
        {
            mk["R"] = PdfNumber.Int(rotate);
        }

        if (field.Kind is FieldKind.CheckBox or FieldKind.Radio)
        {
            // Its style, kept: Acrobat and Chrome redraw the mark from this.
            mk["CA"] = new PdfTextString(field.OnMark.ToString());
        }

        if (mk.Entries.Any())
        {
            dict["MK"] = mk;
        }

        var matrix = rotate switch
        {
            90 => PdfArray.Numbers(0, 1, -1, 0, 0, 0),
            180 => PdfArray.Numbers(-1, 0, 0, -1, 0, 0),
            270 => PdfArray.Numbers(0, -1, 1, 0, 0, 0),
            _ => null,
        };

        PdfRef Form(Appearance a)
        {
            var form = FormXObject(a, w, h, matrix, cx.Fonts);
            if (a.Image is { } image)
            {
                var (pixels, mask) = image.ToPdf();
                if (mask != null)
                {
                    pixels.Dict.Set("SMask", cx.Writer.Add(mask));
                }

                ((PdfDict)form.Dict["Resources"]!).Set("XObject", new PdfDict().Set("Im0", cx.Writer.Add(pixels)));
            }

            return cx.Writer.Add(form);
        }

        var normal = new PdfDict();
        switch (field.Kind)
        {
            case FieldKind.CheckBox or FieldKind.Radio:
                var on = field.ExportValue.Trim();
                var make = field.Kind == FieldKind.CheckBox
                    ? (Func<bool, Appearance>)(state => AppearanceBuilder.CheckBox(field, state, w, h))
                    : state => AppearanceBuilder.Radio(field, state, w, h);
                normal[on] = Form(make(true));
                normal["Off"] = Form(make(false));
                dict.Name("AS", field.IsOn ? on : "Off");
                dict["AP"] = new PdfDict().Set("N", normal);
                return;
            case FieldKind.Text or FieldKind.Date:
                dict["AP"] = new PdfDict().Set("N", Form(AppearanceBuilder.Text(field, field.Value, w, h)));
                break;
            case FieldKind.Dropdown:
                dict["AP"] = new PdfDict().Set("N", Form(AppearanceBuilder.Dropdown(field, field.Value, w, h)));
                break;
            case FieldKind.ListBox:
                dict["AP"] = new PdfDict().Set("N", Form(AppearanceBuilder.ListBox(field, field.Value, w, h)));
                var listTop = AppearanceBuilder.ListTop(field, field.Value, h);
                dict["TI"] = listTop > 0 ? PdfNumber.Int(listTop) : null;
                break;
            case FieldKind.Signature when field.KeepsFileLook:
                // Unsigned and unchanged: its own look, which other viewers never redraw.
                dict["AP"] = new PdfDict().Set("N", new PdfRef(field.FileLook!.Number, field.FileLook.Generation));
                break;
            case FieldKind.Signature:
                dict["AP"] = new PdfDict().Set("N", Form(AppearanceBuilder.Signature(field, w, h)));
                dict[SignedKey] = field.SignatureImage != null ? new PdfBool(true) : null;
                break;
        }

        if (parent != null && field.Kind != FieldKind.Signature)
        {
            dict["DA"] = new PdfTextString(Da(field));
        }
    }

    private static PdfStream FormXObject(Appearance appearance, double w, double h, PdfArray? matrix, Dictionary<string, PdfRef> shared)
    {
        var dict = new PdfDict().Name("Type", "XObject").Name("Subtype", "Form");
        dict["BBox"] = PdfArray.Numbers(0, 0, w, h);
        dict["Matrix"] = matrix;
        var fonts = new PdfDict();
        foreach (var f in appearance.Fonts.Order(StringComparer.Ordinal))
        {
            fonts[f] = shared[f];
        }

        dict["Resources"] = fonts.Entries.Any() ? new PdfDict().Set("Font", fonts) : new PdfDict();
        dict.Name("Filter", "FlateDecode");
        return new PdfStream(dict, PdfStreams.Compress(appearance.Content));
    }

    /// <summary>A standard-14 font dictionary; text fonts use WinAnsi so accented Latin text works.</summary>
    private static PdfDict FontObject(string resource)
    {
        var dict = new PdfDict().Name("Type", "Font").Name("Subtype", "Type1");
        if (resource == "ZaDb")
        {
            return dict.Name("BaseFont", "ZapfDingbats");
        }

        return dict.Name("BaseFont", FontMetrics.BaseFont(FontMetrics.FromResourceName(resource))).Name("Encoding", "WinAnsiEncoding");
    }
}
