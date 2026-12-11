using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PDFinium.App.ViewModels;

/// <summary>The kinds of pen Draw offers: each keeps its own colour and size.</summary>
public enum InkPen
{
    Pen,
    Pencil,
    Highlighter,
}

/// <summary>
/// What Draw draws with, on the Home tab (into the page) and the Comment tab (as ink comments):
/// a pen, pencil or highlighter, its colour, size and how see-through it is. Shared by every
/// document, so a pen set up once stays that way.
/// </summary>
public sealed partial class InkSettings : ObservableObject
{
    public static InkSettings Current { get; } = new();

    /// <summary>The sizes offered, in points.</summary>
    public static IReadOnlyList<double> Sizes { get; } = [0.5, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24];

    private readonly Dictionary<InkPen, (uint Color, double Width)> _kept = new()
    {
        [InkPen.Pen] = (0x1F3A93, 1.5),
        [InkPen.Pencil] = (0x4A4A4A, 1),
        [InkPen.Highlighter] = (0xFFE14D, 12),
    };

    private InkSettings()
    {
        (Color, Width) = _kept[InkPen.Pen];
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Opacity), nameof(IsPen), nameof(IsPencil), nameof(IsHighlighter))]
    public partial InkPen Pen { get; private set; } = InkPen.Pen;

    /// <summary>The colour as 0xRRGGBB.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Brush))]
    public partial uint Color { get; private set; }

    /// <summary>The line's thickness in points.</summary>
    [ObservableProperty]
    public partial double Width { get; set; }

    /// <summary>A pen is solid; a pencil a little soft; a highlighter see-through.</summary>
    public double Opacity => Pen switch
    {
        InkPen.Pencil => 0.8,
        InkPen.Highlighter => 0.35,
        _ => 1,
    };

    public bool IsPen => Pen == InkPen.Pen;

    public bool IsPencil => Pen == InkPen.Pencil;

    public bool IsHighlighter => Pen == InkPen.Highlighter;

    /// <summary>The colour, for the swatch that shows it.</summary>
    public Avalonia.Media.IBrush Brush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb((byte)(Color >> 16), (byte)(Color >> 8), (byte)Color));

    /// <summary>The colour picker's colour: picking one sets the pen's.</summary>
    public Avalonia.Media.Color PickedColor
    {
        get => Avalonia.Media.Color.FromRgb((byte)(Color >> 16), (byte)(Color >> 8), (byte)Color);
        set => SetColor($"{value.R:X2}{value.G:X2}{value.B:X2}");
    }

    [RelayCommand]
    private void UsePen(InkPen pen)
    {
        _kept[Pen] = (Color, Width);
        Pen = pen;
        (Color, Width) = _kept[pen];
        OnPropertyChanged(nameof(Width));
        OnPropertyChanged(nameof(PickedColor));
    }

    /// <summary>A colour as six hex digits, from a swatch or the eyedropper.</summary>
    [RelayCommand]
    private void SetColor(string rgb)
    {
        Color = Convert.ToUInt32(rgb, 16) & 0xFFFFFF;
        _kept[Pen] = (Color, Width);
        OnPropertyChanged(nameof(PickedColor));
    }

    partial void OnWidthChanged(double value) => _kept[Pen] = (Color, value);
}
