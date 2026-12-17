using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>What a click on the page does.</summary>
public enum EditorTool
{
    Select,

    /// <summary>Drag to scroll the page, as with a hand.</summary>
    Hand,

    /// <summary>Pick the page's own text, pictures and graphics to change, move, resize or delete them.</summary>
    EditContent,
    Text,
    MultilineText,
    CheckBox,
    Radio,
    Dropdown,
    ListBox,
    Date,
    Signature,

    /// <summary>A sticky-note comment: click the page to place it.</summary>
    Note,

    /// <summary>Typed text on the page: click where it goes, then type.</summary>
    AddText,

    /// <summary>Drag on the page to draw. Shift keeps the tool for another.</summary>
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    Whiteout,

    /// <summary>Draw freehand as an ink comment, with the pen set in <see cref="InkSettings"/>. Stays on until Esc.</summary>
    Ink,

    /// <summary>
    /// Adds to the page itself (not comments): click to type text, drag to draw. After adding,
    /// the Edit tool is on with the new content picked.
    /// </summary>
    PageText,
    PageRectangle,
    PageEllipse,
    PageLine,
    PageArrow,

    /// <summary>Draw freehand into the page itself. Stays on until Esc.</summary>
    PageInk,

    /// <summary>Drag out an area of the page that goes to a page or a web address when clicked.</summary>
    Link,

    /// <summary>Drag across text to mark it up. These tools stay on until Esc or another tool.</summary>
    Highlight,
    Underline,
    StrikeOut,

    /// <summary>Drag across text, or out an area, to mark it for redaction. These stay on until Esc or another tool.</summary>
    RedactText,
    RedactArea,
}

public enum ZoomMode
{
    Custom,
    FitWidth,
    FitPage,
}

/// <summary>A search hit: its page and the rectangles that cover it.</summary>
public sealed record SearchHit(int Page, IReadOnlyList<PdfRect> Rects);

