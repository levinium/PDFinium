using System.ComponentModel;
using PDFinium.Core.Forms;

namespace PDFinium.App.ViewModels;

/// <summary>
/// The settings several selected fields have in common, for the properties panel. Each reads
/// null ("Mixed") when the fields differ; setting one changes every selected field it applies to,
/// as one undo step.
/// </summary>
public sealed class SharedSettings(DocumentViewModel doc) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private IEnumerable<FormField> All => doc.Selected;

    /// <summary>Fields with text: font, size and alignment apply to these only.</summary>
    private IEnumerable<FormField> Texts => doc.Selected.Where(f => f.Kind is not (FieldKind.CheckBox or FieldKind.Radio or FieldKind.Signature));

    public bool HasTextFields => Texts.Any();

    /// <summary>Check boxes and radio buttons picked, with every button in a picked radio's group: a group shares one style.</summary>
    private IEnumerable<FormField> Buttons
    {
        get
        {
            var radios = doc.Selected.Where(f => f.Kind == FieldKind.Radio).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            return doc.Selected.Where(f => f.Kind == FieldKind.CheckBox)
                .Concat(doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && radios.Contains(f.Name)));
        }
    }

    public bool HasButtons => Buttons.Any();

    /// <summary>The mark shown when on: check, circle, cross, diamond, square or star (see <see cref="FormField.Marks"/>).</summary>
    public char? Mark
    {
        get => Common(Buttons, f => f.OnMark);
        set => Apply(Buttons, "Style", f => f.Mark = value ?? f.Mark, value != null);
    }

    public bool? Required
    {
        get => Common(All, f => f.Required);
        set => Apply(All, "Required", f => f.Required = value ?? true);
    }

    public bool? ReadOnly
    {
        get => Common(All, f => f.ReadOnly);
        set => Apply(All, "Read only", f => f.ReadOnly = value ?? true);
    }

    public bool? ShowBorder
    {
        get => Common(All, f => f.ShowBorder);
        set => Apply(All, "Border", f => f.ShowBorder = value ?? true);
    }

    public FieldFont? Font
    {
        get => Common(Texts, f => f.Font);
        set => Apply(Texts, "Font", f => f.Font = value ?? f.Font, value != null);
    }

    public double? FontSize
    {
        get => Common(Texts, f => f.FontSize);
        set => Apply(Texts, "Font size", f => f.FontSize = value ?? f.FontSize, value != null);
    }

    public TextAlign? Align
    {
        get => Common(Texts, f => f.Align);
        set => Apply(Texts, "Alignment", f => f.Align = value ?? f.Align, value != null);
    }

    /// <summary>Re-reads everything: the selection or a field changed.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private static T? Common<T>(IEnumerable<FormField> fields, Func<FormField, T> read)
        where T : struct
    {
        T? first = null;
        foreach (var f in fields)
        {
            var v = read(f);
            if (first == null)
            {
                first = v;
            }
            else if (!EqualityComparer<T>.Default.Equals(first.Value, v))
            {
                return null;
            }
        }

        return first;
    }

    private void Apply(IEnumerable<FormField> fields, string what, Action<FormField> set, bool when = true)
    {
        if (!when)
        {
            return;
        }

        using (doc.Session.Undo.Group(what))
        {
            foreach (var f in fields.ToList())
            {
                set(f);
            }
        }

        Refresh();
    }
}
