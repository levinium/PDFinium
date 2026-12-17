using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PDFinium.App.Controls;
using PDFinium.App.Services;
using PDFinium.App.ViewModels;
using PDFinium.App.Views;

namespace PDFinium.App;

public partial class MainWindow : Window, IShell
{
    private bool _closingConfirmed;

    public MainWindow()
    {
        InitializeComponent();

        // Link only looks pressed while its drag-an-area tool is on: linking what is picked
        // leaves it up.
        LinkButton.IsCheckedChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            LinkButton.SetCurrentValue(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty, Model?.Current?.Tool == EditorTool.Link));

        // Windows picks the title bar and taskbar sizes from the .ico, whose small sizes are drawn
        // for those sizes; a 256 px picture scaled down to 16 loses the frame. Elsewhere, the PNG.
        using (var icon = AssetLoader.Open(new Uri(OperatingSystem.IsWindows() ? "avares://PDFinium/Assets/pdfinium.ico" : "avares://PDFinium/Assets/pdfinium-256.png")))
        {
            Icon = new WindowIcon(icon);
        }
        Canvas.EditPropertiesRequested += (_, _) => Properties.FocusName();

        // Back from Settings, Default apps: the File tab says whether PDFs open here now.
        Activated += (_, _) => Model?.DefaultApp.Refresh();

