using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>Editing the page's own content: what is picked with the Edit tool.</summary>
public sealed partial class DocumentViewModel
{
    private PageItem? _selectedItem;
    private PageItemSettings? _itemSettings;

    /// <summary>The text, picture or graphic picked with Edit, or null.</summary>
    public PageItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (ReferenceEquals(value, _selectedItem))
            {
                return;
            }

            _selectedItem = value;
            ItemSettings = value == null ? null : new PageItemSettings(Session, value, () => _typing);
            if (value != null)
            {
                SidePanel = SidePanel.Properties; // Its settings are on the Properties side.
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedItem));
            OnPropertyChanged(nameof(ShowsNewText));
            OnPropertyChanged(nameof(ShowsPropertiesHint));
            DeleteItemCommand.NotifyCanExecuteChanged();
        }
    }

    public PageItemSettings? ItemSettings
    {
        get => _itemSettings;
        private set => SetProperty(ref _itemSettings, value);
    }

    public bool HasSelectedItem => _selectedItem != null;

    /// <summary>The "pick a field type" hint: only when nothing is picked and no text is being added.</summary>
    public bool ShowsPropertiesHint => !HasSelection && !HasSelectedItem && !ShowsNewText;

    /// <summary>The ribbon tab showing, for the hint in an empty Properties panel.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(PropertiesHint))]
    public partial int RibbonTab { get; set; }

    /// <summary>What an empty Properties panel suggests, for the tab showing.</summary>
    public string PropertiesHint => RibbonTab switch
    {
        2 when IsFillMode => "Click a field to fill it in. Turn Preview & Fill off to go back to building the form.",
        2 => "Pick a field type above, then click the page to place it. Select a field on the page to change it here.",
        1 => "Choose Edit, then click text, a picture or a line on the page to change it here. Text, Picture and the shapes add new content to the page.",
        3 => "Select a comment on the page to change it here. The Comments tab beside this one lists them all.",
        4 => "Select pages in the list on the left, then rotate, move or delete them with the buttons above.",
        5 => "Drag Area over anything that must go, then choose Apply to remove it for good. Password sets who can open or change the file.",
        _ => "Select something on the page to see its settings here. Fields on the page can be filled in on any tab but Forms.",
    };

    /// <summary>With the Text tool on, the panel sets how the text being typed looks.</summary>
    public bool ShowsNewText => Tool == EditorTool.PageText && !HasSelectedItem;

    private NewTextSettings? _newText;

    public NewTextSettings NewText => _newText ??= new NewTextSettings(this);

    [RelayCommand(CanExecute = nameof(HasSelectedItem))]
    private void DeleteItem()
    {
        if (_selectedItem is { } item)
        {
            Session.DeleteItem(item);
            SelectedItem = null;
        }
    }

    private void OnContentEdited(object? sender, EventArgs e)
    {
        // Undoing an addition takes the new item away: it can't stay picked.
        if (_selectedItem is { IsAdded: true } added && !Session.Added.Contains(added))
        {
            SelectedItem = null;
        }

        _itemSettings?.Refresh();
    }

    /// <summary>How new text on the page looks: the last style used, Helvetica 12 black to start.</summary>
    public TextStyle PageTextStyle
    {
        get => _pageTextStyle;
        set => SetProperty(ref _pageTextStyle, value);
    }

    private TextStyle _pageTextStyle = new(PDFinium.Core.Forms.FieldFont.Helvetica, 12, false, false, 0);

    /// <summary>How new text's paragraphs are set: the last settings used, Word's defaults to start.</summary>
    public ParagraphStyle PageParagraph { get; set; } = ParagraphStyle.Default;

    public uint PageShapeColor { get; set; }

    public double PageShapeWidth { get; set; } = 1;

    /// <summary>Picks what was just added, with Edit on, so it can be moved and changed straight away.</summary>
    private void PickAdded(PageItem item)
    {
        Tool = EditorTool.EditContent;
        SelectedItem = item;
    }

    public void AddPageText(int page, double x, double top, double width, string text)
    {
        PickAdded(Session.AddText(page, x, top, width, text, PageTextStyle));
    }

    /// <summary>New text in one or more looks and its paragraphs' settings, as one undo step.</summary>
    public void AddPageText(int page, double x, double top, double width, IReadOnlyList<StyledRun> runs, IReadOnlyList<ParagraphStyle>? paragraphs = null, TextSizing sizing = TextSizing.AutoHeight, double? height = null)
    {
        using (Session.Undo.Group("Add text"))
        {
            var added = Session.AddText(page, x, top, width, string.Concat(runs.Select(r => r.Text)), runs[0].Style, sizing, height);
            if (runs.Count > 1 || runs[0].Style.Rich || (paragraphs != null && paragraphs.Any(p => p != ParagraphStyle.Default)) || runs[0].Text.Contains(TextBreaks.Line))
            {
                Session.EditRuns(added, runs, "Add text", paragraphs);
            }

            PickAdded(added);
        }
    }

    /// <summary>The words being typed on the page, while their editor is open: the panel's looks apply to them.</summary>
    public ITypingLooks? Typing
    {
        get => _typing;
        set
        {
            _typing = value;
            ItemSettings?.Refresh();
            RefreshNewText();
        }
    }

    private ITypingLooks? _typing;

    /// <summary>The words being typed changed look: the panel for new text shows the look at the caret.</summary>
    public void RefreshNewText()
    {
        OnPropertyChanged(nameof(TypingLook));
        _newText?.Refresh();
    }

    /// <summary>The look at the caret in new text being typed, or the look for new text.</summary>
    public TextStyle TypingLook => _typing is { Item: null } t ? t.Look : PageTextStyle;

    public void AddPageShape(PDFinium.Core.Annotations.CommentKind kind, int page, PDFinium.Pdfium.PdfRect drawn)
    {
        PickAdded(Session.AddShape(page, kind, drawn, PageShapeColor, PageShapeWidth));
    }

    /// <summary>Puts a picture into the current page, in its middle, at its own size or smaller to fit.</summary>
    public void AddPagePicture(PDFinium.Core.Annotations.ImageData image)
    {
        var page = Math.Clamp(CurrentPage - 1, 0, Session.Pages.Count - 1);
        var crop = Session.Pages[page].Geometry.CropBox;
        var (w, h) = (image.Width * 0.75, image.Height * 0.75);
        var fit = Math.Min(1, Math.Min((crop.Right - crop.Left) * 0.6 / w, (crop.Top - crop.Bottom) * 0.6 / h));
        (w, h) = (w * fit, h * fit);
        var (cx, cy) = ((crop.Left + crop.Right) / 2, (crop.Bottom + crop.Top) / 2);
        PickAdded(Session.AddPicture(page, image, new PDFinium.Pdfium.PdfRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2)));
    }
}
