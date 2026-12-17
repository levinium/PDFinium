using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PDFinium.Pdfium;

namespace PDFinium.Core.Forms;

public enum FieldKind
{
    Text,
    CheckBox,
    Radio,
    Dropdown,
    ListBox,
    Date,
    Signature,
}

public enum TextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>The three PDF standard fonts PDFinium writes; every viewer has them built in.</summary>
public enum FieldFont
{
    Helvetica,
    Times,
    Courier,
}

/// <summary>Receives every property change of a field or comment so it can be undone.</summary>
public interface IChangeRecorder
{
    void Record(object target, string property, object? oldValue, object? newValue, Action<object?> apply);
}

/// <summary>
/// One form widget as the user sees it: a box on a page. A radio group is several
/// <see cref="FormField"/>s of kind <see cref="FieldKind.Radio"/> that share a
/// <see cref="Name"/>; each has its own <see cref="ExportValue"/>. Every other kind is one box
/// per name.
///
/// Positions are kept in PDF user space (<see cref="Rect"/>), so a field stays put on the page
/// whatever the zoom or rotation of the view.
/// </summary>
public sealed class FormField : INotifyPropertyChanged
{
    private string _name = "";
    private FieldKind _kind;
    private int _pageIndex;
    private PdfRect _rect;
    private string _tooltip = "";
    private bool _required;
    private bool _readOnly;
    private string _defaultValue = "";
    private string _value = "";
    private double _fontSize;
    private FieldFont _font = FieldFont.Helvetica;
    private TextAlign _align = TextAlign.Left;
    private bool _multiline;
    private int _maxLength;
    private string _exportValue = "Yes";
    private string _dateFormat = "mm/dd/yyyy";
    private bool _showBorder = true;
    private char _mark;
    private ObservableCollection<string> _options = [];

    /// <summary>Set by the document; null while the field is being built or loaded.</summary>
    public IChangeRecorder? Recorder { get; set; }

    /// <summary>
    /// The field's full name in the file it was read from, or null for a field added here. The
    /// writer uses it to carry over entries PDFinium doesn't model (actions, formatting scripts).
    /// </summary>
    public string? OriginalName { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }
    public FieldKind Kind { get => _kind; set => Set(ref _kind, value); }
    public int PageIndex { get => _pageIndex; set => Set(ref _pageIndex, value); }
    public PdfRect Rect { get => _rect; set => Set(ref _rect, value); }
    public string Tooltip { get => _tooltip; set => Set(ref _tooltip, value); }
    public bool Required { get => _required; set => Set(ref _required, value); }
    public bool ReadOnly { get => _readOnly; set => Set(ref _readOnly, value); }

    /// <summary>Text, the chosen option, or for a check box / radio the export value when on.</summary>
    public string DefaultValue { get => _defaultValue; set => Set(ref _defaultValue, value); }