/// <summary>One open document tab: the file, how it is viewed, the selection and the tools.</summary>
public sealed partial class DocumentViewModel : ObservableObject, IAsyncDisposable
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 8;

    private static readonly double[] ZoomSteps = [0.1, 0.25, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5, 6, 8];
    private List<FormField> _clipboard = [];
    private CancellationTokenSource? _searchCancel;

    public DocumentViewModel(DocumentSession session)
    {
        Session = session;
        Session.Undo.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(IsDirty));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(UndoTip));
            OnPropertyChanged(nameof(RedoTip));
            // A field undone out of existence can't stay selected, or stay a proposal.
            foreach (var gone in Selected.Where(f => !Session.Fields.Contains(f)).ToList())
            {
                Selected.Remove(gone);
            }

            if (_proposed.RemoveWhere(f => !Session.Fields.Contains(f)) > 0)
            {
                OnProposalsChanged();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        };
        Shared = new SharedSettings(this);
        Changed += (_, _) =>
        {
            Shared.Refresh();
            OnPropertyChanged(nameof(RadioGroupSummary));
        };
        InitComments();
        InitPages();
        InitBookmarks();
        InitWatermarks();
        InitRedaction();
        InitAttachments();
        InitSignatures();
        InitOutput();
        Selected.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSingleSelection));
            OnPropertyChanged(nameof(Primary));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasMultipleSelected));
            OnPropertyChanged(nameof(SelectionSummary));
            OnPropertyChanged(nameof(ShowsPropertiesHint));
            OnPropertyChanged(nameof(RadioGroupSummary));
            foreach (var c in SelectionCommands)
            {
                c.NotifyCanExecuteChanged();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public DocumentSession Session { get; }

    /// <summary>Names this document's autosave copy.</summary>
    public string RecoveryId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The repaint signal for the page view: fields, selection or history changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Asks the page view to bring a page (and optionally a rectangle on it) into view.</summary>
    public event Action<int, PdfRect?>? ScrollRequested;

    public string Title => Session.DisplayName + (IsDirty ? " •" : "");

    /// <summary>Unsaved changes, or a document (a recovered copy) that has never been saved anywhere.</summary>
    public bool IsDirty => Session.Undo.IsDirty || Session.Path == null;

    public int PageCount => Session.Pages.Count;

    /// <summary>Page numbers for the thumbnail list (0-based indexes).</summary>
    public IReadOnlyList<int> PageIndexes => [.. Enumerable.Range(0, PageCount)];

    /// <summary>Rendered page thumbnails, kept for the document's lifetime (they are small).</summary>
    public Dictionary<int, Avalonia.Media.Imaging.Bitmap> Thumbnails { get; } = [];

    /// <summary>
    /// Thumbnails from before the pages' content last changed: still shown until the new ones
    /// are drawn, so the list doesn't flash white after every edit.
    /// </summary>
    public Dictionary<int, Avalonia.Media.Imaging.Bitmap> StaleThumbnails { get; } = [];

    /// <summary>The pages' content changed (an edit, a watermark): the thumbnails draw again.</summary>
    public event EventHandler? ThumbnailsStale;

    /// <summary>A new thumbnail is in: the one it replaces goes once it is no longer drawn.</summary>
    public void ThumbnailDrawn(int page, Avalonia.Media.Imaging.Bitmap bitmap)
    {
        Thumbnails[page] = bitmap;
        if (StaleThumbnails.Remove(page, out var old))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(old.Dispose, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    public ObservableCollection<FormField> Selected { get; } = [];

    /// <summary>The field the properties panel shows: the last one selected.</summary>
    public FormField? Primary => Selected.Count > 0 ? Selected[^1] : null;

    public bool HasSelection => Selected.Count > 0;

    public bool HasMultipleSelected => Selected.Count > 1;

    public bool HasSingleSelection => Selected.Count == 1;

    /// <summary>What several selected fields share, for the properties panel.</summary>
    public SharedSettings Shared { get; }

    /// <summary>A click on the page places a field or a note (not Select, Hand or the text tools).</summary>
    public bool IsPlacing => Tool is not (EditorTool.Select or EditorTool.Hand or EditorTool.EditContent or EditorTool.PageText) && !IsMarkupTool && !IsInkTool;

    /// <summary>Drawing freehand: as a comment (Comment tab) or into the page (Home tab).</summary>
    public bool IsInkTool => Tool is EditorTool.Ink or EditorTool.PageInk;

    /// <summary>
    /// Waiting for a click on the page to take its colour (the eyedropper beside a set of
    /// colours): the colour goes to this command as six hex digits. Esc cancels.
    /// </summary>
    [ObservableProperty]
    public partial System.Windows.Input.ICommand? ColorPickTarget { get; set; }

    [RelayCommand]
    private void PickColorFromPage(System.Windows.Input.ICommand? target) => ColorPickTarget = target;

    /// <summary>The colour picked from the page goes where the eyedropper was asked from.</summary>
    public void TakePickedColor(uint rgb)
    {
        var target = ColorPickTarget;
        ColorPickTarget = null;
        var hex = (rgb & 0xFFFFFF).ToString("X6", System.Globalization.CultureInfo.InvariantCulture);
        if (target?.CanExecute(hex) == true)
        {
            target.Execute(hex);
        }
    }

    /// <summary>A drag across text marks it up.</summary>
    public bool IsMarkupTool => Tool is EditorTool.Highlight or EditorTool.Underline or EditorTool.StrikeOut or EditorTool.RedactText;

    public bool IsShapeTool => Tool is EditorTool.Rectangle or EditorTool.Ellipse or EditorTool.Line or EditorTool.Arrow or EditorTool.Whiteout || IsPageShapeTool;

    /// <summary>Drawing a shape into the page itself rather than as a comment.</summary>
    public bool IsPageShapeTool => Tool is EditorTool.PageRectangle or EditorTool.PageEllipse or EditorTool.PageLine or EditorTool.PageArrow;

    public string SelectionSummary => Selected.Count switch
    {
        0 => "",
        1 => "1 field selected",
        var n => $"{n} fields selected",
    };

    public string UndoTip => Session.Undo.UndoName is { } n ? "Undo " + n.ToLowerInvariant() : "Undo";

    public string RedoTip => Session.Undo.RedoName is { } n ? "Redo " + n.ToLowerInvariant() : "Redo";

    [ObservableProperty]
    public partial double Zoom { get; set; } = 1;

    [ObservableProperty]
    public partial ZoomMode ZoomMode { get; set; } = ZoomMode.FitWidth;

    [ObservableProperty]
    public partial EditorTool Tool { get; set; } = EditorTool.Select;

    /// <summary>Preview & Fill: the form behaves as it will for the person filling it in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PropertiesHint))]
    public partial bool IsFillMode { get; set; }

    /// <summary>The Forms tab is showing: fields are built and changed there. On every other tab they fill.</summary>
    [ObservableProperty]
    public partial bool OnFormsTab { get; set; }

    /// <summary>Fillable areas tinted, so empty fields are easy to find (View > Highlight Fields).</summary>
    [ObservableProperty]
    public partial bool HighlightFields { get; set; } = true;

    /// <summary>
    /// Fields look and work as they do for the person filling the form in: everywhere but the
    /// Forms tab, and there in Preview & Fill. Selecting, moving and changing fields is for the Forms tab.
    /// </summary>
    public bool FieldsFill => IsFillMode || !OnFormsTab;

    /// <summary>A note that the form has scripts PDFinium doesn't run, until it is dismissed.</summary>
    public string ScriptNotice => _scriptNoticeDismissed || Session.ScriptedFieldCount == 0 ? ""
        : (Session.ScriptedFieldCount == 1 ? "A field in this form calculates or checks its value" : $"{Session.ScriptedFieldCount} fields in this form calculate or check their values")
          + " with scripts that Acrobat runs and PDFinium doesn't. Check totals and formats in Acrobat or Reader before sending it.";

    public bool HasScriptNotice => ScriptNotice.Length > 0;

    private bool _scriptNoticeDismissed;

    [RelayCommand]
    private void DismissScriptNotice()
    {
        _scriptNoticeDismissed = true;
        OnPropertyChanged(nameof(ScriptNotice));
        OnPropertyChanged(nameof(HasScriptNotice));
    }

    /// <summary>1-based, as shown to the user.</summary>
    [ObservableProperty]
    public partial int CurrentPage { get; set; } = 1;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial bool SearchMatchCase { get; set; }

    [ObservableProperty]
    public partial string SearchStatus { get; set; } = "";

    [ObservableProperty]
    public partial int CurrentHit { get; set; } = -1;

    public ObservableCollection<SearchHit> Hits { get; } = [];

    /// <summary>Where the view was scrolled to, kept while another tab is showing.</summary>
    public Avalonia.Vector ScrollOffset { get; set; }

    public string ZoomText => $"{Math.Round(Zoom * 100)}%";

    partial void OnZoomChanged(double value) => OnPropertyChanged(nameof(ZoomText));

    partial void OnIsFillModeChanged(bool value)
    {
        Tool = EditorTool.Select;
        OnFieldsFillChanged();
    }

    partial void OnOnFormsTabChanged(bool value) => OnFieldsFillChanged();

    partial void OnHighlightFieldsChanged(bool value) => Changed?.Invoke(this, EventArgs.Empty);

    private void OnFieldsFillChanged()
    {
        if (FieldsFill)
        {
            Selected.Clear();
        }

        OnPropertyChanged(nameof(FieldsFill));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnToolChanged(EditorTool value)
    {
        PickedText = null;
        if (value != EditorTool.EditContent)
        {
            SelectedItem = null;
        }

        if (value == EditorTool.PageText)
        {
            SidePanel = SidePanel.Properties; // How the new text looks is set there.
        }

        OnPropertyChanged(nameof(ShowsNewText));
        OnPropertyChanged(nameof(ShowsPropertiesHint));

        OnPropertyChanged(nameof(IsPlacing));
        OnPropertyChanged(nameof(IsInkTool));
        OnPropertyChanged(nameof(IsMarkupTool));
        OnPropertyChanged(nameof(IsShapeTool));
        OnPropertyChanged(nameof(IsRedactTool));
        if (!IsRedactTool)
        {
            SelectedRedaction = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---- History -------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Session.Undo.Undo();

    private bool CanUndo() => Session.Undo.CanUndo;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Session.Undo.Redo();

    private bool CanRedo() => Session.Undo.CanRedo;

    // ---- Tools ---------------------------------------------------------------------------

    [RelayCommand]
    private void SetTool(EditorTool tool)
    {
        IsFillMode = false;
        Tool = Tool == tool && tool != EditorTool.Select ? EditorTool.Select : tool;
    }

    /// <summary>The size a field gets from a click with this tool, in points.</summary>
    public static (double W, double H) DefaultSize(EditorTool tool) =>
        tool == EditorTool.MultilineText ? (220, 66) : DefaultSize(KindOf(tool));

    /// <summary>The size a field gets from a click without a drag, in points.</summary>
    public static (double W, double H) DefaultSize(FieldKind kind) => kind switch
    {
        FieldKind.CheckBox or FieldKind.Radio => (14, 14),
        FieldKind.ListBox => (150, 70),
        FieldKind.Date => (100, 22),
        FieldKind.Signature => (180, 40),
        _ => (150, 22),
    };

    public static FieldKind KindOf(EditorTool tool) => tool switch
    {
        EditorTool.CheckBox => FieldKind.CheckBox,
        EditorTool.Radio => FieldKind.Radio,
        EditorTool.Dropdown => FieldKind.Dropdown,
        EditorTool.ListBox => FieldKind.ListBox,
        EditorTool.Date => FieldKind.Date,
        EditorTool.Signature => FieldKind.Signature,
        _ => FieldKind.Text,
    };

    /// <summary>
    /// Places a new field. A radio button placed while another radio is selected joins its group,
    /// which is how a set of choices is built: place one, then the next beside it.
    /// </summary>
    public FormField AddField(FieldKind kind, int pageIndex, PdfRect rect, bool multiline = false)
    {
        if (kind == FieldKind.Radio)
        {
            // A radio button is a circle in a square, at its top-left corner: the size of the
            // buttons already in its group, or as big as the box drawn is narrow (within reason).
            var side = Primary is { Kind: FieldKind.Radio } joined
                ? RadioSide(joined)
                : Math.Clamp(Math.Min(rect.Width, rect.Height), 8, 48);
            rect = new PdfRect(rect.Left, rect.Top - side, rect.Left + side, rect.Top);
        }

        var field = new FormField { Kind = kind, PageIndex = pageIndex, Rect = rect, Multiline = multiline && kind == FieldKind.Text };
        if (kind == FieldKind.Radio && Primary is { Kind: FieldKind.Radio } group)
        {
            field.Name = group.Name;
            field.ShowBorder = group.ShowBorder;
            field.Mark = group.Mark;
            field.ExportValue = UniqueExport(group.Name);
        }
        else
        {
            field.Name = UniqueName(kind switch
            {
                FieldKind.CheckBox => "Check Box",
                FieldKind.Radio => "Group",
                FieldKind.Dropdown => "Dropdown",
                FieldKind.ListBox => "List Box",
                FieldKind.Date => "Date",
                FieldKind.Signature => "Signature",
                _ => "Text",
            });
            field.ExportValue = kind == FieldKind.Radio ? "Choice1" : "Yes";
        }

        if (kind is FieldKind.Dropdown or FieldKind.ListBox)
        {
            field.Options = ["Option 1", "Option 2", "Option 3"];
        }

        Session.Fields.Add(field);
        Select(field);
        return field;
    }

    /// <summary>The size of a radio group's buttons: the first one's, as a square.</summary>
    private double RadioSide(FormField radio)
    {
        var first = Session.Fields.First(f => f.Kind == FieldKind.Radio && f.Name == radio.Name).Rect;
        return Math.Min(first.Width, first.Height);
    }

    /// <summary>The selected radio button's group: its name and how many buttons are in it.</summary>
    public string RadioGroupSummary
    {
        get
        {
            if (Primary is not { Kind: FieldKind.Radio } radio)
            {
                return "";
            }

            var count = Session.Fields.Count(f => f.Kind == FieldKind.Radio && f.Name == radio.Name);
            return count == 1
                ? $"The only button in the group \"{radio.Name}\" so far. Add the other choices to it: only one of them can be picked."
                : $"One of {count} buttons in the group \"{radio.Name}\". Only one of them can be picked. Buttons with the same name are one group.";
        }
    }

    /// <summary>Every button in the selected radio button's group, selected, to move, copy or delete together.</summary>
    [RelayCommand]
    private void SelectRadioGroup()
    {
        if (Primary is { Kind: FieldKind.Radio } radio)
        {
            SelectRadioGroup(radio);
        }
    }

    /// <summary>Selects every button in <paramref name="radio"/>'s group on its page, with it as the primary one.</summary>
    public void SelectRadioGroup(FormField radio)
    {
        SelectMany(Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == radio.Name && f.PageIndex == radio.PageIndex && f != radio).Append(radio), false);
    }

    /// <summary>Adds another button to the selected radio button's group (see <see cref="AddRadioButton"/>).</summary>
    [RelayCommand]
    private void AddRadioToGroup()
    {
        if (Primary is { Kind: FieldKind.Radio } radio)
        {
            AddRadioButton(radio);
        }
    }

    /// <summary>
    /// Adds another button to <paramref name="radio"/>'s group and selects it. It goes on from
    /// the last button the way the last two are spaced (a row stays a row), else under the last
    /// button, else beside it: the first of those that fits on the page clear of the others.
    /// </summary>
    public FormField AddRadioButton(FormField radio)
    {
        var g = Session.Pages[radio.PageIndex].Geometry;
        var buttons = Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == radio.Name && f.PageIndex == radio.PageIndex)
            .Select(f => ViewOf(g, f.Rect)).ToList();
        var last = buttons[^1];
        var steps = new List<(double X, double Y)>();
        if (buttons.Count > 1)
        {
            steps.Add((last.X - buttons[^2].X, last.Y - buttons[^2].Y));
        }

        steps.Add((0, last.Height * 1.8));
        steps.Add((last.Width * 4, 0));
        var spot = steps.Select(s => last.Offset(s.X, s.Y))
            .FirstOrDefault(r => r.X >= 0 && r.Y >= 0 && r.Right <= g.Width && r.Bottom <= g.Height && !buttons.Any(b => b.Intersects(r)),
                last.Offset(Math.Min(last.Width, g.Width - last.Right), Math.Min(last.Height, g.Height - last.Bottom)));
        using (Session.Undo.Group("Add radio button"))
        {
            Select(radio);
            return AddField(FieldKind.Radio, radio.PageIndex, UserOf(g, spot));
        }
    }

    private string UniqueName(string stem)
    {
        var names = Session.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = 1; ; i++)
        {
            if (!names.Contains(stem + i))
            {
                return stem + i;
            }
        }
    }

    private string UniqueExport(string group)
    {
        var used = Session.Fields.Where(f => f.Name == group).Select(f => f.ExportValue).ToHashSet(StringComparer.Ordinal);
        for (var i = 1; ; i++)
        {
            if (!used.Contains("Choice" + i))
            {
                return "Choice" + i;
            }
        }
    }

    // ---- Selection -----------------------------------------------------------------------

    public void Select(FormField? field, bool add = false)
    {
        if (FieldsFill && field != null)
        {
            return;
        }

        if (!add)
        {
            Selected.Clear();
        }

        if (field != null)
        {
            PickedText = null;
            if (add && Selected.Contains(field))
            {
                Selected.Remove(field);
            }
            else if (!Selected.Contains(field))
            {
                Selected.Add(field);
            }
        }
    }

    public void SelectMany(IEnumerable<FormField> fields, bool add)
    {
        if (!add)
        {
            Selected.Clear();
        }

        if (FieldsFill)
        {
            return;
        }

        foreach (var f in fields.Where(f => !Selected.Contains(f)))
        {
            Selected.Add(f);
        }
    }

    [RelayCommand]
    private void SelectAll() => SelectMany(Session.Fields.Where(f => f.PageIndex == CurrentPage - 1), false);

    private IEnumerable<IRelayCommand> SelectionCommands =>
    [
        DeleteCommand, DuplicateCommand, CopyCommand, CutCommand, DuplicateAcrossPagesCommand, AlignLeftCommand, AlignRightCommand, AlignTopCommand, AlignBottomCommand,
        AlignCenterCommand, AlignMiddleCommand, SameWidthCommand, SameHeightCommand, SameSizeCommand, DistributeAcrossCommand, DistributeDownCommand,
        TabEarlierCommand, TabLaterCommand,
    ];

    private bool AnySelected() => Selected.Count > 0;

    private bool SeveralSelected() => Selected.Count > 1;

    private bool ThreeSelected() => Selected.Count > 2;

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void Delete()
    {
        using (Session.Undo.Group(Selected.Count == 1 ? "Delete field" : "Delete fields"))
        {
            foreach (var f in Selected.ToList())
            {
                Session.Fields.Remove(f);
            }
        }

        Selected.Clear();
    }

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void Duplicate() => PasteFields(Selected.ToList(), "Duplicate");

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Copy()
    {
        if (Selected.Count == 0 && PickedText is { } picked)
        {
            CopyText?.Invoke(picked.Text);
            return;
        }

        _clipboard = [.. Selected.Select(f => f.Clone())];
    }

    /// <summary>Fields, or words of the page's text, are picked.</summary>
    private bool CanCopy() => AnySelected() || PickedText != null;

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void Cut()
    {
        Copy();
        using (Session.Undo.Group(Selected.Count == 1 ? "Cut field" : "Cut fields"))
        {
            foreach (var f in Selected.ToList())
            {
                Session.Fields.Remove(f);
            }
        }

        Selected.Clear();
    }

    /// <summary>
    /// Copies the selection onto every other page at the same place, keeping the names so each
    /// copy shows the same value (a name or date repeated in every page's header, say).
    /// </summary>
    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void DuplicateAcrossPages()
    {
        var copies = new List<FormField>();
        using (Session.Undo.Group("Duplicate across pages"))
        {
            foreach (var s in Selected.ToList())
            {
                for (var page = 0; page < PageCount; page++)
                {
                    if (page == s.PageIndex || Session.Fields.Any(f => f.PageIndex == page && f.Name == s.Name && f.Rect == s.Rect))
                    {
                        continue;
                    }

                    var copy = s.Clone();
                    copy.PageIndex = page;
                    Session.Fields.Add(copy);
                    copies.Add(copy);
                }
            }
        }

        if (copies.Count == 0)
        {
            return;
        }

        Notice?.Invoke($"Added {copies.Count} {(copies.Count == 1 ? "copy" : "copies")} on the other pages.");
    }

    /// <summary>Tells the window what a command did, for the status bar.</summary>
    public event Action<string>? Notice;

    /// <summary>Signs a signature field: asks for a signature and places it in the field.</summary>
    public Func<FormField, Task>? SignField { get; set; }

    // ---- Find fields --------------------------------------------------------------------------

    private readonly HashSet<FormField> _proposed = [];

    /// <summary>Fields Find fields added that the user hasn't kept or removed yet; drawn dashed.</summary>
    public bool IsProposed(FormField field) => _proposed.Contains(field);

    public bool HasProposals => _proposed.Count > 0;

    public string ProposalText
    {
        get
        {
            var pages = _proposed.Select(f => f.PageIndex).Distinct().Count();
            var radios = _proposed.Where(f => f.Kind == FieldKind.Radio).ToList();
            var groups = radios.Select(f => f.Name).Distinct().Count();
            var parts = new List<string>();
            void Add(int n, string one, string many)
            {
                if (n > 0)
                {
                    parts.Add($"{n} {(n == 1 ? one : many)}");
                }
            }

            Add(_proposed.Count(f => f.Kind == FieldKind.Text && !f.Multiline), "text box", "text boxes");
            Add(_proposed.Count(f => f.Kind == FieldKind.Text && f.Multiline), "multi-line box", "multi-line boxes");
            Add(_proposed.Count(f => f.Kind == FieldKind.Date), "date", "dates");
            Add(_proposed.Count(f => f.Kind == FieldKind.Signature), "signature", "signatures");
            Add(_proposed.Count(f => f.Kind == FieldKind.CheckBox), "check box", "check boxes");
            Add(_proposed.Count(f => f.Kind is FieldKind.Dropdown or FieldKind.ListBox), "list", "lists");
            if (groups > 0)
            {
                parts.Add($"{groups} radio {(groups == 1 ? "group" : "groups")} ({Plural(radios.Count, "button")})");
            }

            var list = parts.Count > 1 ? string.Join(", ", parts[..^1]) + " and " + parts[^1] : string.Join("", parts);
            return $"Found {Plural(_proposed.Count, "field")}{(PageCount > 1 ? $" on {Plural(pages, "page")}" : "")}: {list}. " +
                   "Check each one: delete any you don't want, or keep them all.";
        }
    }

    [ObservableProperty]
    private bool _isFindingFields;

    private static string Plural(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    private void OnProposalsChanged()
    {
        OnPropertyChanged(nameof(HasProposals));
        OnPropertyChanged(nameof(ProposalText));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Looks at what is drawn on every page (blank lines, underscores, empty boxes, table cells,
    /// check box and circle shapes) and adds a field for each, named from the label beside it.
    /// One undo step takes them all away again.
    /// </summary>
    [RelayCommand]
    private async Task FindFields()
    {
        if (IsFindingFields)
        {
            return;
        }

        IsFindingFields = true;
        Notice?.Invoke("Looking for blanks to fill in…");
        try
        {
            var found = new List<(int Page, DetectedField Field)>();
            var scanned = 0;
            for (var page = 0; page < PageCount; page++)
            {
                var geometry = Session.Pages[page].Geometry;
                var existing = Session.Fields.Where(f => f.PageIndex == page).Select(f => ViewOf(geometry, f.Rect)).ToList();
                var content = await Session.Pdfium.ReadPageContentAsync(page);
                var result = await Task.Run(() => FieldDetector.Detect(content, geometry, existing));
                scanned += result.LooksScanned ? 1 : 0;
                found.AddRange(result.Fields.Select(f => (page, f)));
            }

            if (found.Count == 0)
            {
                Notice?.Invoke(scanned == PageCount
                    ? "These pages are scanned pictures, so there are no lines or text to find fields from. Add fields from the ribbon instead."
                    : "No blanks found to put fields on. Add fields from the ribbon instead.");
                return;
            }

            AddFound(found);
        }
        finally
        {
            IsFindingFields = false;
        }
    }

    internal void AddFound(IReadOnlyList<(int Page, DetectedField Field)> found)
    {
        var added = new List<FormField>();
        var names = Session.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var groups = new Dictionary<(int, string), string>();
        using (Session.Undo.Group("Find fields"))
        {
            foreach (var (page, d) in found)
            {
                var geometry = Session.Pages[page].Geometry;
                var field = new FormField
                {
                    Kind = d.Kind,
                    PageIndex = page,
                    Rect = UserOf(geometry, d.Rect),
                    Multiline = d.Multiline,
                };
                if (d.Kind == FieldKind.Radio)
                {
                    var key = (page, d.Group ?? "");
                    if (!groups.TryGetValue(key, out var group))
                    {
                        group = Unique(FieldName(d.Group, "group"), names);
                        groups[key] = group;
                    }

                    field.Name = group;
                    field.ExportValue = d.Export ?? "Choice1";
                    field.Tooltip = d.Group ?? "";
                }
                else
                {
                    field.Name = Unique(FieldName(d.Label, d.Kind switch
                    {
                        FieldKind.CheckBox => "check_box",
                        FieldKind.Date => "date",
                        FieldKind.Signature => "signature",
                        _ => "text",
                    }), names);
                    field.ExportValue = "Yes";
                    field.Tooltip = d.Label;
                }

                Session.Fields.Add(field);
                added.Add(field);
            }
        }

        _proposed.Clear();
        _proposed.UnionWith(added);
        Selected.Clear();
        OnProposalsChanged();
        ScrollRequested?.Invoke(added[0].PageIndex, added[0].Rect);
        Notice?.Invoke($"Find Fields added {Plural(added.Count, "field")}.");
    }

    /// <summary>The fields found are fine: they become ordinary fields.</summary>
    [RelayCommand]
    public void KeepProposals()
    {
        if (_proposed.Count > 0)
        {
            _proposed.Clear();
            OnProposalsChanged();
        }
    }

    /// <summary>Takes away the fields Find fields added that are still there (one undo step).</summary>
    [RelayCommand]
    private void RemoveProposals()
    {
        var count = _proposed.Count;
        using (Session.Undo.Group("Remove found fields"))
        {
            foreach (var f in _proposed.ToList())
            {
                Session.Fields.Remove(f);
            }
        }

        _proposed.Clear();
        OnProposalsChanged();
        Notice?.Invoke($"Removed {Plural(count, "field")}.");
    }

    /// <summary>"Date of birth:" becomes date_of_birth.</summary>
    internal static string FieldName(string? label, string fallback)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in (label ?? "").ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0 && sb[^1] != '_')
            {
                sb.Append('_');
            }
        }

        var name = sb.ToString().Trim('_');
        if (name.Length > 40)
        {
            name = name[..40].TrimEnd('_');
        }

        return name.Length == 0 ? fallback : char.IsDigit(name[0]) ? "f_" + name : name;
    }

    private static string Unique(string name, HashSet<string> taken)
    {
        var result = name;
        for (var i = 2; !taken.Add(result); i++)
        {
            result = $"{name}_{i}";
        }

        return result;
    }

    private static ViewRect ViewOf(PageGeometry g, PdfRect r)
    {
        var (x1, y1) = g.ToView(r.Left, r.Bottom);
        var (x2, y2) = g.ToView(r.Right, r.Top);
        return ViewRect.FromCorners(x1, y1, x2, y2);
    }

    private static PdfRect UserOf(PageGeometry g, ViewRect r)
    {
        var (x1, y1) = g.ToUser(r.X, r.Y);
        var (x2, y2) = g.ToUser(r.Right, r.Bottom);
        return new PdfRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    /// <summary>Puts every field back to its default value (blank, or the default set for it).</summary>
    [RelayCommand]
    private void ClearForm()
    {
        using (Session.Undo.Group("Clear form"))
        {
            foreach (var f in Session.Fields)
            {
                f.Value = f.Kind is FieldKind.CheckBox or FieldKind.Radio
                    ? (f.DefaultValue == f.ExportValue ? f.ExportValue : "")
                    : f.DefaultValue;
                f.SignatureImage = null;
            }
        }
    }

    /// <summary>
    /// Copies of the selection in the same place, selected (Ctrl/Cmd+drag copies, then moves them).
    /// </summary>
    public void CopySelectionInPlace()
    {
        var copies = new List<FormField>();
        var sources = Selected.ToList();
        var groups = NewRadioGroups(sources);
        foreach (var s in sources)
        {
            var copy = s.Clone();
            NameCopy(copy, s, groups);
            Session.Fields.Add(copy);
            copies.Add(copy);
        }

        SelectMany(copies, false);
    }

    [RelayCommand]
    private void Paste()
    {
        if (_clipboard.Count > 0)
        {
            PasteFields(_clipboard, "Paste");
        }
    }

    /// <summary>Copies land just below the originals, so they are visible straight away.</summary>
    private void PasteFields(List<FormField> sources, string description)
    {
        var copies = new List<FormField>();
        var groups = NewRadioGroups(sources);

        // A whole group moves down by its own height, so its copy doesn't land on top of it.
        var drop = sources.Select(s => s.Rect.Top - s.Rect.Bottom).DefaultIfEmpty(0).Max();
        foreach (var (name, _) in groups)
        {
            var members = sources.Where(s => s.Kind == FieldKind.Radio && s.Name == name).ToList();
            drop = Math.Max(drop, members.Max(m => m.Rect.Top) - members.Min(m => m.Rect.Bottom));
            if (members.Select(m => m.GroupBox).FirstOrDefault(b => b != null) is { } box)
            {
                drop = Math.Max(drop, box.Height);
            }
        }

        using (Session.Undo.Group(description))
        {
            foreach (var s in sources)
            {
                var copy = s.Clone();
                var page = Math.Clamp(copy.PageIndex, 0, PageCount - 1);
                copy.PageIndex = page;
                copy.Rect = s.Rect with { Bottom = s.Rect.Bottom - drop - 6, Top = s.Rect.Top - drop - 6 };
                if (copy.GroupBox is { } box && groups.ContainsKey(s.Name))
                {
                    // A new group: its box comes along. A button added to its own group keeps that group's box.
                    copy.GroupBox = box with { Bottom = box.Bottom - drop - 6, Top = box.Top - drop - 6 };
                }
                NameCopy(copy, s, groups);
                Session.Fields.Add(copy);
                copies.Add(copy);
            }
        }

        SelectMany(copies, false);
    }

    /// <summary>
    /// Radio groups copied whole become new groups (old name → new name). A group copied in part
    /// adds choices to that group instead, and one that's no longer there (cut) keeps its name.
    /// </summary>
    private Dictionary<string, string> NewRadioGroups(IReadOnlyList<FormField> sources)
    {
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = Session.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in sources.Where(s => s.Kind == FieldKind.Radio).Select(s => s.Name).Distinct())
        {
            var inDocument = Session.Fields.Count(f => f.Kind == FieldKind.Radio && f.Name == name);
            if (inDocument > 0 && sources.Count(s => s.Kind == FieldKind.Radio && s.Name == name) >= inDocument)
            {
                var stem = name.TrimEnd("0123456789".ToCharArray());
                stem = stem.Length == 0 ? "Group" : stem;
                var i = 1;
                while (taken.Contains(stem + i))
                {
                    i++;
                }

                groups[name] = stem + i;
                taken.Add(stem + i);
            }
        }

        return groups;
    }

    /// <summary>A copy's name: a new name for most fields; for a radio, its new group or a new choice in the old one.</summary>
    private void NameCopy(FormField copy, FormField source, Dictionary<string, string> groups)
    {
        if (copy.Kind != FieldKind.Radio)
        {
            copy.Name = NextName(source.Name);
        }
        else if (groups.TryGetValue(source.Name, out var group))
        {
            copy.Name = group;
        }
        else
        {
            copy.ExportValue = UniqueExport(copy.Name);
        }

        copy.Value = copy.Kind == FieldKind.Radio ? "" : copy.Value;
    }

    /// <summary>Name1 → Name2, Name → Name2, skipping names already used.</summary>
    private string NextName(string name)
    {
        var stem = name.TrimEnd("0123456789".ToCharArray());
        return UniqueName(stem.Length == 0 ? "Field" : stem);
    }

    /// <summary>Moves the selection by a distance in points (arrow keys).</summary>
    public void Nudge(double dx, double dy)
    {
        using (Session.Undo.Group("Move field"))
        {
            foreach (var f in Selected)
            {
                f.Rect = new PdfRect(f.Rect.Left + dx, f.Rect.Bottom + dy, f.Rect.Right + dx, f.Rect.Top + dy);
            }
        }
    }

    // ---- Arrange (relative to the primary field, as Office aligns to the last selected) ---

    private void Arrange(string description, Func<FormField, FormField, PdfRect> place)
    {
        var anchor = Primary!;
        using (Session.Undo.Group(description))
        {
            foreach (var f in Selected.Where(f => f != anchor && f.PageIndex == anchor.PageIndex))
            {
                f.Rect = place(f, anchor);
            }
        }
    }

    private static double W(PdfRect r) => r.Right - r.Left;

    private static double H(PdfRect r) => r.Top - r.Bottom;

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignLeft() => Arrange("Align left", (f, a) => f.Rect with { Left = a.Rect.Left, Right = a.Rect.Left + W(f.Rect) });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignRight() => Arrange("Align right", (f, a) => f.Rect with { Left = a.Rect.Right - W(f.Rect), Right = a.Rect.Right });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignTop() => Arrange("Align top", (f, a) => f.Rect with { Top = a.Rect.Top, Bottom = a.Rect.Top - H(f.Rect) });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignBottom() => Arrange("Align bottom", (f, a) => f.Rect with { Bottom = a.Rect.Bottom, Top = a.Rect.Bottom + H(f.Rect) });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignCenter() => Arrange("Align centers", (f, a) =>
    {
        var cx = (a.Rect.Left + a.Rect.Right) / 2;
        return f.Rect with { Left = cx - W(f.Rect) / 2, Right = cx + W(f.Rect) / 2 };
    });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void AlignMiddle() => Arrange("Align middles", (f, a) =>
    {
        var cy = (a.Rect.Bottom + a.Rect.Top) / 2;
        return f.Rect with { Bottom = cy - H(f.Rect) / 2, Top = cy + H(f.Rect) / 2 };
    });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void SameWidth() => Arrange("Same width", (f, a) => f.Rect with { Right = f.Rect.Left + W(a.Rect) });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void SameHeight() => Arrange("Same height", (f, a) => f.Rect with { Bottom = f.Rect.Top - H(a.Rect) });

    [RelayCommand(CanExecute = nameof(SeveralSelected))]
    private void SameSize() => Arrange("Same size", (f, a) => new PdfRect(f.Rect.Left, f.Rect.Top - H(a.Rect), f.Rect.Left + W(a.Rect), f.Rect.Top));

    [RelayCommand(CanExecute = nameof(ThreeSelected))]
    private void DistributeAcross() => Distribute("Distribute across", horizontal: true);

    [RelayCommand(CanExecute = nameof(ThreeSelected))]
    private void DistributeDown() => Distribute("Distribute down", horizontal: false);

    /// <summary>Equal gaps between the selected fields, keeping the two outermost where they are.</summary>
    private void Distribute(string description, bool horizontal)
    {
        var page = Primary!.PageIndex;
        var items = Selected.Where(f => f.PageIndex == page)
            .OrderBy(f => horizontal ? f.Rect.Left : -f.Rect.Top).ToList();
        if (items.Count < 3)
        {
            return;
        }

        var span = horizontal ? items[^1].Rect.Right - items[0].Rect.Left : items[0].Rect.Top - items[^1].Rect.Bottom;
        var total = items.Sum(f => horizontal ? W(f.Rect) : H(f.Rect));
        var gap = (span - total) / (items.Count - 1);
        using (Session.Undo.Group(description))
        {
            var at = horizontal ? items[0].Rect.Left : items[0].Rect.Top;
            foreach (var f in items)
            {
                if (horizontal)
                {
                    f.Rect = f.Rect with { Left = at, Right = at + W(f.Rect) };
                    at += W(f.Rect) + gap;
                }
                else
                {
                    f.Rect = f.Rect with { Top = at, Bottom = at - H(f.Rect) };
                    at -= H(f.Rect) + gap;
                }
            }
        }
    }

    // ---- Tab order -----------------------------------------------------------------------

    /// <summary>Sets tab order to reading order: page by page, top to bottom, then left to right.</summary>
    [RelayCommand]
    private void AutoTabOrder()
    {
        var ordered = Session.Fields
            .OrderBy(f => f.PageIndex)
            .ThenByDescending(f => Math.Round(f.Rect.Top / 6))
            .ThenBy(f => f.Rect.Left)
            .ToList();
        using (Session.Undo.Group("Change tab order"))
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                var from = Session.Fields.IndexOf(ordered[i]);
                if (from != i)
                {
                    Session.Fields.Move(from, i);
                }
            }
        }
    }

    /// <summary>Numbers each field with its place in the tab order, on the page.</summary>
    [ObservableProperty]
    public partial bool ShowTabOrder { get; set; }

    partial void OnShowTabOrderChanged(bool value) => Changed?.Invoke(this, EventArgs.Empty);

    [ObservableProperty]
    public partial bool IsFindOpen { get; set; }

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void TabEarlier() => MoveInTabOrder(Primary!, -1);

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void TabLater() => MoveInTabOrder(Primary!, 1);

    [RelayCommand]
    private void OpenFind() => IsFindOpen = true;

    [RelayCommand]
    private void CloseFind()
    {
        IsFindOpen = false;
        SearchText = "";
    }

    public void MoveInTabOrder(FormField field, int delta)
    {
        var from = Session.Fields.IndexOf(field);
        var to = Math.Clamp(from + delta, 0, Session.Fields.Count - 1);
        if (from >= 0 && to != from)
        {
            Session.Fields.Move(from, to);
        }
    }

    // ---- Zoom ----------------------------------------------------------------------------

    [RelayCommand]
    private void ZoomIn()
    {
        ZoomMode = ZoomMode.Custom;
        Zoom = ZoomSteps.FirstOrDefault(z => z > Zoom + 0.001, MaxZoom);
    }

    [RelayCommand]
    private void ZoomOut()
    {
        ZoomMode = ZoomMode.Custom;
        Zoom = ZoomSteps.LastOrDefault(z => z < Zoom - 0.001, MinZoom);
    }

    [RelayCommand]
    private void ActualSize()
    {
        ZoomMode = ZoomMode.Custom;
        Zoom = 1;
    }

    [RelayCommand]
    private void FitWidth() => ZoomMode = ZoomMode.FitWidth;

    [RelayCommand]
    private void FitPage() => ZoomMode = ZoomMode.FitPage;

    public void SetZoom(double zoom)
    {
        ZoomMode = ZoomMode.Custom;
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
    }

    public void GoToPage(int page, PdfRect? rect = null)
    {
        CurrentPage = Math.Clamp(page + 1, 1, PageCount);
        ScrollRequested?.Invoke(page, rect);
    }

    [RelayCommand]
    private void NextPage() => GoToPage(Math.Min(CurrentPage, PageCount - 1));

    [RelayCommand]
    private void PreviousPage() => GoToPage(Math.Max(CurrentPage - 2, 0));

    // ---- Search --------------------------------------------------------------------------

    partial void OnSearchTextChanged(string value) => ClearSearch();

    partial void OnSearchMatchCaseChanged(bool value) => ClearSearch();

    private void ClearSearch()
    {
        _searchCancel?.Cancel();
        Hits.Clear();
        CurrentHit = -1;
        SearchStatus = "";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Enter in the find box: the first search runs it, later presses step through hits.</summary>
    [RelayCommand]
    private async Task FindNext()
    {
        if (Hits.Count == 0)
        {
            await RunSearchAsync();
        }
        else
        {
            ShowHit((CurrentHit + 1) % Hits.Count);
        }
    }

    [RelayCommand]
    private async Task FindPrevious()
    {
        if (Hits.Count == 0)
        {
            await RunSearchAsync();
        }
        else
        {
            ShowHit((CurrentHit - 1 + Hits.Count) % Hits.Count);
        }
    }

    private async Task RunSearchAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        _searchCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _searchCancel = cancel;
        SearchStatus = "Searching…";
        try
        {
            // From the current page to the end, then wrap, so the first hit is the nearest one after.
            var start = CurrentPage - 1;
            for (var i = 0; i < PageCount; i++)
            {
                var page = (start + i) % PageCount;
                var found = await Session.Pdfium.FindAsync(page, text, SearchMatchCase, cancel.Token);
                foreach (var rects in found)
                {
                    Hits.Add(new SearchHit(page, rects));
                }

                if (Hits.Count > 0 && CurrentHit < 0)
                {
                    ShowHit(0);
                }
            }

            SearchStatus = Hits.Count == 0 ? "No matches" : $"{CurrentHit + 1} of {Hits.Count}";
        }
        catch (OperationCanceledException)
        {
            // A newer search replaced this one.
        }
    }

    private void ShowHit(int index)
    {
        CurrentHit = index;
        var hit = Hits[index];
        SearchStatus = $"{index + 1} of {Hits.Count}";
        var r = hit.Rects.Count > 0 ? hit.Rects[0] : (PdfRect?)null;
        GoToPage(hit.Page, r);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public ValueTask DisposeAsync()
    {
        _searchCancel?.Cancel();
        return Session.DisposeAsync();
    }
}
