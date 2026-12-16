using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.App.Services;
using PDFinium.Core;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

public enum SaveChoice
{
    Save,
    DontSave,
    Cancel,
}

/// <summary>What the window does for the view model: pickers and questions.</summary>
public interface IShell
{
    /// <summary>PDFs, and Word documents to convert.</summary>
    Task<IReadOnlyList<string>> PickPdfsToOpenAsync();

    Task<IReadOnlyList<string>> PickWordDocumentsAsync();

    Task<string?> PickImageAsync();

    /// <summary>Any files, to attach to the document.</summary>
    Task<IReadOnlyList<string>> PickFilesToAttachAsync();

    /// <summary>Where to save an attached file.</summary>
    Task<string?> PickAttachmentSavePathAsync(string suggestedName);

    /// <summary>Opens a file in the program the system uses for it.</summary>
    void OpenFile(string path);

    Task<PDFinium.Core.Document.DocumentInfo?> AskPropertiesAsync(PDFinium.Core.Document.DocumentInfo info, string fileName, int pageCount);

    void OpenUrl(string url);

    /// <summary>Asks where to save; <paramref name="inDocuments"/> starts in the Documents folder rather than the last one used.</summary>
    Task<string?> PickSavePathAsync(string suggestedName, bool inDocuments = false);

    /// <summary>Puts text on the clipboard.</summary>
    void CopyText(string text);

    Task<string?> PickWordSavePathAsync(string suggestedName);

    Task<IReadOnlyList<int>?> AskWordPagesAsync(int pageCount, int currentPage, IReadOnlyList<int> picked);

    Task<IReadOnlyList<int>?> AskRecognizeTextAsync(int pageCount, int currentPage, IReadOnlyList<int> picked);

    Task<Views.CertificateSignChoice?> AskCertificateSignAsync(IReadOnlyList<string> certificates, IReadOnlyList<string> emptyFields, int currentPage, bool hasPicture);

    /// <summary>PDFs whose pages go into the open document, or into a new one (several allowed).</summary>
    Task<IReadOnlyList<string>> PickPdfsToInsertAsync(string title = "Insert pages from");

    /// <summary>The order Combine Files joins PDFs in, with a way to add more; null if cancelled.</summary>
    Task<IReadOnlyList<string>?> AskCombineAsync(IReadOnlyList<string> files);

    Task<string?> PickFolderAsync(string title);

    Task<PageSizeChoice?> AskPageSizeAsync(double width, double height, string pages);

    Task<CropChoice?> AskCropAsync(string pages);

    /// <summary>Asks where a link goes; <paramref name="current"/> starts it off. Null if cancelled.</summary>
    Task<Views.HeaderFooterChoice?> AskHeaderFooterAsync(PDFinium.Core.HeaderFooter start, int pageCount, int pickedCount, bool bates);

    Task<Views.WatermarkChoice?> AskWatermarkAsync(PDFinium.Core.Watermark start, int pageCount, int pickedCount, Func<Task<Views.ChosenPicture?>> pickPicture);

    Task<Views.BackgroundChoice?> AskBackgroundAsync(PDFinium.Core.PageBackground start, int pageCount, int pickedCount, Func<Task<Views.ChosenPicture?>> pickPicture);

    Task<PDFinium.Core.Annotations.LinkTarget?> AskLinkAsync(PDFinium.Core.Annotations.LinkTarget? current, int pageCount, int currentPage);

    Task<SaveChoice> AskSaveChangesAsync(string documentName);

    Task<string?> AskPasswordAsync(string fileName);

    /// <summary>Asks for the permissions password that lifts a file's limits.</summary>
    Task<string?> AskPermissionsPasswordAsync(string fileName, bool again);

    Task<PDFinium.Core.Pdf.ShrinkOptions?> AskShrinkAsync();

    Task<Views.FlattenChoice?> AskFlattenAsync(int fields, int comments);

    Task<PDFinium.Core.Pdf.SanitizeParts?> AskSanitizeAsync();

    Task<Views.FindRedactChoice?> AskFindRedactAsync();

    Task<PDFinium.Core.SplitRule?> AskSplitAsync(string pagesText, bool hasBookmarks);

    Task<string?> PickDataFileAsync();

    Task<Views.FillCopiesChoice?> AskFillCopiesAsync(string fileName, PDFinium.Core.Data.SheetData data, IReadOnlyDictionary<string, int> matches, IReadOnlyList<string> unmatched);

    Task<Views.SignatureChoice?> AskSignatureAsync(PDFinium.Core.Signatures.SignatureStore store);

    Task<Views.ExportChoice?> AskExportAsync(int pageCount, int currentPage, IReadOnlyList<int> picked);

    /// <summary>Asks which printer and pages: the system's dialog on Windows, PDFinium's for CUPS elsewhere.</summary>
    Task<Views.PrintRequest?> AskPrintAsync(int pageCount, int currentPage, IReadOnlyList<int> picked);

    Task<Views.ProtectionChoice?> AskProtectionAsync(PDFinium.Core.ProtectionStatus now, PDFinium.Core.Protection? pending);

    Task ShowMessageAsync(string title, string message);

    Task<bool> ConfirmAsync(string title, string message, string yes, string no);

    void ApplyTheme(ThemeChoice theme);
}

