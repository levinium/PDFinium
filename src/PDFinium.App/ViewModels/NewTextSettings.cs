using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>
/// What the properties panel shows while the Text tool is on: how the text being typed (and the
/// next text) looks. Text being typed takes each change straight away.
/// </summary>
public sealed partial class NewTextSettings(DocumentViewModel doc) : ObservableObject
{
    private TextStyle Style
    {
        get => doc.PageTextStyle;
        set
        {
            doc.PageTextStyle = value;
            OnPropertyChanged(string.Empty);
        }
    }

    public FieldFont Family
    {
        get => Style.Family;
        set => Style = Style with { Family = value };
    }

    public double FontSize
    {
        get => Math.Round(Style.Size, 1);
        set
        {
            if (value >= 1 && value <= 400 && Math.Abs(value - Style.Size) > 0.01)
            {
                Style = Style with { Size = value };
            }
        }
    }

    public bool Bold
    {
        get => Style.Bold;
        set => Style = Style with { Bold = value };
    }

    public bool Italic
    {
        get => Style.Italic;
        set => Style = Style with { Italic = value };
    }

    [RelayCommand]
    private void SetColor(string rgb) => Style = Style with { Color = Convert.ToUInt32(rgb, 16) };

    public Avalonia.Media.Color PickedColor
    {
        get => PageItemSettings.ToColor(Style.Color);
        set => Style = Style with { Color = PageItemSettings.ToRgb(value) };
    }
}
