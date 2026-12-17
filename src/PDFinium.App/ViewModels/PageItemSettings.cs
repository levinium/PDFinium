using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>
/// What the properties panel shows for something picked on the page with Edit: a line of text,
/// a picture, or a graphic. Every change is one undo step on the document.
/// </summary>
public sealed partial class PageItemSettings : ObservableObject
{
    private readonly DocumentSession _session;

    private readonly Func<ITypingLooks?> _typing;

    public PageItemSettings(DocumentSession session, PageItem item, Func<ITypingLooks?>? typing = null)
    {
        _session = session;
        Item = item;
        _typing = typing ?? (() => null);
        Layout = new TextLayoutSettings(
            () => Style,
            (look, description, merge) => Restyle(look, null, description, merge),
            () => Typing?.Paragraph ?? _session.ParagraphsOf(Item)[0],
            (change, description, merge) =>
            {
                if (Typing is { } typing)
                {
                    typing.SetParagraphs(change);
                }
                else
                {
                    _session.SetParagraphs(Item, 0, _session.TextOf(Item).Length, change, description, merge == null ? null : (Item, merge));
                }
            });
    }

    /// <summary>Character spacing and paragraph settings: for the picked words while they are being typed, else for all of the text.</summary>
    public TextLayoutSettings Layout { get; }

    /// <summary>The item's words being typed, if they are: the looks shown and changed are those of the picked words.</summary>
    private ITypingLooks? Typing => _typing() is { } t && ReferenceEquals(t.Item, Item) ? t : null;

    public PageItem Item { get; }

    private ItemEdit Edit => _session.EditOf(Item);

    private TextStyle Style => Typing?.Look ?? _session.StyleOf(Item);

    private PageGraphic? Graphic => Item as PageGraphic;

    public bool IsText => Item.IsText;

    public bool IsPicture => Item is PagePicture;

    public bool IsGraphic => Item is PageGraphic;

    /// <summary>Shapes that have a fill, and added boxes and ellipses (which can be given one).</summary>
    public bool HasFill => Graphic?.Fill != null || Item is AddedShape { IsLine: false };

    public bool HasStroke => Graphic?.Stroke != null;

    public bool CanTurn => !IsText;

    public string KindLabel => Item switch
    {
        TextLine or AddedText => "Text on the Page",
        TextParagraph => "Paragraph on the Page",
        PagePicture => "Picture on the Page",
        _ => "Line or Shape on the Page",
    };

    public string Hint => Item switch
    {
        TextLine { Angle: not 0 } => "Click the words to change them: Enter starts a new paragraph, Shift+Enter a new line, and Ctrl+Enter or a click away finishes. Drag the four-arrow handle or the edge to move the line.",
        TextLine or TextParagraph or AddedText => "Click the words to change them: Enter starts a new paragraph, Shift+Enter a new line, and Ctrl+Enter or a click away finishes. Drag the four-arrow handle or the edge to move it. Drag a side grip to set the width the words wrap to, or a corner to set the width and height.",
        AddedShape { IsLine: true } => "Drag it to move it, or drag an end to move just that end (hold Shift to keep it level, upright or at 45 degrees).",
        PageGraphic { IsAdded: false } g when Math.Min(g.Bounds.Width, g.Bounds.Height) < 4 => "Drag it to move it, or drag an end to make it longer or shorter.",
        PagePicture => "Drag the picture to move it and a corner to resize it (hold Shift to stretch it).",
        _ => "Drag it to move it and a corner to resize it (hold Shift to keep its shape).",
    };

    public static IReadOnlyList<double> TextSizes { get; } = [6, 7, 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 60, 72];

    public static IReadOnlyList<double> LineWidths { get; } = [0.5, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24];

    public FieldFont Family
    {
        get => Style.Family;
        set => Restyle(s => s with { Family = value }, e => e with { Family = value }, "Change font");
    }

    public double FontSize
    {
        get => Math.Round(Style.Size, 1);
        set
        {
            if (value >= 1 && value <= 400 && Math.Abs(value - FontSize) > 0.01)
            {
                Restyle(s => s with { Size = value }, e => e with { Size = value }, "Change text size", "size");
            }
        }
    }

    public bool Bold
    {
        get => Style.Bold;
        set => Restyle(s => s with { Bold = value }, e => e with { Bold = value }, value ? "Bold" : "Not bold");
    }

    public bool Italic
    {
        get => Style.Italic;
        set => Restyle(s => s with { Italic = value }, e => e with { Italic = value }, value ? "Italic" : "Not italic");
    }

    /// <summary>Text whose box can be sized: everything but a turned line.</summary>
    public bool CanSize => DocumentSession.CanSize(Item);

