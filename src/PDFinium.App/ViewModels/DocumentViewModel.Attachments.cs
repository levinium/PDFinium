using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Document;

namespace PDFinium.App.ViewModels;

/// <summary>An attached file as the panel lists it.</summary>
public sealed record AttachmentItem(Attachment File)
{
    public string Name => File.Name;

    public string Details
    {
        get
        {
            var size = File.Size switch
            {
                < 1024 => $"{File.Size} bytes",
                < 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{File.Size / 1024.0:0.#} KB"),
                _ => string.Create(CultureInfo.CurrentCulture, $"{File.Size / (1024.0 * 1024):0.#} MB"),
            };
            var parts = new List<string> { size };
            if (File.Page is { } page)
            {
                parts.Add($"on page {page + 1}");
            }

            if (File.IsAdded)
            {
                parts.Add("added, not saved yet");
            }
            else if (File.Modified is { } when)
            {
                parts.Add(when.LocalDateTime.ToString("d", CultureInfo.CurrentCulture));
            }

            return string.Join(" · ", parts);
        }
    }

    public string Description => File.Description;

    public bool HasDescription => File.Description.Length > 0;
}

/// <summary>Files carried inside the PDF, in the left panel's Attachments list.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>File types that open in another program without running anything themselves.</summary>
    private static readonly HashSet<string> SafeToOpen = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".csv", ".rtf", ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".odt", ".ods", ".odp",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".mp3", ".mp4", ".wav", ".zip",
    };

    /// <summary>Asks for files to attach; set by the window.</summary>
    public Func<Task<IReadOnlyList<string>>>? PickFilesToAttach { get; set; }

    /// <summary>Asks where to save an attached file (its suggested name); set by the window.</summary>
    public Func<string, Task<string?>>? PickAttachmentSavePath { get; set; }

    /// <summary>Opens a file in the program the system uses for it; set by the window.</summary>
    public Action<string>? OpenFile { get; set; }

    public IReadOnlyList<AttachmentItem> AttachmentItems { get; private set; } = [];

    public bool HasAttachments => AttachmentItems.Count > 0;

    public bool ShowingAttachments => LeftPanel == LeftPanel.Attachments;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAttachmentCommand), nameof(OpenAttachmentCommand), nameof(DeleteAttachmentCommand))]
    public partial AttachmentItem? SelectedAttachment { get; set; }

    private void InitAttachments()
    {
        Session.DocumentInfoChanged += (_, _) => RebuildAttachments();
        RebuildAttachments();
    }

    private void RebuildAttachments()
    {
        var picked = SelectedAttachment?.File;
        AttachmentItems = [.. Session.Attachments.Select(a => new AttachmentItem(a))];
        OnPropertyChanged(nameof(AttachmentItems));
        OnPropertyChanged(nameof(HasAttachments));
        SelectedAttachment = AttachmentItems.FirstOrDefault(i => ReferenceEquals(i.File, picked));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool HasSelectedAttachment => SelectedAttachment != null;

    private bool CanOpenAttachment => SelectedAttachment is { } item && SafeToOpen.Contains(Path.GetExtension(item.Name));

    [RelayCommand]
    private async Task AttachFiles()
    {
        if (PickFilesToAttach == null)
        {
            return;
        }

        var paths = await PickFilesToAttach();
        Attachment? last = null;
        foreach (var path in paths)
        {
            try
            {
                last = Session.Attach(path, await File.ReadAllBytesAsync(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notice?.Invoke($"Couldn't read \"{Path.GetFileName(path)}\": {e.Message}");
                return;
            }
        }

        if (last != null)
        {
            LeftPanel = LeftPanel.Attachments;
            SelectedAttachment = AttachmentItems.FirstOrDefault(i => ReferenceEquals(i.File, last));
            Notice?.Invoke(paths.Count == 1 ? $"Attached \"{last.Name}\"." : $"Attached {paths.Count} files.");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedAttachment))]
    private async Task SaveAttachment()
    {
        if (SelectedAttachment is not { } item || PickAttachmentSavePath == null || await PickAttachmentSavePath(item.Name) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, Session.AttachmentBytes(item.File));
            Notice?.Invoke($"Saved \"{Path.GetFileName(path)}\".");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notice?.Invoke($"Couldn't save \"{item.Name}\": {e.Message}");
        }
    }

    /// <summary>Opens a copy of the attached file, written to a temporary folder.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenAttachment))]
    private async Task OpenAttachment()
    {
        if (SelectedAttachment is not { } item || OpenFile == null)
        {
            return;
        }

        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "PDFinium", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, item.Name);
            await File.WriteAllBytesAsync(path, Session.AttachmentBytes(item.File));
            OpenFile(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notice?.Invoke($"Couldn't open \"{item.Name}\": {e.Message}");
        }
    }

    /// <summary>Only the document's own files can be deleted here; a page's files stay with their pin.</summary>
    private bool CanDeleteAttachment() => SelectedAttachment is { File.Page: null };

    [RelayCommand(CanExecute = nameof(CanDeleteAttachment))]
    private void DeleteAttachment()
    {
        if (SelectedAttachment is { } item)
        {
            Session.Detach(item.File);
            Notice?.Invoke($"Deleted the attachment \"{item.Name}\".");
        }
    }
}
