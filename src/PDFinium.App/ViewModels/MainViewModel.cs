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

    void OpenUrl(string url);

    Task<string?> PickSavePathAsync(string suggestedName);

    Task<SaveChoice> AskSaveChangesAsync(string documentName);

    Task<string?> AskPasswordAsync(string fileName);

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

    public async Task<bool> SaveAsync(DocumentViewModel doc, bool saveAs)
    {
        if (!doc.Session.CanSave)
        {
            await _shell.ShowMessageAsync("Can't save yet", "Saving password-protected PDFs isn't supported yet.");
            return false;
        }

        var path = doc.Session.Path;
        if (saveAs || path == null)
        {
            path = await _shell.PickSavePathAsync(doc.Session.DisplayName);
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Can't save", $"The file couldn't be written. If it is open in another program, close it there and try again.\n\n{e.Message}");
        }

        return false;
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
                RecoveryStore.Write(doc.RecoveryId, doc.Session.Path, doc.Session.Build());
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