        // The Comment tab shows the comments beside the page; the Forms tab, field properties.
        // Fields are built on the Forms tab and fill everywhere else.
        RibbonTabs.SelectionChanged += (_, _) =>
        {
            if (Model is { } model)
            {
                model.FormsTabShowing = RibbonTabs.SelectedIndex == 2;
                model.RibbonTab = RibbonTabs.SelectedIndex;
            }

            if (Model?.Current is { } doc && RibbonTabs.SelectedIndex is 2 or 3)
            {
                doc.SidePanel = RibbonTabs.SelectedIndex == 3 ? SidePanel.Comments : SidePanel.Properties;
            }
        };
        InitThumbnails();
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ThumbDropLine.IsVisible = false);
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Model is { } model)
        {
            BuildShortcuts(model);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.Current))
                {
                    WatchPages(model.Current);
                }

                if (args.PropertyName == nameof(MainViewModel.Current) && model.Current is { } doc)
                {
                    doc.PropertyChanged -= OnDocumentPropertyChanged;
                    doc.PropertyChanged += OnDocumentPropertyChanged;
                }
            };
        }
    }

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not DocumentViewModel doc || doc != Model?.Current)
        {
            return;
        }

        if (e.PropertyName == nameof(DocumentViewModel.HasProposals) && doc.HasProposals)
        {
            // Found fields are reviewed where fields are built (a Word form opens with some).
            RibbonTabs.SelectedIndex = 2;
        }
        else if (e.PropertyName == nameof(DocumentViewModel.IsFindOpen))
        {
            if (doc.IsFindOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { FindBox.Focus(); FindBox.SelectAll(); });
            }
            else
            {
                Canvas.Focus();
            }
        }
        else if (e.PropertyName == nameof(DocumentViewModel.CurrentPage) && Thumbs.SelectedIndex != doc.CurrentPage - 1
            && doc.SelectedPages.Count <= 1 && !doc.IsChangingPages)
        {
            _syncingThumbs = true;
            Thumbs.SelectedIndex = doc.CurrentPage - 1;
            if (Thumbs.SelectedItem != null)
            {
                Thumbs.ScrollIntoView(Thumbs.SelectedItem);
            }

            _syncingThumbs = false;
        }
    }

    private bool _syncingThumbs;

    private async void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (Model?.Current is not { } doc)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                await doc.FindPreviousCommand.ExecuteAsync(null);
            }
            else
            {
                await doc.FindNextCommand.ExecuteAsync(null);
            }
        }
        else if (e.Key == Key.Escape)
        {
            doc.CloseFindCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---- Shortcuts -----------------------------------------------------------------------

    /// <summary>
    /// Keyboard shortcuts with the platform's command key (Ctrl, or Cmd on macOS). Commands on the
    /// current document are looked up when the key is pressed, so they follow tab switches.
    /// </summary>
    private void BuildShortcuts(MainViewModel model)
    {
        var cmd = PlatformKeys.Command;
        KeyBindings.Clear();

        void Add(Key key, KeyModifiers extra, Func<ICommand?> command, Func<IEditsText, bool>? inText = null)
        {
            KeyBindings.Add(new KeyBinding
            {
                Gesture = new KeyGesture(key, cmd | extra),
                Command = new Forward(command, inText, FocusedText),
            });
        }

        DocumentViewModel? Doc() => model.Current;
        Add(Key.N, KeyModifiers.None, () => model.NewCommand);
        Add(Key.O, KeyModifiers.None, () => model.OpenCommand);
        Add(Key.S, KeyModifiers.None, () => model.SaveCommand);
        Add(Key.S, KeyModifiers.Shift, () => model.SaveAsCommand);
        Add(Key.P, KeyModifiers.None, () => model.PrintCommand);
        Add(Key.W, KeyModifiers.None, () => model.CloseCommand);
        // Words being typed on the page undo their own typing first, as Word does; other boxes leave undo to the document.
        Add(Key.Z, KeyModifiers.None, () => Doc()?.UndoCommand, t => t.Undo());
        Add(Key.Z, KeyModifiers.Shift, () => Doc()?.RedoCommand, t => t.Redo());
        Add(Key.Y, KeyModifiers.None, () => Doc()?.RedoCommand, t => t.Redo());
        Add(Key.F, KeyModifiers.None, () => Doc()?.OpenFindCommand);
        Add(Key.D, KeyModifiers.None, () => Doc()?.DuplicateCommand);
        // While typing on the page, Ctrl+K links the words picked in it; not in other boxes.
        Add(Key.K, KeyModifiers.None, () => Doc()?.LinkCommand, typing =>
        {
            if (typing.Owner.FindAncestorOfType<PageCanvas>() != null)
            {
                Doc()?.LinkCommand.Execute(null);
            }

            return true;
        });
        Add(Key.X, KeyModifiers.None, () => Doc()?.CutCommand, t => Did(t.Cut));
        Add(Key.C, KeyModifiers.None, () => Doc()?.CopyCommand, t => Did(t.Copy));
        Add(Key.V, KeyModifiers.None, () => Doc()?.PasteCommand, t => Did(t.Paste));
        Add(Key.A, KeyModifiers.None, () => Doc()?.SelectAllCommand, t => Did(t.SelectAll));
        Add(Key.OemPlus, KeyModifiers.None, () => Doc()?.ZoomInCommand);
        Add(Key.Add, KeyModifiers.None, () => Doc()?.ZoomInCommand);
        Add(Key.OemMinus, KeyModifiers.None, () => Doc()?.ZoomOutCommand);
        Add(Key.Subtract, KeyModifiers.None, () => Doc()?.ZoomOutCommand);
        Add(Key.D0, KeyModifiers.None, () => Doc()?.ActualSizeCommand);
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.PageDown), Command = new Forward(() => Doc()?.NextPageCommand) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.PageUp), Command = new Forward(() => Doc()?.PreviousPageCommand) });

        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, MacMenu(model, FocusedText));
        }
    }

    /// <summary>The text box with the cursor, if any: select all, cut, copy and paste belong to it then.</summary>
    private IEditsText? FocusedText() => FocusManager?.GetFocusedElement() switch
    {
        IEditsText words => words,
        TextBox box => new TextBoxEditing(box),
        _ => null,
    };

    private static bool Did(Action act)
    {
        act();
        return true;
    }

    /// <summary>A plain text box's editing, for the shortcuts: its own undo is left to the document.</summary>
    private sealed class TextBoxEditing(TextBox box) : IEditsText
    {
        public Visual Owner => box;

        public void Cut() => box.Cut();

        public void Copy() => box.Copy();

        public void Paste() => box.Paste();

        public void SelectAll() => box.SelectAll();

        public bool Undo() => false;

        public bool Redo() => false;
    }

    /// <summary>
    /// Passes a shortcut to whichever command is current when it fires, or, for the text
    /// editing ones, to the text box being typed in.
    /// </summary>
    private sealed class Forward(Func<ICommand?> target, Func<IEditsText, bool>? inText = null, Func<IEditsText?>? focusedText = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            if (inText != null && focusedText?.Invoke() is { } box && inText(box))
            {
                return;
            }

            if (target() is { } command && command.CanExecute(parameter))
            {
                command.Execute(parameter);
            }
        }
    }

    /// <summary>The macOS menu bar; on Windows and Linux the ribbon does this job.</summary>
    private static NativeMenu MacMenu(MainViewModel model, Func<IEditsText?> focusedText)
    {
        NativeMenuItem Item(string header, Func<ICommand?> command, KeyGesture? gesture = null, Func<IEditsText, bool>? inText = null) =>
            new(header) { Command = new Forward(command, inText, focusedText), Gesture = gesture };

        var cmd = KeyModifiers.Meta;
        return
        [
            new NativeMenuItem("File")
            {
                Menu =
                [
                    Item("New", () => model.NewCommand, new KeyGesture(Key.N, cmd)),
                    Item("Open…", () => model.OpenCommand, new KeyGesture(Key.O, cmd)),
                    Item("Save", () => model.SaveCommand, new KeyGesture(Key.S, cmd)),
                    Item("Save As…", () => model.SaveAsCommand, new KeyGesture(Key.S, cmd | KeyModifiers.Shift)),
                    Item("Print…", () => model.PrintCommand, new KeyGesture(Key.P, cmd)),
                    new NativeMenuItemSeparator(),
                    Item("Close", () => model.CloseCommand, new KeyGesture(Key.W, cmd)),
                ],
            },
            new NativeMenuItem("Edit")
            {
                Menu =
                [
                    Item("Undo", () => model.Current?.UndoCommand, new KeyGesture(Key.Z, cmd), t => t.Undo()),
                    Item("Redo", () => model.Current?.RedoCommand, new KeyGesture(Key.Z, cmd | KeyModifiers.Shift), t => t.Redo()),
                    new NativeMenuItemSeparator(),
                    Item("Cut", () => model.Current?.CutCommand, new KeyGesture(Key.X, cmd), t => Did(t.Cut)),
                    Item("Copy", () => model.Current?.CopyCommand, new KeyGesture(Key.C, cmd), t => Did(t.Copy)),
                    Item("Paste", () => model.Current?.PasteCommand, new KeyGesture(Key.V, cmd), t => Did(t.Paste)),
                    Item("Duplicate", () => model.Current?.DuplicateCommand, new KeyGesture(Key.D, cmd)),
                    Item("Delete", () => model.Current?.DeleteCommand),
                    Item("Select All", () => model.Current?.SelectAllCommand, new KeyGesture(Key.A, cmd), t => Did(t.SelectAll)),
                    new NativeMenuItemSeparator(),
                    Item("Find…", () => model.Current?.OpenFindCommand, new KeyGesture(Key.F, cmd)),
                ],
            },
            new NativeMenuItem("View")
            {
                Menu =
                [
                    Item("Zoom In", () => model.Current?.ZoomInCommand, new KeyGesture(Key.OemPlus, cmd)),
                    Item("Zoom Out", () => model.Current?.ZoomOutCommand, new KeyGesture(Key.OemMinus, cmd)),
                    Item("Actual Size", () => model.Current?.ActualSizeCommand, new KeyGesture(Key.D0, cmd)),
                    Item("Page Width", () => model.Current?.FitWidthCommand),
                    Item("Whole Page", () => model.Current?.FitPageCommand),
                ],
            },
        ];
    }

    // ---- Drag and drop -------------------------------------------------------------------

    private IEnumerable<string> DroppedPdfs(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>()
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || DocumentConverter.CanConvert(p) || (ImageLoader.CanLoad(p) && Model?.Current != null)) ?? [];

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var files = DroppedPdfs(e).ToList();
        e.DragEffects = files.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;

        // Over the thumbnails, PDFs go in between pages: the line shows where.
        var lineY = 0.0;
        var gap = files.Any(IsPdf) ? ThumbGapAt(e.GetPosition(Thumbs), out lineY) : -1;
        ThumbDropLine.IsVisible = gap >= 0;
        if (gap >= 0)
        {
            ThumbDropLine.Width = Math.Max(0, Thumbs.Bounds.Width - 24);
            Avalonia.Controls.Canvas.SetTop(ThumbDropLine, lineY - 1.5);
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        ThumbDropLine.IsVisible = false;
        await DropFilesAsync([.. DroppedPdfs(e)], e.GetPosition(Thumbs));
    }

    /// <summary>
    /// Files dropped on the window. PDFs dropped on the page thumbnails add their pages to this
    /// document where they land; anything else opens, as it does on the rest of the window.
    /// </summary>
    internal async Task DropFilesAsync(IReadOnlyList<string> paths, Point onThumbs)
    {
        var gap = ThumbGapAt(onThumbs, out _);
        var pdfs = gap >= 0 ? paths.Where(IsPdf).ToList() : [];
        if (pdfs.Count > 0 && Model?.Current is { } doc)
        {
            await Model.InsertPdfsAtAsync(doc, pdfs, gap);
        }

        foreach (var path in paths.Except(pdfs))
        {
            await Model!.OpenPathAsync(path);
        }
    }

    private static bool IsPdf(string path) => path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The gap between pages at a point on the thumbnails, or -1 when it isn't over them.</summary>
    private int ThumbGapAt(Point onThumbs, out double lineY)
    {
        lineY = 0;
        return Model?.Current is { IsChangingPages: false, PageCount: > 0 } doc && Thumbs.IsEffectivelyVisible && new Rect(Thumbs.Bounds.Size).Contains(onThumbs)
            ? GapAt(onThumbs, doc.PageCount, out lineY)
            : -1;
    }

    // ---- Closing -------------------------------------------------------------------------

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed || Model == null || Model.Documents.Count == 0)
        {
            return;
        }

        // Ask about each unsaved document first; close for real only if none was cancelled.
        e.Cancel = true;
        if (await Model.CloseAllAsync())
        {
            _closingConfirmed = true;
            Close();
        }
    }

    // ---- IShell --------------------------------------------------------------------------

    private static readonly FilePickerFileType PdfType = new("PDF documents")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf"],
    };

    private static readonly FilePickerFileType WordType = new("Word documents")
    {
        Patterns = [.. DocumentConverter.Extensions.Select(e => "*" + e)],
        MimeTypes = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/msword", "application/rtf", "application/vnd.oasis.opendocument.text"],
        AppleUniformTypeIdentifiers = ["org.openxmlformats.wordprocessingml.document", "com.microsoft.word.doc", "public.rtf", "org.oasis-open.opendocument.text"],
    };

    private static readonly FilePickerFileType PdfOrWordType = new("PDF and Word documents")
    {
        Patterns = [.. PdfType.Patterns!, .. WordType.Patterns!],
        MimeTypes = [.. PdfType.MimeTypes!, .. WordType.MimeTypes!],
        AppleUniformTypeIdentifiers = [.. PdfType.AppleUniformTypeIdentifiers!, .. WordType.AppleUniformTypeIdentifiers!],
    };

    public async Task<IReadOnlyList<string>> PickPdfsToOpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open PDF",
            AllowMultiple = true,
            FileTypeFilter = [PdfOrWordType, PdfType, WordType, FilePickerFileTypes.All],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<IReadOnlyList<string>> PickWordDocumentsAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Make a fillable PDF from a Word document",
            AllowMultiple = true,
            FileTypeFilter = [WordType, FilePickerFileTypes.All],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private static readonly FilePickerFileType ImageType = new("Pictures")
    {
        Patterns = [.. ImageLoader.Extensions.Select(e => "*" + e)],
        MimeTypes = ["image/png", "image/jpeg", "image/gif", "image/bmp", "image/webp"],
        AppleUniformTypeIdentifiers = ["public.png", "public.jpeg", "com.compuserve.gif", "com.microsoft.bmp", "org.webmproject.webp"],
    };

    public async Task<string?> PickImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add a picture",
            AllowMultiple = false,
            FileTypeFilter = [ImageType],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public void OpenUrl(string url) => _ = Launcher.LaunchUriAsync(new Uri(url));

    public void CopyText(string text)
    {
        if (Clipboard is { } clipboard)
        {
            _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    public async Task<string?> PickSavePathAsync(string suggestedName, bool inDocuments = false)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save PDF",
            SuggestedStartLocation = inDocuments ? await StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents) : null,
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public Task<IReadOnlyList<int>?> AskWordPagesAsync(int pageCount, int currentPage, IReadOnlyList<int> picked) =>
        OutputDialogs.AskWordPagesAsync(this, pageCount, currentPage, picked);

    public Task<IReadOnlyList<int>?> AskRecognizeTextAsync(int pageCount, int currentPage, IReadOnlyList<int> picked) =>
        OutputDialogs.AskRecognizeTextAsync(this, pageCount, currentPage, picked);

    public Task<CertificateSignChoice?> AskCertificateSignAsync(IReadOnlyList<string> certificates, IReadOnlyList<string> emptyFields, int currentPage, bool hasPicture) =>
        OutputDialogs.AskCertificateSignAsync(this, certificates, emptyFields, currentPage, hasPicture);

    public async Task<string?> PickWordSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as Word",
            SuggestedFileName = suggestedName,
            DefaultExtension = "docx",
            FileTypeChoices = [new FilePickerFileType("Word document") { Patterns = ["*.docx"] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<SaveChoice> AskSaveChangesAsync(string documentName)
    {
        var choice = await Dialog.ShowAsync(this, "Save changes?", $"Do you want to save the changes you made to \"{documentName}\"?", ["Save", "Don't Save", "Cancel"], cancelIndex: 2);
        return choice switch { 0 => SaveChoice.Save, 1 => SaveChoice.DontSave, _ => SaveChoice.Cancel };
    }

    public Task<string?> AskPasswordAsync(string fileName) => Dialog.AskPasswordAsync(this, fileName);

    public Task<string?> AskPermissionsPasswordAsync(string fileName, bool again) =>
        Dialog.AskSecretAsync(this, "Permissions password",
            (again ? "That isn't the permissions password. " : "") + $"The owner of \"{fileName}\" limits what can be done with it. Enter its permissions password to lift the limits.",
            "Unlock");

    public Task<PDFinium.Core.Pdf.ShrinkOptions?> AskShrinkAsync() => ShrinkDialog.AskAsync(this);

    public Task<FlattenChoice?> AskFlattenAsync(int fields, int comments) => OutputDialogs.AskFlattenAsync(this, fields, comments);

    public Task<PDFinium.Core.Pdf.SanitizeParts?> AskSanitizeAsync() => OutputDialogs.AskSanitizeAsync(this);

    public Task<FindRedactChoice?> AskFindRedactAsync() => OutputDialogs.AskFindRedactAsync(this);

    public Task<IReadOnlyList<string>?> AskCombineAsync(IReadOnlyList<string> files) =>
        OutputDialogs.AskCombineAsync(this, files, () => PickPdfsToInsertAsync("Add files to combine"));

    public Task<PDFinium.Core.SplitRule?> AskSplitAsync(string pagesText, bool hasBookmarks) => OutputDialogs.AskSplitAsync(this, pagesText, hasBookmarks);

    public Task<FillCopiesChoice?> AskFillCopiesAsync(string fileName, PDFinium.Core.Data.SheetData data, IReadOnlyDictionary<string, int> matches, IReadOnlyList<string> unmatched) =>
        OutputDialogs.AskFillCopiesAsync(this, fileName, data, matches, unmatched);

    private static readonly FilePickerFileType TableType = new("Tables (CSV or Excel)")
    {
        Patterns = ["*.csv", "*.tsv", "*.txt", "*.xlsx"],
        MimeTypes = ["text/csv", "text/tab-separated-values", "text/plain", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"],
        AppleUniformTypeIdentifiers = ["public.comma-separated-values-text", "public.tab-separated-values-text", "public.plain-text", "org.openxmlformats.spreadsheetml.sheet"],
    };

    public async Task<string?> PickDataFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the table to fill copies from",
            AllowMultiple = false,
            FileTypeFilter = [TableType, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public Task<SignatureChoice?> AskSignatureAsync(PDFinium.Core.Signatures.SignatureStore store) => SignatureDialog.AskAsync(this, store, PickImageAsync);

    public Task<ExportChoice?> AskExportAsync(int pageCount, int currentPage, IReadOnlyList<int> picked) =>
        OutputDialogs.AskExportAsync(this, pageCount, currentPage, picked);

    public async Task<PrintRequest?> AskPrintAsync(int pageCount, int currentPage, IReadOnlyList<int> picked)
    {
        if (OperatingSystem.IsWindows())
        {
            var owner = TryGetPlatformHandle()?.Handle ?? 0;
            return PDFinium.Pdfium.WindowsPrinting.Ask(owner, pageCount, currentPage) is { } choice
                ? new PrintRequest(choice.Hdc, null, 1, choice.Pages)
                : null;
        }

        var (printers, preferred) = await Services.UnixPrinting.PrintersAsync();
        if (printers.Count == 0)
        {
            await ShowMessageAsync("No printers", "PDFinium can't find a printer. Add one in your system's printer settings, then try again.");
            return null;
        }

        return await OutputDialogs.AskPrintAsync(this, printers, preferred, pageCount, currentPage, picked);
    }

    public Task<ProtectionChoice?> AskProtectionAsync(PDFinium.Core.ProtectionStatus now, PDFinium.Core.Protection? pending) =>
        ProtectionDialog.AskAsync(this, now, pending);

    public Task ShowMessageAsync(string title, string message) => Dialog.ShowAsync(this, title, message, ["OK"], cancelIndex: 0);

    public async Task<bool> ConfirmAsync(string title, string message, string yes, string no) =>
        await Dialog.ShowAsync(this, title, message, [yes, no], cancelIndex: 1) == 0;

    public void ApplyTheme(ThemeChoice theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                ThemeChoice.Light => ThemeVariant.Light,
                ThemeChoice.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Canvas.Focus();
    }
}
