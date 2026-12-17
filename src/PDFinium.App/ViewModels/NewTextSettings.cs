using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>
/// What the properties panel shows while the Text tool is on: how the text being typed (and the
/// next text) looks. Text being typed takes each change straight away.
/// </summary>
public sealed partial class NewTextSettings : ObservableObject
{
    private readonly DocumentViewModel _doc;

    public NewTextSettings(DocumentViewModel doc)
    {
        _doc = doc;
        Layout = new TextLayoutSettings(
            () => Style,
            (change, _, _) => Apply(change),
            () => Typing?.Paragraph ?? _doc.PageParagraph,
            (change, _, _) =>
            {
                Typing?.SetParagraphs(change);
                _doc.PageParagraph = change(_doc.PageParagraph);
            });
    }

    /// <summary>New text being typed, if it is.</summary>
    private ITypingLooks? Typing => _doc.Typing is { Item: null } t ? t : null;

    /// <summary>The look at the caret of the new text being typed, else the look new text starts in.</summary>
    private TextStyle Style => _doc.TypingLook;

    /// <summary>Character spacing and paragraph settings, for the text being typed and the next.</summary>
    public TextLayoutSettings Layout { get; }

    /// <summary>A look: to the words being typed (the picked ones, or all), and to the next text.</summary>
    private void Apply(Func<TextStyle, TextStyle> change)
    {
        Typing?.Restyle(change);
        _doc.PageTextStyle = change(_doc.PageTextStyle);
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        Layout.Refresh();
    }

    public FieldFont Family
    {
        get => Style.Family;
        set => Apply(s => s with { Family = value });
    }

    public double FontSize
    {
        get => Math.Round(Style.Size, 1);
        set
        {
            if (value >= 1 && value <= 400 && Math.Abs(value - Style.Size) > 0.01)
            {
                Apply(s => s with { Size = value });
            }
        }
    }

    public bool Bold
    {
        get => Style.Bold;
        set => Apply(s => s with { Bold = value });
    }

    public bool Italic
    {
        get => Style.Italic;
        set => Apply(s => s with { Italic = value });
    }

    [RelayCommand]
    private void SetColor(string rgb)
    {
        var color = Convert.ToUInt32(rgb, 16);
        Apply(s => s with { Color = color });
    }

    public Avalonia.Media.Color PickedColor
    {
        get => PageItemSettings.ToColor(Style.Color);
        set
        {
            var color = PageItemSettings.ToRgb(value);
            Apply(s => s with { Color = color });
        }
    }
}