/// <summary>The window: open documents as tabs, the ribbon's file commands, recent files.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IShell _shell;
    private readonly System.Timers.Timer _autosave = new(TimeSpan.FromSeconds(30)) { AutoReset = true };

    public MainViewModel(IShell shell, AppSettings settings)
    {
        _shell = shell;
        Settings = settings;
        Recent = new ObservableCollection<string>(settings.RecentFiles);
        Update = new UpdateViewModel(CloseAllAsync);
        _autosave.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Autosave);
        _autosave.Start();
    }

    public AppSettings Settings { get; }

    public UpdateViewModel Update { get; }

    /// <summary>The File tab's offer to open PDFs in PDFinium.</summary>
    public DefaultAppViewModel DefaultApp
    {
        get => _defaultApp;
        internal set => SetProperty(ref _defaultApp, value);
    }

    private DefaultAppViewModel _defaultApp = new();

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    public ObservableCollection<string> Recent { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(WindowTitle))]
    public partial DocumentViewModel? Current { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    /// <summary>Something slow is running (a Word conversion); the status bar shows progress.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool HasDocument => Current != null;

    public string WindowTitle => Current == null ? "PDFinium" : Current.Title + " - PDFinium";

    public bool ShowThumbnails
    {
        get => Settings.ShowThumbnails;
        set
        {
            Settings.ShowThumbnails = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool ShowProperties
    {
        get => Settings.ShowProperties;
        set
        {
            Settings.ShowProperties = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Fillable areas tinted in every document, so empty fields are easy to find.</summary>
    public bool HighlightFields
    {
        get => Settings.HighlightFields;
        set
        {
            Settings.HighlightFields = value;
            Settings.Save();
            foreach (var doc in Documents)
            {
                doc.HighlightFields = value;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// The Forms tab is showing. Fields are built there; on every other tab they fill, so a form
    /// someone opens to fill in works without looking for a mode.
    /// </summary>
    public bool FormsTabShowing
    {
        get;
        set
        {
            field = value;
            foreach (var doc in Documents)
            {
                doc.OnFormsTab = value;
            }
        }
    }

    /// <summary>The ribbon tab showing (0 File, 1 Home, 2 Forms, 3 Comment, 4 Pages, 5 Protect, 6 View).</summary>
    public int RibbonTab
    {
        get;
        set
        {
            field = value;
            foreach (var doc in Documents)
            {
                doc.RibbonTab = value;
            }
        }
    } = 1;

    /// <summary>The name put on new comments; the computer's user name until the user sets one.</summary>
    public string CommentAuthor
    {
        get => Settings.CommentAuthor.Trim().Length > 0 ? Settings.CommentAuthor : Environment.UserName;
        set
        {
            Settings.CommentAuthor = value.Trim() == Environment.UserName ? "" : value.Trim();
            Settings.Save();
            OnPropertyChanged();
        }
    }

    public ThemeChoice Theme
    {
        get => Settings.Theme;
        set
        {
            Settings.Theme = value;
            Settings.Save();
            _shell.ApplyTheme(value);
            OnPropertyChanged();
        }
    }

    partial void OnCurrentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.PropertyChanged -= OnCurrentPropertyChanged;

            // The last message was about the tab being left.
            Status = "";
        }

        if (newValue != null)
        {
            newValue.PropertyChanged += OnCurrentPropertyChanged;
        }

        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private void OnCurrentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Title))
        {
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    // ---- Open ----------------------------------------------------------------------------

    [RelayCommand]
    private async Task Open()
    {
        foreach (var path in await _shell.PickPdfsToOpenAsync())
        {
            await OpenPathAsync(path);
        }
    }

    [RelayCommand]
    private Task OpenRecent(string path) => OpenPathAsync(path);

    [RelayCommand]
    private void ShowComments()
    {
        ShowProperties = true;
        if (Current != null)
        {
            Current.SidePanel = SidePanel.Comments;
        }
    }

    /// <summary>Puts a picture on the current page: picked from a file, or a file dropped on the window.</summary>
    [RelayCommand]
    private async Task InsertImage()
    {
        if (Current != null && await _shell.PickImageAsync() is { } path)
        {
            await InsertImageAsync(path);
        }
    }

    public async Task InsertImageAsync(string path)
    {
        if (Current is not { } doc)
        {
            return;
        }

        try
        {
            var image = await Task.Run(() => ImageLoader.Load(path));
            doc.AddImage(image);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't add this picture", e.Message);
        }
    }

    /// <summary>Puts a picture into the current page itself (not as a comment).</summary>
    [RelayCommand]
    private async Task AddPagePicture()
    {
        if (Current is not { } doc || await _shell.PickImageAsync() is not { } path)
        {
            return;
        }

        try
        {
            doc.AddPagePicture(await Task.Run(() => ImageLoader.Load(path)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't add this picture", e.Message);
        }
    }

    /// <summary>Puts a different picture in place of the page's own picture picked with Edit.</summary>
    [RelayCommand]
    private async Task ReplacePicture()
    {
        if (Current is not { SelectedItem: PDFinium.Core.Text.PagePicture picture } doc || await _shell.PickImageAsync() is not { } path)
        {
            return;
        }

        try
        {
            var image = await Task.Run(() => ImageLoader.Load(path));
            doc.Session.ReplacePicture(picture, image);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't use this picture", e.Message);
        }
    }

    [RelayCommand]
    private async Task ImportWord()
    {
        foreach (var path in await _shell.PickWordDocumentsAsync())
        {
            await ImportAsync(path);
        }
    }

    /// <summary>
    /// Turns a Word (or RTF, OpenDocument) file into a PDF with Word or LibreOffice, opens it as a
    /// new unsaved document and runs Find fields on it, so a Word form becomes a fillable PDF.
    /// </summary>
    public async Task ImportAsync(string path)
    {
        var name = Path.GetFileName(path);
        var converter = DocumentConverter.Available();
        if (converter == null)
        {
            var message = OperatingSystem.IsWindows()
                ? "Turning a Word document into a PDF needs Microsoft Word or LibreOffice, a free office suite. Neither is installed on this computer."
                : "Turning a Word document into a PDF needs LibreOffice, a free office suite, which isn't installed on this computer. You can also save the document as PDF from Word, open that here and use Find fields.";
            if (await _shell.ConfirmAsync("Word documents need a converter", message, "Get LibreOffice", "Close"))
            {
                _shell.OpenUrl(DocumentConverter.LibreOfficeUrl);
            }

            return;
        }

        IsBusy = true;
        Status = $"Converting {name} with {DocumentConverter.Describe(converter.Value)}…";
        try
        {
            var result = await DocumentConverter.ConvertAsync(path, converter);
            var session = await DocumentSession.OpenAsync(result.Pdf, path: null);
            session.SuggestedName = Path.GetFileNameWithoutExtension(path) + ".pdf";
            var doc = new DocumentViewModel(session);
            Add(doc);
            Remember(Path.GetFullPath(path));
            Status = $"Converted {name} with {DocumentConverter.Describe(result.Converter)}. Looking for fields…";
            await doc.FindFieldsCommand.ExecuteAsync(null);
            if (!doc.HasProposals)
            {
                Status = $"Converted {name}. No blanks to turn into fields were found; add fields from the Forms tab, then save.";
            }
        }
        catch (ConversionException e)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't convert this document", e.Message);
        }
        catch (Exception e) when (e is PdfiumException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't convert this document", $"The PDF made from \"{name}\" couldn't be opened: {e.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>A new document with one blank page in the local paper size, ready for fields.</summary>
    [RelayCommand]
    private async Task New()
    {
        var (width, height) = BlankPdf.LocalPaper();
        var session = await DocumentSession.OpenAsync(BlankPdf.Create(width, height), path: null);
        Add(new DocumentViewModel(session));
        Status = "New blank page. Add fields from the Forms tab, then save.";
    }

    /// <summary>Opens a file, or switches to it if it is already open.</summary>
    public async Task OpenPathAsync(string path)
    {
        var full = Path.GetFullPath(path);
        var open = Documents.FirstOrDefault(d => d.Session.Path != null && string.Equals(Path.GetFullPath(d.Session.Path), full, StringComparison.OrdinalIgnoreCase));
        if (open != null)
        {
            Current = open;
            return;
        }

        if (!File.Exists(full))
        {
            await _shell.ShowMessageAsync("File not found", $"\"{Path.GetFileName(full)}\" isn't there any more. It may have been moved or deleted.");
            Recent.Remove(path);
            Settings.RecentFiles.Remove(path);
            Settings.Save();
            return;
        }

        if (ImageLoader.CanLoad(full) && Current != null)
        {
            await InsertImageAsync(full);
            return;
        }

        if (DocumentConverter.CanConvert(full))
        {
            await ImportAsync(full);
            return;
        }

        string? password = null;
        while (true)
        {
            try
            {
                Status = "Opening " + Path.GetFileName(full) + "…";
                var session = await DocumentSession.OpenAsync(full, password);
                Add(new DocumentViewModel(session));
                Remember(full);
                Status = session.KeptFieldCount > 0
                    ? $"{session.KeptFieldCount} field(s) here (buttons or signed signatures) are kept as they are."
                    : "";
                if (session.Protection.Limited)
                {
                    Status = $"The owner of this file allows others to {Views.ProtectionDialog.Describe(session.Protection.Allowed)}. Protect > Unlock lifts the limits.";
                }

                if (session.HadXfa)
                {
                    await _shell.ShowMessageAsync("Dynamic form", "This PDF also contains an XFA (dynamic) form. PDFinium edits its standard form fields; saving removes the XFA part so every viewer shows the same fields.");
                }

                return;
            }
            catch (PdfiumException e) when (e.Error == PdfiumError.Password)
            {
                password = await _shell.AskPasswordAsync(Path.GetFileName(full));
                if (password == null)
                {
                    Status = "";
                    return;
                }
            }
            catch (Exception e) when (e is PdfiumException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
            {
                Status = "";
                await _shell.ShowMessageAsync("Can't open this file", e is PdfiumException ? e.Message : $"PDFinium couldn't read \"{Path.GetFileName(full)}\": {e.Message}");
                return;
            }
        }
    }

    private void Add(DocumentViewModel doc)
    {
        doc.Notice += message => Status = message;
        doc.AuthorSource = () => CommentAuthor;
        doc.AskLink = (current, page) => _shell.AskLinkAsync(current, doc.PageCount, page);
        doc.OpenUrl = _shell.OpenUrl;
        doc.CopyText = _shell.CopyText;
        doc.Confirm = _shell.ConfirmAsync;
        doc.PickFilesToAttach = _shell.PickFilesToAttachAsync;
        doc.PickAttachmentSavePath = _shell.PickAttachmentSavePathAsync;
        doc.OpenFile = _shell.OpenFile;
        doc.SignField = field => SignAsync(doc, field);
        doc.OnFormsTab = FormsTabShowing;
        doc.RibbonTab = RibbonTab;
        doc.HighlightFields = HighlightFields;
        Documents.Add(doc);
        Current = doc;
    }

    private void Remember(string path)
    {
        Settings.AddRecent(path);
        Recent.Clear();
        foreach (var r in Settings.RecentFiles)
        {
            Recent.Add(r);
        }
    }

    [RelayCommand]
    private void ClearRecent()
    {
        Settings.RecentFiles.Clear();
        Settings.Save();
        Recent.Clear();
    }

    // ---- Save ----------------------------------------------------------------------------

    private bool CanSaveCurrent() => Current != null;

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private Task<bool> Save() => SaveAsync(Current!, saveAs: false);

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private Task<bool> SaveAs() => SaveAsync(Current!, saveAs: true);

    // ---- Pages ---------------------------------------------------------------------------

    /// <summary>Puts the pages of other PDFs after the picked pages: combining files.</summary>
    [RelayCommand]
    private async Task InsertPagesFromFile()
    {
        if (Current is not { } doc || doc.IsChangingPages)
        {
            return;
        }

        var files = await ReadPdfsAsync(await _shell.PickPdfsToInsertAsync(), "Can't add these pages");
        if (files.Count > 0)
        {
            await RunPageChangeAsync(() => doc.InsertFilesAsync(files));
        }
    }

    /// <summary>
    /// PDFs dropped on the page thumbnails: their pages go in at <paramref name="gap"/> (0 before
    /// the first page, the page count after the last).
    /// </summary>
    public async Task InsertPdfsAtAsync(DocumentViewModel doc, IReadOnlyList<string> paths, int gap)
    {
        if (doc.IsChangingPages)
        {
            return;
        }

        var files = await ReadPdfsAsync(paths, "Can't add these pages");
        if (files.Count > 0)
        {
            await RunPageChangeAsync(() => doc.InsertFilesAsync(files, gap));
        }
    }

    /// <summary>Joins several PDFs, in the order the user sets, into one new unsaved document.</summary>
    [RelayCommand]
    private async Task CombineFiles()
    {
        var picked = await _shell.PickPdfsToInsertAsync("Combine files");
        if (picked.Count > 0 && await _shell.AskCombineAsync(picked) is { } ordered)
        {
            await CombineAsync(ordered);
        }
    }

    /// <summary>Opens a new unsaved document made of these PDFs' pages, in this order.</summary>
    public async Task CombineAsync(IReadOnlyList<string> ordered)
    {
        var files = await ReadPdfsAsync(ordered, "Can't combine this file");
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            var session = await DocumentSession.OpenAsync(files[0].Bytes, path: null);
            session.SuggestedName = "Combined.pdf";
            var doc = new DocumentViewModel(session);
            Add(doc);
            if (files.Count > 1)
            {
                await RunPageChangeAsync(() => doc.InsertFilesAsync(files[1..], doc.PageCount));
            }

            doc.GoToPage(0);
            Status = $"Combined {files.Count} files into {doc.PageCount} pages. Save to keep the new document.";
        }
        catch (Exception e) when (e is PdfiumException or IOException or InvalidOperationException or ArgumentException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            await _shell.ShowMessageAsync("Can't combine these files", e.Message);
        }
    }

    /// <summary>The PDFs that can be read, with their page counts; each one that can't is reported.</summary>
    private async Task<List<(byte[] Bytes, int Pages)>> ReadPdfsAsync(IEnumerable<string> paths, string problem)
    {
        var files = new List<(byte[] Bytes, int Pages)>();
        foreach (var path in paths)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(path);
                if (await PdfiumDocument.CountPagesAsync(bytes) is not { } count)
                {
                    await _shell.ShowMessageAsync(problem, $"\"{Path.GetFileName(path)}\" is damaged, isn't a PDF, or needs a password.");
                    continue;
                }

                files.Add((bytes, count));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await _shell.ShowMessageAsync(problem, e.Message);
            }
        }

        return files;
    }

    /// <summary>Copies the picked pages into a new file, and opens it.</summary>
    [RelayCommand]
    private async Task ExtractPages()
    {
        if (Current is not { } doc)
        {
            return;
        }

        var pages = doc.TargetPages;
        var name = Path.GetFileNameWithoutExtension(doc.Session.DisplayName) + " " + PageRange(pages) + ".pdf";
        if (await _shell.PickSavePathAsync(name) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, await doc.Session.ExtractPagesAsync(pages));
            await OpenPathAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PdfiumException)
        {
            await _shell.ShowMessageAsync("Can't make the new file", e.Message);
        }
    }

    /// <summary>
    /// The picked pages (every page when one or none is picked) as several files in a folder: one
    /// per page, per so many pages, per bookmark, or per value after a label.
    /// </summary>
    [RelayCommand]
    private async Task SplitPages()
    {
        if (Current is not { } doc)
        {
            return;
        }

        var picked = doc.SelectedPages.Count > 1;
        var pages = picked ? doc.SelectedPages : [.. Enumerable.Range(0, doc.PageCount)];
        var pagesText = picked ? $"the {pages.Count} picked pages" : doc.PageCount == 1 ? "the page" : $"all {doc.PageCount} pages";
        if (await _shell.AskSplitAsync(pagesText, doc.Session.Outline.Count > 0) is not { } rule)
        {
            return;
        }

        IsBusy = true;
        try
        {
            Status = "Working out the files…";
            var parts = await doc.Session.PlanSplitAsync(rule, pages);
            if (rule is PDFinium.Core.SplitRule.WhereTextChanges byText && parts.Count == 1 && parts[0].Name.StartsWith(Path.GetFileNameWithoutExtension(doc.Session.DisplayName) + " page", StringComparison.Ordinal))
            {
                Status = "";
                await _shell.ShowMessageAsync("Label not found", $"No page has \"{byText.Label}\" followed by words, so there is nothing to split by. Check the label as the pages show it; text in a scanned picture can't be read.");
                return;
            }

            if (await _shell.PickFolderAsync($"Choose where the {parts.Count} files go") is not { } folder)
            {
                Status = "";
                return;
            }

            using var progress = new StatusProgress(text => Status = text, done => $"Saving file {done} of {parts.Count}…");
            var files = await doc.Session.SaveSplitAsync(parts, folder, progress);
            Status = $"Saved {(files.Count == 1 ? "1 file" : $"{files.Count} files")} in \"{Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}\".";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PdfiumException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save the pages", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>A new paper size for the picked pages, scaling their content or not.</summary>
    [RelayCommand]
    private async Task ResizePages()
    {
        if (Current is { IsChangingPages: false } doc && await _shell.AskPageSizeAsync(doc.TargetSize.Width, doc.TargetSize.Height, doc.PagesSummary) is { } size)
        {
            await RunPageChangeAsync(() => doc.ResizePagesAsync(size));
        }
    }

    /// <summary>The last header and footer used, to start the next one from.</summary>
    private PDFinium.Core.HeaderFooter _lastHeaderFooter = new() { BottomCenter = "Page {page} of {pages}" };

    /// <summary>Puts words at the top and bottom of pages: page numbers, dates, Bates numbers.</summary>
    [RelayCommand]
    private Task AddHeaderFooter() => StampPagesAsync(bates: false);

    [RelayCommand]
    private Task AddBatesNumbers() => StampPagesAsync(bates: true);

    private async Task StampPagesAsync(bool bates)
    {
        if (Current is not { IsChangingPages: false } doc || !doc.Session.CanSave)
        {
            return;
        }

        var start = bates
            ? _lastHeaderFooter with { TopLeft = "", TopCenter = "", TopRight = "", BottomLeft = "", BottomCenter = "", BottomRight = "{bates}" }
            : _lastHeaderFooter;
        if (await _shell.AskHeaderFooterAsync(start, doc.PageCount, doc.SelectedPages.Count, bates) is not { } choice)
        {
            return;
        }

        if (!bates)
        {
            _lastHeaderFooter = choice.Spec;
        }

        IReadOnlyList<int> pages = choice.AllPages ? [.. Enumerable.Range(0, doc.PageCount)] : [.. doc.SelectedPages.Order()];
        var done = doc.Session.AddHeaderFooter(choice.Spec, pages, DateTime.Now);
        var skipped = pages.Count - done;
        Status = (done == 1 ? "Added to 1 page." : $"Added to {done} pages.") + (skipped switch { 0 => "", 1 => " 1 page turned on its side was left out.", _ => $" {skipped} pages turned on their side were left out." });
    }

    /// <summary>The last watermark and background used, to start the next from.</summary>
    private PDFinium.Core.Watermark _lastWatermark = new();
    private PDFinium.Core.PageBackground _lastBackground = new();

    /// <summary>Signatures kept on this computer, in PDFinium's own folder.</summary>
    private static PDFinium.Core.Signatures.SignatureStore Signatures => new(Path.Combine(AppPaths.Root, "Signatures"));

    /// <summary>Places a signature: typed, drawn, from a picture, or one kept from before.</summary>
    [RelayCommand]
    private Task Sign() => Current is { } doc ? SignAsync(doc, null) : Task.CompletedTask;

    private async Task SignAsync(DocumentViewModel doc, PDFinium.Core.Forms.FormField? field)
    {
        var store = Signatures;
        if (await _shell.AskSignatureAsync(store) is not { } choice)
        {
            return;
        }

        if (choice.Keep)
        {
            try
            {
                store.Save(choice.Image);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Status = "The signature is placed but couldn't be kept for next time: " + e.Message;
            }
        }

        doc.AddSignature(choice.Image, field);
        if (field == null)
        {
            Status = "Signature placed. Drag it where it goes, and drag a corner to resize it.";
        }
    }

    /// <summary>One filled copy of the form for each row of a CSV file or Excel workbook.</summary>
    [RelayCommand]
    private async Task FillCopies()
    {
        if (Current is not { } doc)
        {
            return;
        }

        if (doc.Session.CantFillCopiesReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't fill copies", reason);
            return;
        }

        if (await _shell.PickDataFileAsync() is not { } file)
        {
            return;
        }

        PDFinium.Core.Data.SheetData data;
        try
        {
            data = PDFinium.Core.Data.SheetData.Read(file);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't read the table", e.Message);
            return;
        }

        var matches = doc.Session.MatchColumns(data.Columns);
        var names = doc.Session.Fields.Where(f => f.Kind != PDFinium.Core.Forms.FieldKind.Signature).Select(f => f.Name).Distinct().ToList();
        if (matches.Count == 0)
        {
            await _shell.ShowMessageAsync("No column matches a field",
                "Each column heading in the first row must be a field's name, such as: " + string.Join(", ", names.Take(6)) + (names.Count > 6 ? ", …" : "") + ".");
            return;
        }

        if (!data.Rows.Any(r => r.Any(c => c.Length > 0)))
        {
            await _shell.ShowMessageAsync("No rows to fill", "The table has headings but no rows under them.");
            return;
        }

        var unmatched = names.Where(n => !matches.ContainsKey(n)).ToList();
        if (await _shell.AskFillCopiesAsync(Path.GetFileName(file), data, matches, unmatched) is not { } choice
            || await _shell.PickFolderAsync("Choose a folder for the filled copies") is not { } folder)
        {
            return;
        }

        IsBusy = true;
        try
        {
            using var progress = new StatusProgress(text => Status = text, done => $"Filling copies: row {done} of {data.Rows.Count}…");
            var result = await doc.Session.FillCopiesAsync(data, folder, choice.NameColumn, choice.Flatten, progress);
            Status = $"Saved {(result.Files.Count == 1 ? "1 filled copy" : $"{result.Files.Count} filled copies")} in \"{Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}\""
                + (result.EmptyRows > 0 ? $", leaving out {(result.EmptyRows == 1 ? "1 empty row" : $"{result.EmptyRows} empty rows")}." : ".");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't fill copies", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Signs the file with a certificate (PAdES): it shows who signed, and that the file hasn't changed since.</summary>
    [RelayCommand]
    private async Task SignWithCertificate()
    {
        if (Current is not { IsChangingPages: false } doc)
        {
            return;
        }

        if (doc.Session.CantSignReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't sign", reason);
            return;
        }

        if (doc.IsDirty || doc.Session.Path == null)
        {
            if (!await _shell.ConfirmAsync("Save before signing", "Signing saves the file first, then adds the signature to its end.", "Save", "Cancel")
                || !await SaveAsync(doc, saveAs: doc.Session.Path == null))
            {
                return;
            }
        }

        var certificates = PDFinium.Core.Signatures.CertificateSigner.FromThisComputer();
        var kept = Signatures.List().FirstOrDefault();
        var current = Math.Clamp(doc.CurrentPage - 1, 0, Math.Max(0, doc.PageCount - 1));
        if (await _shell.AskCertificateSignAsync([.. certificates.Select(PDFinium.Core.Signatures.CertificateSigner.Describe)],
                doc.Session.EmptySignatureFields, current, kept != null) is not { } choice)
        {
            return;
        }

        System.Security.Cryptography.X509Certificates.X509Certificate2 certificate;
        System.Security.Cryptography.X509Certificates.X509Certificate2Collection chain = [];
        try
        {
            if (choice.Certificate is { } index)
            {
                certificate = certificates[index];
            }
            else
            {
                (certificate, chain) = PDFinium.Core.Signatures.CertificateSigner.FromFile(choice.File!, choice.Password);
            }
        }
        catch (InvalidOperationException e)
        {
            await _shell.ShowMessageAsync("Can't use this certificate", e.Message);
            return;
        }

        PDFinium.Core.Signatures.SignPlacement placement = choice.Where switch
        {
            Views.CertificateWhere.Field => new PDFinium.Core.Signatures.SignPlacement.InField(choice.Field!),
            Views.CertificateWhere.Invisible => new PDFinium.Core.Signatures.SignPlacement.Invisible(),
            _ => new PDFinium.Core.Signatures.SignPlacement.OnPage(current, BottomRight(doc.Session.Pages[current].Geometry.CropBox)),
        };
        var path = doc.Session.Path!;
        IsBusy = true;
        Status = "Signing…";
        try
        {
            await doc.Session.SignWithCertificateAsync(new PDFinium.Core.Signatures.SignRequest(certificate, placement)
            {
                Reason = choice.Reason,
                Location = choice.Location,
                Picture = choice.Picture ? kept?.Image : null,
                Chain = chain,
            });
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't sign", e.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        // The signed file is a new version on disk: it opens in place of the old view.
        await CloseAsync(doc);
        await OpenPathAsync(path);
        if (Current is { } signed)
        {
            ShowThumbnails = true;
            signed.LeftPanel = LeftPanel.Signatures;
        }

        Status = $"Signed as {PDFinium.Core.Signatures.CertificateSigner.Owner(certificate)}. The Signatures tab shows it.";
    }

    /// <summary>A signature box, 200 by 60 points, half an inch in from the bottom right corner (smaller on small pages).</summary>
    private static PdfRect BottomRight(PdfRect page)
    {
        var (w, h) = (Math.Min(200, page.Width * 0.6), Math.Min(60, page.Height * 0.2));
        var margin = Math.Min(36, Math.Min(page.Width, page.Height) * 0.05);
        return new PdfRect(page.Right - margin - w, page.Bottom + margin, page.Right - margin, page.Bottom + margin + h);
    }

    /// <summary>Makes scanned pages searchable: hidden text over the words in their pictures.</summary>
    [RelayCommand]
    private async Task RecognizeText()
    {
        if (Current is not { IsChangingPages: false } doc)
        {
            return;
        }

        if (!doc.Session.CanSave)
        {
            await _shell.ShowMessageAsync("Can't recognize text", doc.Session.CantSaveReason ?? "This file can't be changed.");
            return;
        }

        if (PDFinium.Core.Ocr.OcrEngine.UnavailableReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't recognize text", reason);
            return;
        }

        var current = Math.Clamp(doc.CurrentPage - 1, 0, Math.Max(0, doc.PageCount - 1));
        if (await _shell.AskRecognizeTextAsync(doc.PageCount, current, doc.SelectedPages) is not { } pages)
        {
            return;
        }

        IsBusy = true;
        try
        {
            using var progress = new StatusProgress(text => Status = text, done => $"Recognizing text: page {done} of {pages.Count}…");
            var report = await doc.Session.RecognizeTextAsync(pages, progress);
            string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";
            var skipped = report.SkippedWithText > 0 ? $" Left {Count(report.SkippedWithText, "page", "pages")} that already had text." : "";
            Status = report.Pages == 0
                ? "Every page already has text, so there was nothing to recognize."
                : report.Words == 0
                    ? $"Found no words on {Count(report.Pages, "page", "pages")}.{skipped}"
                    : $"Recognized {Count(report.Words, "word", "words")} on {Count(report.Pages, "page", "pages")}; they can now be searched and copied.{skipped}";
        }
        catch (Exception e) when (e is InvalidOperationException or PdfiumException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't recognize text", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Marks every place a chosen pattern or phrase appears, for review before redacting.</summary>
    [RelayCommand]
    private async Task FindAndMark()
    {
        if (Current is not { } doc || await _shell.AskFindRedactAsync() is not { } choice)
        {
            return;
        }

        IsBusy = true;
        try
        {
            using var progress = new StatusProgress(text => Status = text, done => $"Looking for private details: page {done} of {doc.PageCount}…");
            var marks = await doc.Session.FindToRedactAsync(choice.Patterns, choice.Phrases, progress);
            if (marks.Count == 0)
            {
                Status = "Nothing new was found to mark.";
                return;
            }

            doc.Session.SetRedactionMarks([.. doc.Session.RedactionMarks, .. marks], "Find and mark");
            var pages = marks.Select(m => m.PageIndex).Distinct().Count();
            doc.CurrentPage = marks.Min(m => m.PageIndex) + 1;
            Status = $"Marked {(marks.Count == 1 ? "1 place" : $"{marks.Count} places")} on {(pages == 1 ? "1 page" : $"{pages} pages")}. Check them, then choose Apply.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Saves a copy without hidden data: earlier versions, properties, scripts, attachments, comments.</summary>
    [RelayCommand]
    private async Task Sanitize()
    {
        if (Current is not { } doc || await _shell.AskSanitizeAsync() is not { } parts)
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(doc.Session.DisplayName) + " (sanitized).pdf";
        if (await _shell.PickSavePathAsync(name) is not { } path)
        {
            return;
        }

        if (doc.Session.Path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(doc.Session.Path), StringComparison.OrdinalIgnoreCase))
        {
            await _shell.ShowMessageAsync("Choose another name", "The sanitized copy needs a name of its own: this document stays open on its file.");
            return;
        }

        IsBusy = true;
        Status = "Making a sanitized copy…";
        try
        {
            var removed = await doc.Session.SaveSanitizedCopyAsync(path, parts);
            Status = removed.Count == 0
                ? $"Saved \"{Path.GetFileName(path)}\". Nothing hidden was found to take out."
                : $"Saved \"{Path.GetFileName(path)}\" without: {string.Join(", ", removed).ToLowerInvariant()}.";
        }
        catch (InvalidOperationException e)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save a sanitized copy", e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save a sanitized copy", $"The file couldn't be written.\n\n{e.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Draws fields and comments into the pages.</summary>
    [RelayCommand]
    private async Task Flatten()
    {
        if (Current is not { CanFlatten: true } doc)
        {
            return;
        }

        if (await _shell.AskFlattenAsync(doc.Session.Fields.Count, doc.FlattenableComments) is { } choice)
        {
            await doc.FlattenAsync(choice.Forms, choice.Comments);
        }
    }

    /// <summary>Prints the document as it is now, fields and comments included.</summary>
    [RelayCommand]
    private async Task Print()
    {
        if (Current is not { } doc)
        {
            return;
        }

        if (doc.Session.CantPrintReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't print", reason);
            return;
        }

        var current = Math.Clamp(doc.CurrentPage - 1, 0, Math.Max(0, doc.PageCount - 1));
        if (await _shell.AskPrintAsync(doc.PageCount, current, doc.SelectedPages) is not { Pages.Count: > 0 } request)
        {
            return;
        }

        IsBusy = true;
        Status = "Printing…";
        try
        {
            if (request.Hdc != 0 && OperatingSystem.IsWindows())
            {
                await using var output = await doc.Session.OpenForOutputAsync();
                await output.PrintAsync(request.Hdc, request.Pages, doc.Session.DisplayName);
                Status = request.Pages.Count == 1 ? "Sent 1 page to the printer." : $"Sent {request.Pages.Count} pages to the printer.";
            }
            else if (request.Printer is { } printer)
            {
                var file = Path.Combine(Path.GetTempPath(), "PDFinium-print-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
                try
                {
                    await File.WriteAllBytesAsync(file, await doc.Session.BuildForOutputAsync());
                    var all = request.Pages.Count == doc.PageCount;
                    if (await Services.UnixPrinting.PrintAsync(file, printer, request.Copies, all ? "" : Views.OutputDialogs.Ranges(request.Pages)) is { } problem)
                    {
                        Status = "";
                        await _shell.ShowMessageAsync("Can't print", problem);
                        return;
                    }
                }
                finally
                {
                    File.Delete(file);
                }

                Status = $"Sent to {printer}.";
            }
        }
        catch (Exception e) when (e is PdfiumException or IOException or InvalidDataException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't print", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Saves the document as an editable Word file.</summary>
    [RelayCommand]
    private async Task SaveAsWord()
    {
        if (Current is not { } doc)
        {
            return;
        }

        if (doc.Session.CantExportReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't make a Word file", reason);
            return;
        }

        var current = Math.Clamp(doc.CurrentPage - 1, 0, Math.Max(0, doc.PageCount - 1));
        IReadOnlyList<int>? pages = null;
        if (doc.PageCount > 1 && (pages = await _shell.AskWordPagesAsync(doc.PageCount, current, doc.SelectedPages)) == null)
        {
            return;
        }

        if (await _shell.PickWordSavePathAsync(Path.GetFileNameWithoutExtension(doc.Session.DisplayName) + ".docx") is not { } path)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var total = pages?.Count ?? doc.PageCount;
            using var progress = new StatusProgress(text => Status = text, done => $"Making the Word file: page {done} of {total}…");
            var result = await doc.Session.SaveAsWordAsync(path, pages, progress);
            progress.Dispose(); // Before the question below, which waits.
            Status = $"Saved \"{Path.GetFileName(path)}\".";
            var scanned = result.Paragraphs == 0 && result.Pages > 0
                ? " This file has no text PDFinium can read (it may be scanned), so its pages went in as pictures."
                : "";
            if (await _shell.ConfirmAsync("Word file saved",
                    $"Saved \"{Path.GetFileName(path)}\". The text flows as in any Word document, so the layout can differ from the PDF.{scanned}", "Open It", "Close"))
            {
                _shell.OpenFile(path);
            }
        }
        catch (Exception e) when (e is PdfiumException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't make a Word file", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Saves pages as PNG or JPEG pictures in a folder.</summary>
    [RelayCommand]
    private async Task ExportPictures()
    {
        if (Current is not { } doc)
        {
            return;
        }

        if (doc.Session.CantExportReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't save pictures", reason);
            return;
        }

        var current = Math.Clamp(doc.CurrentPage - 1, 0, Math.Max(0, doc.PageCount - 1));
        if (await _shell.AskExportAsync(doc.PageCount, current, doc.SelectedPages) is not { } choice
            || await _shell.PickFolderAsync("Folder for the pictures") is not { } folder)
        {
            return;
        }

        var names = DocumentSession.ExportNames(doc.Session.DisplayName, choice.Pages, doc.PageCount, choice.Options.Format);
        var existing = names.Count(n => File.Exists(Path.Combine(folder, n)));
        if (existing > 0 && !await _shell.ConfirmAsync("Replace pictures?",
                $"{existing} of the {names.Count} pictures (such as \"{names.First(n => File.Exists(Path.Combine(folder, n)))}\") are already in that folder. Replace them?", "Replace", "Cancel"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            using var progress = new StatusProgress(text => Status = text, done => $"Saving page pictures: {done} of {names.Count}…");
            var files = await doc.Session.ExportPagesAsync(folder, choice.Pages, choice.Options, progress);
            Status = files.Count == 1 ? $"Saved \"{Path.GetFileName(files[0])}\" in {folder}." : $"Saved {files.Count} pictures in {folder}.";
        }
        catch (Exception e) when (e is PdfiumException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save pictures", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Writes a smaller copy of the document under a new name.</summary>
    [RelayCommand]
    private async Task SaveSmaller()
    {
        if (Current is not { } doc || await _shell.AskShrinkAsync() is not { } options)
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(doc.Session.DisplayName) + " (smaller).pdf";
        if (await _shell.PickSavePathAsync(name) is not { } path)
        {
            return;
        }

        if (doc.Session.Path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(doc.Session.Path), StringComparison.OrdinalIgnoreCase))
        {
            await _shell.ShowMessageAsync("Choose another name", "The smaller copy needs a name of its own: this document stays open on its file.");
            return;
        }

        IsBusy = true;
        Status = "Making a smaller copy…";
        try
        {
            var report = await doc.Session.SaveSmallerCopyAsync(path, options);
            Status = report.Fits == false
                ? $"Saved \"{Path.GetFileName(path)}\" at {Size(report.After)}, the smallest PDFinium can make it with pictures at 50 dots per inch. It is still over {Size(options.TargetBytes ?? 0)}: the text and drawings take most of the room."
                : report.After < report.Before
                ? $"Saved \"{Path.GetFileName(path)}\": {Size(report.Before)} down to {Size(report.After)} ({100 - report.After * 100 / Math.Max(1, report.Before)}% smaller"
                  + (report.Pictures > 0 ? $", {report.Pictures} picture{(report.Pictures == 1 ? "" : "s")} made smaller)." : ").")
                : $"Saved \"{Path.GetFileName(path)}\". It is no smaller ({Size(report.After)}): this file was already compact.";
        }
        catch (InvalidOperationException e)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save a smaller copy", e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "";
            await _shell.ShowMessageAsync("Can't save a smaller copy", $"The file couldn't be written.\n\n{e.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
    };

    /// <summary>Passwords to open the file and to limit what others can do.</summary>
    [RelayCommand]
    private async Task SetPassword()
    {
        if (Current is not { } doc || !await UnlockAsync(doc))
        {
            return;
        }

        if (await _shell.AskProtectionAsync(doc.Session.Protection, doc.Session.PendingProtection) is { } choice)
        {
            doc.Session.SetProtection(choice.Protection);
            Status = choice.Protection == null ? "The password comes off when you save." : "The password applies when you save.";
        }
    }

    /// <summary>Lifts the owner's limits for this session with the permissions password.</summary>
    [RelayCommand]
    private async Task Unlock()
    {
        if (Current is { } doc && await UnlockAsync(doc))
        {
            Status = "Unlocked. Every change can be saved now.";
        }
    }

    private async Task<bool> UnlockAsync(DocumentViewModel doc)
    {
        var again = false;
        while (!doc.Session.Protection.CanChange)
        {
            if (doc.Session.CantSaveReason is { } reason)
            {
                await _shell.ShowMessageAsync("Can't change the protection", reason);
                return false;
            }

            if (await _shell.AskPermissionsPasswordAsync(doc.Session.DisplayName, again) is not { } password)
            {
                return false;
            }

            doc.Session.UnlockPermissions(password);
            again = true;
        }

        return true;
    }

    /// <summary>The document's title, author, subject and keywords.</summary>
    [RelayCommand]
    private async Task Properties()
    {
        if (Current is not { } doc)
        {
            return;
        }

        if (await _shell.AskPropertiesAsync(doc.Session.Info, Path.GetFileName(doc.Session.Path ?? doc.Title), doc.PageCount) is { } info)
        {
            doc.Session.SetInfo(info);
            Status = doc.Session.HasInfoChanges ? "Changed the document properties. Save to keep them." : "";
        }
    }

    /// <summary>Puts words or a picture across pages, see-through.</summary>
    [RelayCommand]
    private async Task AddWatermark()
    {
        if (Current is not { IsChangingPages: false } doc || !doc.Session.CanSave
            || await _shell.AskWatermarkAsync(_lastWatermark, doc.PageCount, doc.SelectedPages.Count, PickStampPictureAsync) is not { } choice)
        {
            return;
        }

        _lastWatermark = choice.Spec;
        var done = doc.Session.AddWatermark(choice.Spec, StampedPages(doc, choice.AllPages));
        Status = done == 1 ? "Added a watermark to 1 page." : $"Added a watermark to {done} pages.";
    }

    /// <summary>Puts a colour or a picture under everything on pages.</summary>
    [RelayCommand]
    private async Task AddBackground()
    {
        if (Current is not { IsChangingPages: false } doc || !doc.Session.CanSave
            || await _shell.AskBackgroundAsync(_lastBackground, doc.PageCount, doc.SelectedPages.Count, PickStampPictureAsync) is not { } choice)
        {
            return;
        }

        _lastBackground = choice.Spec;
        var done = doc.Session.AddBackground(choice.Spec, StampedPages(doc, choice.AllPages));
        Status = done == 1 ? "Added a background to 1 page." : $"Added a background to {done} pages.";
    }

    private static IReadOnlyList<int> StampedPages(DocumentViewModel doc, bool all) =>
        all ? [.. Enumerable.Range(0, doc.PageCount)] : [.. doc.SelectedPages.Order()];

    private async Task<Views.ChosenPicture?> PickStampPictureAsync()
    {
        if (await _shell.PickImageAsync() is not { } path)
        {
            return null;
        }

        try
        {
            return new Views.ChosenPicture(await Task.Run(() => ImageLoader.Load(path)), Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't use this picture", e.Message);
            return null;
        }
    }

    /// <summary>Hides the edges of the picked pages.</summary>
    [RelayCommand]
    private async Task CropPages()
    {
        if (Current is { IsChangingPages: false } doc && await _shell.AskCropAsync(doc.PagesSummary) is { } crop)
        {
            await RunPageChangeAsync(() => doc.CropPagesAsync(crop));
        }
    }

    /// <summary>"page 3" or "pages 2-4" or "pages 1, 3, 5", for file names.</summary>
    public static string PageRange(IReadOnlyList<int> pages)
    {
        if (pages.Count == 1)
        {
            return $"page {pages[0] + 1}";
        }

        var runs = new List<string>();
        for (var i = 0; i < pages.Count;)
        {
            var j = i;
            while (j + 1 < pages.Count && pages[j + 1] == pages[j] + 1)
            {
                j++;
            }

            runs.Add(j == i ? $"{pages[i] + 1}" : $"{pages[i] + 1}-{pages[j] + 1}");
            i = j + 1;
        }

        return "pages " + string.Join(", ", runs);
    }

    private async Task RunPageChangeAsync(Func<Task> change)
    {
        try
        {
            await change();
        }
        catch (Exception e) when (e is PdfiumException or IOException or InvalidDataException)
        {
            await _shell.ShowMessageAsync("Can't change the pages", e.Message);
        }
    }

    public async Task<bool> SaveAsync(DocumentViewModel doc, bool saveAs)
    {
        if (doc.Session.CantSaveReason is { } reason)
        {
            await _shell.ShowMessageAsync("Can't save", reason);
            return false;
        }

        var path = doc.Session.Path;
        // A file that can't be saved where it is (an email attachment Outlook opened from its
        // temporary folder, a read-only file) goes to Save As instead, starting in Documents.
        var elsewhere = !saveAs && path != null && SaveInPlaceBlocked(path);
        if (saveAs || path == null || elsewhere)
        {
            path = await _shell.PickSavePathAsync(doc.Session.DisplayName, inDocuments: elsewhere);
            if (path == null)
            {
                return false;
            }
        }

        try
        {
            await doc.Session.SaveAsync(path);
            doc.KeepProposals();
            RecoveryStore.Delete(doc.RecoveryId);
            Remember(path);
            Status = "Saved " + Path.GetFileName(path);
            OnPropertyChanged(nameof(WindowTitle));
            return true;
        }
        catch (InvalidOperationException e)
        {
            await _shell.ShowMessageAsync("Can't save", e.Message);
        }
        catch (UnauthorizedAccessException) when (!saveAs && !elsewhere)
        {
            // Not allowed to write it where it is: save a copy somewhere else, without an error.
            if (await _shell.PickSavePathAsync(doc.Session.DisplayName, inDocuments: true) is { } other)
            {
                return await SaveAsAsync(doc, other);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't save", $"The file couldn't be written. If it is open in another program, close it there and try again.\n\n{e.Message}");
        }

        return false;
    }

    /// <summary>Saves to a path already chosen, as Save As does.</summary>
    private async Task<bool> SaveAsAsync(DocumentViewModel doc, string path)
    {
        try
        {
            await doc.Session.SaveAsync(path);
            doc.KeepProposals();
            RecoveryStore.Delete(doc.RecoveryId);
            Remember(path);
            Status = "Saved " + Path.GetFileName(path);
            OnPropertyChanged(nameof(WindowTitle));
            return true;
        }
        catch (InvalidOperationException e)
        {
            await _shell.ShowMessageAsync("Can't save", e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't save", $"The file couldn't be written. If it is open in another program, close it there and try again.\n\n{e.Message}");
        }

        return false;
    }

    /// <summary>
    /// Whether a file can't usefully be saved where it is: marked read-only (as Outlook marks an
    /// attachment it opens), or in Outlook's temporary attachment folder (INetCache\Content.Outlook),
    /// which is emptied later.
    /// </summary>
    internal static bool SaveInPlaceBlocked(string path)
    {
        try
        {
            if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        return Path.GetFullPath(path).Contains($"{Path.DirectorySeparatorChar}Content.Outlook{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
    }

    // ---- Close ---------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private Task Close() => CloseAsync(Current!);

    [RelayCommand]
    private Task CloseTab(DocumentViewModel doc) => CloseAsync(doc);

    /// <summary>Closes a document, asking first when it has unsaved changes. False if the user cancelled.</summary>
    public async Task<bool> CloseAsync(DocumentViewModel doc)
    {
        if (doc.IsDirty)
        {
            Current = doc;
            switch (await _shell.AskSaveChangesAsync(doc.Session.DisplayName))
            {
                case SaveChoice.Cancel:
                    return false;
                case SaveChoice.Save when !await SaveAsync(doc, saveAs: false):
                    return false;
            }
        }

        var index = Documents.IndexOf(doc);
        Documents.Remove(doc);
        RecoveryStore.Delete(doc.RecoveryId);
        if (Current == doc)
        {
            Current = Documents.Count == 0 ? null : Documents[Math.Min(index, Documents.Count - 1)];
        }

        await doc.DisposeAsync();
        return true;
    }

    /// <summary>Before the window closes: every document gets its chance to be saved.</summary>
    public async Task<bool> CloseAllAsync()
    {
        foreach (var doc in Documents.ToList())
        {
            if (!await CloseAsync(doc))
            {
                return false;
            }
        }

        _autosave.Stop();
        return true;
    }

    // ---- Recovery ------------------------------------------------------------------------

    private void Autosave()
    {
        foreach (var doc in Documents.Where(d => d.IsDirty && d.Session.CanSave))
        {
            try
            {
                RecoveryStore.Write(doc.RecoveryId, doc.Session.Path, doc.Session.BuildForDisk());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Autosave is a safety net; a failed copy is tried again next time.
            }
        }
    }

    /// <summary>On start: offers the copies a crash left behind, newest first.</summary>
    public async Task OfferRecoveryAsync()
    {
        foreach (var (info, pdf) in RecoveryStore.List())
        {
            var name = info.OriginalPath == null ? "an unsaved document" : $"\"{Path.GetFileName(info.OriginalPath)}\"";
            var restore = await _shell.ConfirmAsync(
                "Recover unsaved changes?",
                $"PDFinium closed unexpectedly while {name} had changes that weren't saved (last kept {info.SavedAt:g}). Open the recovered copy?",
                "Open Recovered Copy",
                "Discard");
            if (restore)
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(pdf);
                    // Opened as a new, unsaved document, so saving asks where and never overwrites silently.
                    var session = await DocumentSession.OpenAsync(bytes, null);
                    Add(new DocumentViewModel(session));
                    Status = "Recovered copy opened. Save it to keep it.";
                }
                catch (Exception e) when (e is PdfiumException or IOException or InvalidOperationException)
                {
                    await _shell.ShowMessageAsync("Can't recover", e.Message);
                }
            }

            RecoveryStore.Delete(info.Id);
        }
    }

    [RelayCommand]
    private void SetTheme(ThemeChoice theme) => Theme = theme;
}