    /// <summary>The box is as wide as its words: nothing wraps, and so it is as tall as its lines too.</summary>
    public bool FitWidth
    {
        get => _session.SizingOf(Item) == TextSizing.AutoWidth;
        set => Size(value ? TextSizing.AutoWidth : TextSizing.AutoHeight);
    }

    /// <summary>The box is as tall as its words, the words staying where they are; off, it keeps a height of its own (taller only if the words need it).</summary>
    public bool FitHeight
    {
        get => _session.SizingOf(Item) != TextSizing.Fixed;
        set => Size(value ? (FitWidth ? TextSizing.AutoWidth : TextSizing.AutoHeight) : TextSizing.Fixed);
    }

    /// <summary>Text in a box can be aligned in it (or, as tall as its words, grow away from that edge).</summary>
    public bool CanVAlign => _session.CanVAlign(Item);

    public bool IsVAlignTop => _session.VAlignOf(Item) == TextVAlign.Top;

    public bool IsVAlignMiddle => _session.VAlignOf(Item) == TextVAlign.Middle;

    public bool IsVAlignBottom => _session.VAlignOf(Item) == TextVAlign.Bottom;

    /// <summary>Puts the words at the top, middle or bottom of a box with a set height.</summary>
    [RelayCommand]
    private void SetVAlign(string align)
    {
        if (CanVAlign)
        {
            _session.SetVAlign(Item, Enum.Parse<TextVAlign>(align));
            Typing?.Relayout();
        }

        Refresh(); // Clicking the pressed button leaves it pressed.
    }

    /// <summary>The box's width in points; a width typed here wraps the words in it.</summary>
    public double BoxWidth
    {
        get => Math.Round(_session.BoundsOf(Item).Width, 1);
        set
        {
            var box = _session.BoundsOf(Item);
            if (CanSize && value >= 24 && value <= 2000 && Math.Abs(value - box.Width) > 0.05)
            {
                _session.ResizeText(Item, box with { Right = box.Left + value }, FitWidth ? TextSizing.AutoHeight : _session.SizingOf(Item), "Resize", (Item, "width"));
                Typing?.Relayout();
                Refresh();
            }
        }
    }

    /// <summary>The box's height in points; a height typed here is kept (the box is taller only if the words need it).</summary>
    public double BoxHeight
    {
        get => Math.Round(_session.BoundsOf(Item).Height, 1);
        set
        {
            var box = _session.BoundsOf(Item);
            if (CanSize && value >= 4 && value <= 2000 && Math.Abs(value - box.Height) > 0.05)
            {
                // Text as wide as its words keeps that width, a hair wider so its words don't wrap.
                box = FitWidth ? box with { Right = box.Right + 0.5 } : box;
                _session.ResizeText(Item, box with { Bottom = box.Top - value }, TextSizing.Fixed, "Resize", (Item, "height"));
                Typing?.Relayout();
                Refresh();
            }
        }
    }

    private void Size(TextSizing sizing)
    {
        if (CanSize && sizing != _session.SizingOf(Item))
        {
            _session.SetSizing(Item, sizing);
            Typing?.Relayout();
        }

        Refresh();
    }

    public double StrokeWidth
    {
        get => Math.Round(Edit.StrokeWidth ?? Graphic?.StrokeWidth ?? 1, 2);
        set
        {
            if (value > 0 && Math.Abs(value - StrokeWidth) > 0.001)
            {
                Change(e => e with { StrokeWidth = value }, "Change line thickness", "width");
            }
        }
    }

    /// <summary>Text colour, or a graphic's fill.</summary>
    [RelayCommand]
    private void SetColor(string rgb)
    {
        var color = Convert.ToUInt32(rgb, 16);
        Restyle(s => s with { Color = color }, e => e with { Color = color, NoFill = false }, IsText ? "Change text colour" : "Change fill");
    }

    /// <summary>Whether a graphic is filled now.</summary>
    private bool Filled => !Edit.NoFill && (Edit.Color ?? Graphic?.Fill) != null;

    /// <summary>Takes a graphic's fill away; only one with an outline, which would otherwise vanish.</summary>
    /// <summary>Takes the fill away; shown pressed while there is none. Only for a shape with an outline, which would otherwise vanish.</summary>
    [RelayCommand(CanExecute = nameof(CanClearFill))]
    private void ClearFill()
    {
        if (Filled)
        {
            Change(e => e with { NoFill = true, Color = null }, "No fill");
        }
        else
        {
            OnPropertyChanged(nameof(IsUnfilled)); // Clicking the pressed button leaves it pressed.
        }
    }

    private bool CanClearFill() => HasStroke;

    /// <summary>No fill now: the No Fill button shows pressed.</summary>
    public bool IsUnfilled => !Filled;

    /// <summary>How its line is drawn now; null when it is the file's own and unchanged (not known).</summary>
    public LineDash? Dash => Edit.Dash ?? (Item is AddedShape ? LineDash.Solid : null);