    /// <summary>The filled-in value; same encoding as <see cref="DefaultValue"/>.</summary>
    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>Font size in points; 0 means fit the box (auto).</summary>
    public double FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(value, 0, 144)); }
    public FieldFont Font { get => _font; set => Set(ref _font, value); }
    public TextAlign Align { get => _align; set => Set(ref _align, value); }
    public bool Multiline { get => _multiline; set => Set(ref _multiline, value); }

    /// <summary>Maximum characters for text fields; 0 = no limit.</summary>
    public int MaxLength { get => _maxLength; set => Set(ref _maxLength, Math.Max(0, value)); }

    /// <summary>What a check box or radio button stores when it is on.</summary>
    public string ExportValue { get => _exportValue; set => Set(ref _exportValue, value); }

    /// <summary>Acrobat-style date format, e.g. mm/dd/yyyy.</summary>
    public string DateFormat { get => _dateFormat; set => Set(ref _dateFormat, value); }

    public bool ShowBorder { get => _showBorder; set => Set(ref _showBorder, value); }

    /// <summary>
    /// The mark a check box or radio button shows when on, as the file's /MK /CA names it in
    /// ZapfDingbats: '4' check, 'l' circle, '8' cross, 'u' diamond, 'n' square, 'H' star. Unset
    /// ('\0') is the usual one: a check for a check box, a circle for a radio button.
    /// </summary>
    public char Mark { get => _mark; set => Set(ref _mark, value); }

    /// <summary>The marks <see cref="Mark"/> can be, as Acrobat offers them.</summary>
    public const string Marks = "4l8unH";

    /// <summary>The mark shown when on: <see cref="Mark"/>, or the usual one for the kind.</summary>
    public char OnMark => Marks.Contains(_mark) && _mark != '\0' ? _mark : _kind == FieldKind.Radio ? 'l' : '4';

    /// <summary>Choices for dropdowns and list boxes, in display order.</summary>
    public ObservableCollection<string> Options { get => _options; set => Set(ref _options, value); }

    /// <summary>
    /// A radio button's group box on its page, as the user sized it (null: it just wraps the
    /// buttons). Every button of the group on one page has the same box. PDF has no place for it,
    /// so PDFinium keeps it in each widget under a key other apps ignore.
    /// </summary>
    public PdfRect? GroupBox { get => _groupBox; set => Set(ref _groupBox, value); }

    private PdfRect? _groupBox;

    /// <summary>
    /// A signature field's signature, once someone has signed it: drawn inside the field and saved
    /// as its appearance, so it moves and sizes with the field. Null: not signed yet.
    /// </summary>
    public PDFinium.Core.Annotations.ImageData? SignatureImage { get => _signatureImage; set => Set(ref _signatureImage, value); }

    /// <summary>
    /// An unsigned signature field's own appearance in the file it was read from. Acrobat, Chrome
    /// and Firefox show it as the file draws it and never redraw it, so saving keeps it while the
    /// field still looks as the file had it (see <see cref="KeepsFileLook"/>). Not copied by
    /// <see cref="Clone"/>: it names an object of this file only.
    /// </summary>
    public FileAppearance? FileLook { get; set; }

    /// <summary>Whether saving keeps <see cref="FileLook"/>: not signed here, and the same size and border as in the file.</summary>
    public bool KeepsFileLook => FileLook is { } look && _kind == FieldKind.Signature && _signatureImage == null && _showBorder == look.ShowBorder
        && Math.Abs(Math.Abs(_rect.Right - _rect.Left) - look.Width) < 0.5 && Math.Abs(Math.Abs(_rect.Top - _rect.Bottom) - look.Height) < 0.5;

    private PDFinium.Core.Annotations.ImageData? _signatureImage;

    /// <summary>True when a check box or radio button is on.</summary>
    public bool IsOn => Kind is FieldKind.CheckBox or FieldKind.Radio && Value == ExportValue && Value.Length > 0;

    public bool IsTextLike => Kind is FieldKind.Text or FieldKind.Date;

    public bool HasOptions => Kind is FieldKind.Dropdown or FieldKind.ListBox;

    public FormField Clone() => new()
    {
        _name = _name,
        _kind = _kind,
        _pageIndex = _pageIndex,
        _rect = _rect,
        _tooltip = _tooltip,
        _required = _required,
        _readOnly = _readOnly,
        _defaultValue = _defaultValue,
        _value = _value,
        _fontSize = _fontSize,
        _font = _font,
        _align = _align,
        _multiline = _multiline,
        _maxLength = _maxLength,
        _exportValue = _exportValue,
        _dateFormat = _dateFormat,
        _showBorder = _showBorder,
        _mark = _mark,
        _groupBox = _groupBox,
        _signatureImage = _signatureImage,
        _options = new ObservableCollection<string>(_options),
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        var old = field;
        field = value;
        Recorder?.Record(this, property, old, value, v => ApplyFromUndo(property, v));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        if (property is nameof(Value) or nameof(ExportValue) or nameof(Kind))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
        }
    }

    /// <summary>Sets a property by name without recording it (used by undo and redo).</summary>
    private void ApplyFromUndo(string property, object? value)
    {
        var recorder = Recorder;
        Recorder = null;
        try
        {
            typeof(FormField).GetProperty(property)!.SetValue(this, value);
        }
        finally
        {
            Recorder = recorder;
        }
    }
}

/// <summary>An appearance stream in the file a field was read from, and the size and border the field had there.</summary>
public sealed record FileAppearance(long Number, int Generation, double Width, double Height, bool ShowBorder);
