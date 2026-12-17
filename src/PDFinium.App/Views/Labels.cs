using System.Globalization;
using Avalonia.Data.Converters;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.App.Views;

/// <summary>Words the UI shows for model values, and the small converters bindings use.</summary>
public static class Labels
{
    public static IReadOnlyList<FieldFont> Fonts { get; } = Enum.GetValues<FieldFont>();

    public static IReadOnlyList<TextAlign> Aligns { get; } = Enum.GetValues<TextAlign>();

    /// <summary>The marks a check box or radio button can show, as Acrobat's Check Box Style offers them.</summary>
    public static IReadOnlyList<char> Marks { get; } = [.. FormField.Marks];

    public static IValueConverter Mark { get; } = new FuncValueConverter<char, string>(m => m switch
    {
        'l' => "Circle",
        '8' => "Cross",
        'u' => "Diamond",
        'n' => "Square",
        'H' => "Star",
        _ => "Check",
    });

    /// <summary>Acrobat's own date formats, which every viewer's form scripts understand.</summary>
    public static IReadOnlyList<string> DateFormats { get; } =
        ["mm/dd/yyyy", "m/d/yyyy", "dd/mm/yyyy", "d/m/yyyy", "yyyy-mm-dd", "mmm d, yyyy", "d mmm yyyy", "mmmm d, yyyy", "mm/yy"];

    public static string KindName(FieldKind kind) => kind switch
    {
        FieldKind.CheckBox => "Check Box",
        FieldKind.Radio => "Radio Button",
        FieldKind.Dropdown => "Dropdown",
        FieldKind.ListBox => "List Box",
        FieldKind.Date => "Date Field",
        FieldKind.Signature => "Signature Field",
        _ => "Text Field",
    };

    public static IValueConverter Kind { get; } = new FuncValueConverter<FieldKind, string>(KindName);

    public static IValueConverter Font { get; } = new FuncValueConverter<FieldFont, string>(f => f switch
    {
        FieldFont.Times => "Times",
        FieldFont.Courier => "Courier",
        _ => "Helvetica",
    });

    public static IValueConverter IsButton { get; } = new FuncValueConverter<FieldKind, bool>(k => k is FieldKind.CheckBox or FieldKind.Radio);

    public static IValueConverter IsDate { get; } = new FuncValueConverter<FieldKind, bool>(k => k == FieldKind.Date);

    public static IValueConverter HasText { get; } = new FuncValueConverter<FieldKind, bool>(k => k is FieldKind.Text or FieldKind.Date or FieldKind.Dropdown or FieldKind.ListBox);

    public static IValueConverter Position { get; } = new FuncValueConverter<PdfRect, string>(r =>
        string.Create(CultureInfo.CurrentCulture, $"{Inch(r.Right - r.Left)} wide, {Inch(r.Top - r.Bottom)} high; {Inch(r.Left)} from the left, {Inch(r.Bottom)} from the bottom"));

    /// <summary>True when a value equals the converter parameter (which tool is on).</summary>
    public static IValueConverter Is { get; } = new EqualsConverter();

    /// <summary>A line about the file's protection, under the Password buttons.</summary>
    public static IValueConverter ProtectionText { get; } = new FuncValueConverter<PDFinium.Core.ProtectionStatus?, string>(p => p switch
    {
        null => "",
        { Pending: true, IsProtected: false } => "Protection comes off when you save.",
        { Pending: true } => "New password applies when you save.",
        { IsProtected: false } => "Not protected.",
        { Limited: true } => "Limited by the owner.",
        { HasOpenPassword: true } => $"Needs a password to open ({p.Method}).",
        _ => $"Limits what others can do ({p.Method}).",
    });

    private sealed class EqualsConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value != null && parameter != null && value.ToString() == parameter.ToString();

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Avalonia.Data.BindingOperations.DoNothing;
    }

    public static IValueConverter FileName { get; } = new FuncValueConverter<string, string>(p => Path.GetFileName(p) ?? "");

    public static IValueConverter Folder { get; } = new FuncValueConverter<string, string>(p => Path.GetDirectoryName(p) ?? "");

    public static IValueConverter Positive { get; } = new FuncValueConverter<int, bool>(n => n > 0);

    public static IValueConverter PageNumber { get; } = new FuncValueConverter<int, string>(p => (p + 1).ToString(CultureInfo.CurrentCulture));

    public static IValueConverter Page { get; } = new FuncValueConverter<int, string>(p => $"Page {p + 1}");

    /// <summary>A 0xRRGGBB colour as a brush.</summary>
    public static IValueConverter Rgb { get; } = new FuncValueConverter<uint, Avalonia.Media.IBrush>(c =>
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)));

    public static IValueConverter Author { get; } = new FuncValueConverter<string, string>(a => string.IsNullOrWhiteSpace(a) ? "No name" : a);

    /// <summary>When a comment changed, after the page label ("Page 2 · Today 3:05 PM").</summary>
    public static IValueConverter When { get; } = new FuncValueConverter<DateTimeOffset, string>(d => d == DateTimeOffset.MinValue ? "" : " · " + WhenText(d));

    public static IValueConverter WhenAlone { get; } = new FuncValueConverter<DateTimeOffset, string>(d => d == DateTimeOffset.MinValue ? "" : WhenText(d));

    private static string WhenText(DateTimeOffset d)
    {
        var local = d.ToLocalTime();
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        var days = (DateTime.Today - local.Date).Days;
        return days switch
        {
            0 => "Today " + time,
            1 => "Yesterday " + time,
            _ when local.Year == DateTime.Today.Year => local.ToString("MMM d", CultureInfo.CurrentCulture) + ", " + time,
            _ => local.ToString("d", CultureInfo.CurrentCulture),
        };
    }

    private static string Inch(double points) => (points / 72).ToString("0.00", CultureInfo.CurrentCulture) + " in";
}