    /// <summary>The line's style; the current one's button shows pressed.</summary>
    [RelayCommand]
    private void SetDash(string dash)
    {
        if (Dash?.ToString() != dash)
        {
            Change(e => e with { Dash = Enum.Parse<LineDash>(dash) }, "Change line style");
        }
        else
        {
            OnPropertyChanged(nameof(Dash)); // Clicking the pressed button leaves it pressed.
        }
    }

    public bool IsSolid => Dash == LineDash.Solid;

    public bool IsDashed => Dash == LineDash.Dashed;

    public bool IsDotted => Dash == LineDash.Dotted;

    /// <summary>The full colour picker's colour: the text's, or a graphic's fill. Dragging through colours is one undo step.</summary>
    public Avalonia.Media.Color PickedColor
    {
        get => ToColor(IsText ? Style.Color : Edit.Color ?? Graphic?.Fill ?? 0xFFFFFF);
        set
        {
            var rgb = ToRgb(value);
            if (IsText)
            {
                Restyle(s => s with { Color = rgb }, e => e with { Color = rgb }, "Change text colour", "color");
            }
            else
            {
                Change(e => e with { Color = rgb, NoFill = false }, "Change fill", "color");
            }
        }
    }

    /// <summary>The full colour picker's line colour.</summary>
    public Avalonia.Media.Color PickedStroke
    {
        get => ToColor(Edit.Stroke ?? Graphic?.Stroke ?? 0);
        set => Change(e => e with { Stroke = ToRgb(value) }, "Change line colour", "stroke");
    }

    internal static Avalonia.Media.Color ToColor(uint rgb) => Avalonia.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    internal static uint ToRgb(Avalonia.Media.Color c) => ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    [RelayCommand]
    private void SetStroke(string rgb) => Change(e => e with { Stroke = Convert.ToUInt32(rgb, 16) }, "Change line colour");

    [RelayCommand(CanExecute = nameof(CanBringToFront))]
    private Task BringToFront() => _session.ArrangeAsync(Item, Arrange.Front);

    [RelayCommand(CanExecute = nameof(CanBringForward))]
    private Task BringForward() => _session.ArrangeAsync(Item, Arrange.Forward);

    [RelayCommand(CanExecute = nameof(CanSendBackward))]
    private Task SendBackward() => _session.ArrangeAsync(Item, Arrange.Backward);

    [RelayCommand(CanExecute = nameof(CanSendToBack))]
    private Task SendToBack() => _session.ArrangeAsync(Item, Arrange.Back);

    private bool CanBringToFront() => _session.CanArrange(Item, Arrange.Front);

    private bool CanBringForward() => _session.CanArrange(Item, Arrange.Forward);

    private bool CanSendBackward() => _session.CanArrange(Item, Arrange.Backward);

    private bool CanSendToBack() => _session.CanArrange(Item, Arrange.Back);

    [RelayCommand]
    private void TurnLeft() => _session.Turn(Item, 1);

    [RelayCommand]
    private void TurnRight() => _session.Turn(Item, -1);

    [RelayCommand]
    private void FlipAcross() => _session.Flip(Item, across: true);

    [RelayCommand]
    private void FlipDown() => _session.Flip(Item, across: false);

    /// <summary>Puts the item back as the file has it (or as it was added).</summary>
    public bool CanReset => !Item.IsAdded;

    [RelayCommand]
    private void Reset() => _session.Edit(Item, _ => new ItemEdit(), "Undo changes");

    /// <summary>
    /// A text look: to the picked words while they are being typed, else to the whole item (as an
    /// edit of its own when it has one, else letter by letter, as spacing is).
    /// </summary>
    private void Restyle(Func<TextStyle, TextStyle> look, Func<ItemEdit, ItemEdit>? change, string description, string? merge = null)
    {
        if (Typing is { } typing)
        {
            typing.Restyle(look);
            Refresh();
            return;
        }

        if (change == null)
        {
            _session.StyleRange(Item, 0, _session.TextOf(Item).Length, look, description, merge == null ? null : (Item, merge));
            return;
        }

        Change(change, description, merge);
    }

    private void Change(Func<ItemEdit, ItemEdit> change, string description, string? merge = null) =>
        _session.Edit(Item, change, description, merge == null ? null : (Item, merge));

    /// <summary>The item changed (an edit, an undo): every value may differ.</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        Layout.Refresh();
        BringToFrontCommand.NotifyCanExecuteChanged();
        BringForwardCommand.NotifyCanExecuteChanged();
        SendBackwardCommand.NotifyCanExecuteChanged();
        SendToBackCommand.NotifyCanExecuteChanged();
        ClearFillCommand.NotifyCanExecuteChanged();
    }
}
