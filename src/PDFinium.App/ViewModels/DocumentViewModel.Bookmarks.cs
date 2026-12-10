using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Annotations;
using PDFinium.Core.Navigation;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>One bookmark as the panel shows it.</summary>
public sealed partial class BookmarkItem(Bookmark bookmark, IReadOnlyList<int> path) : ObservableObject
{
    public Bookmark Bookmark { get; } = bookmark;

    /// <summary>Where it is in the tree: the index at each level, top first.</summary>
    public IReadOnlyList<int> Path { get; } = path;

    public string Title => Bookmark.Title;

    public string TargetText => Bookmark.TargetText;

    public ObservableCollection<BookmarkItem> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = bookmark.Open;

    /// <summary>Its title is being typed.</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string Draft { get; set; } = bookmark.Title;
}

/// <summary>The left panel's choice: page thumbnails or bookmarks.</summary>
public enum LeftPanel
{
    Pages,
    Bookmarks,
    Attachments,
    Signatures,
}

/// <summary>The document's bookmarks, in the left panel.</summary>
public sealed partial class DocumentViewModel
{
    private BookmarkItem? _selectedBookmark;

    public ObservableCollection<BookmarkItem> Bookmarks { get; } = [];

    public bool HasBookmarks => Bookmarks.Count > 0;

    [ObservableProperty]
    public partial LeftPanel LeftPanel { get; set; } = LeftPanel.Pages;

    public bool ShowingBookmarks => LeftPanel == LeftPanel.Bookmarks;

    public bool ShowingPages => LeftPanel == LeftPanel.Pages;

    /// <summary>The page and the height on it at the top of the view, for a new bookmark; set by the page view.</summary>
    public (int Page, double? Top) ViewAt { get; set; }

    /// <summary>Asks the page view to put a page's height (or its top) at the top of the view.</summary>
    public event Action<int, double?>? ScrollToTopRequested;

    public BookmarkItem? SelectedBookmark
    {
        get => _selectedBookmark;
        set
        {
            if (SetProperty(ref _selectedBookmark, value))
            {
                RefreshBookmarkCommands();
            }
        }
    }

    private void InitBookmarks()
    {
        Session.OutlineChanged += (_, _) => RebuildBookmarks(SelectedBookmark?.Path);
        RebuildBookmarks(null);
    }

    partial void OnLeftPanelChanged(LeftPanel value)
    {
        OnPropertyChanged(nameof(ShowingBookmarks));
        OnPropertyChanged(nameof(ShowingPages));
        OnPropertyChanged(nameof(ShowingAttachments));
        OnPropertyChanged(nameof(ShowingSignatures));
    }

    [RelayCommand]
    private void ShowLeftPanel(LeftPanel panel) => LeftPanel = panel;

    /// <summary>The panel's tree made again from the bookmarks, keeping what was open and picked.</summary>
    private void RebuildBookmarks(IReadOnlyList<int>? select)
    {
        var open = new HashSet<string>(All(Bookmarks).Where(b => b.IsExpanded).Select(b => Key(b.Path)));
        Bookmarks.Clear();
        foreach (var item in Items(Session.Outline, [], open))
        {
            Bookmarks.Add(item);
        }

        SelectedBookmark = select is null ? null : All(Bookmarks).FirstOrDefault(b => b.Path.SequenceEqual(select));
        OnPropertyChanged(nameof(HasBookmarks));
        RefreshBookmarkCommands();
    }

    private static string Key(IReadOnlyList<int> path) => string.Join("/", path);

    private static IEnumerable<BookmarkItem> All(IEnumerable<BookmarkItem> items) => items.SelectMany(i => All(i.Children).Prepend(i));

    private static List<BookmarkItem> Items(IReadOnlyList<Bookmark> level, IReadOnlyList<int> at, HashSet<string> open)
    {
        var result = new List<BookmarkItem>();
        for (var i = 0; i < level.Count; i++)
        {
            IReadOnlyList<int> path = [.. at, i];
            var item = new BookmarkItem(level[i], path);
            foreach (var child in Items(level[i].Children, path, open))
            {
                item.Children.Add(child);
            }

            item.IsExpanded = item.IsExpanded || open.Contains(Key(path));
            result.Add(item);
        }

        return result;
    }

    private void RefreshBookmarkCommands()
    {
        AddBookmarkCommand.NotifyCanExecuteChanged();
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        MoveBookmarkUpCommand.NotifyCanExecuteChanged();
        MoveBookmarkDownCommand.NotifyCanExecuteChanged();
        IndentBookmarkCommand.NotifyCanExecuteChanged();
        OutdentBookmarkCommand.NotifyCanExecuteChanged();
        SetBookmarkHereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Goes to where a bookmark points; one with a web address opens it.</summary>
    public void FollowBookmark(BookmarkItem item, Action<string>? openUrl = null)
    {
        var b = item.Bookmark;
        if (b.Uri is { } uri)
        {
            if (LinkTarget.IsSafeUri(uri))
            {
                openUrl?.Invoke(uri);
            }
        }
        else if (b.PageIndex >= 0 && b.PageIndex < PageCount)
        {
            CurrentPage = b.PageIndex + 1;
            ScrollToTopRequested?.Invoke(b.PageIndex, b.Top);
        }
    }

    private bool CanAddBookmark() => PageCount > 0 && Session.CanSave;

    /// <summary>
    /// A bookmark to where the view is, after the picked one (or last), named after the first
    /// words at that spot; its name is then ready to type over.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddBookmark))]
    private async Task AddBookmark()
    {
        var (page, top) = ViewAt.Page >= 0 && ViewAt.Page < PageCount ? ViewAt : (CurrentPage - 1, null);
        var title = await TitleAt(page, top);
        IReadOnlyList<int> path = SelectedBookmark?.Path is { } at ? [.. at.SkipLast(1), at[^1] + 1] : [Session.Outline.Count];
        Session.SetOutline(Outline.Insert(Session.Outline, path, new Bookmark(title, page, top, [])), "Add bookmark");
        RebuildBookmarks(path);
        LeftPanel = LeftPanel.Bookmarks;
        if (SelectedBookmark is { } added)
        {
            added.IsEditing = true;
        }
    }

    /// <summary>The first line of words at or below <paramref name="top"/> on the page, else "Page n".</summary>
    private async Task<string> TitleAt(int page, double? top)
    {
        try
        {
            var lines = await Session.TextLinesAsync(page);
            var below = lines.Where(l => top is not { } t || l.Bounds.Top <= t + 2).OrderByDescending(l => l.Bounds.Top).FirstOrDefault();
            if (below?.Text.Trim() is { Length: > 0 } text)
            {
                return text.Length > 60 ? text[..60].TrimEnd() + "…" : text;
            }
        }
        catch (PdfiumException)
        {
        }

        return $"Page {page + 1}";
    }

    private bool HasPickedBookmark() => SelectedBookmark != null && Session.CanSave;

    [RelayCommand(CanExecute = nameof(HasPickedBookmark))]
    private void RenameBookmark()
    {
        if (SelectedBookmark is { } item)
        {
            item.Draft = item.Title;
            item.IsEditing = true;
        }
    }

    /// <summary>Ends typing a bookmark's title: kept unless <paramref name="keep"/> is false or it's empty.</summary>
    public void FinishRename(BookmarkItem item, bool keep)
    {
        if (!item.IsEditing)
        {
            return;
        }

        item.IsEditing = false;
        var title = item.Draft.Trim();
        if (keep && title.Length > 0 && title != item.Title)
        {
            Session.SetOutline(Outline.Replace(Session.Outline, item.Path, item.Bookmark with { Title = title }), "Rename bookmark");
            RebuildBookmarks(item.Path);
        }
    }

    [RelayCommand(CanExecute = nameof(HasPickedBookmark))]
    private void DeleteBookmark()
    {
        if (SelectedBookmark is not { } item)
        {
            return;
        }

        var tree = Outline.Remove(Session.Outline, item.Path);
        Session.SetOutline(tree, item.Bookmark.Children.Count > 0 ? "Delete bookmarks" : "Delete bookmark");

        // The next one along, else the one before, else the parent.
        var siblings = Outline.At(tree, [.. item.Path.SkipLast(1)])?.Children ?? (item.Path.Count == 1 ? tree : []);
        IReadOnlyList<int>? next = siblings.Count == 0
            ? (item.Path.Count > 1 ? [.. item.Path.SkipLast(1)] : null)
            : [.. item.Path.SkipLast(1), Math.Min(item.Path[^1], siblings.Count - 1)];
        RebuildBookmarks(next);
    }

    private int SiblingCount(IReadOnlyList<int> path) =>
        path.Count == 1 ? Session.Outline.Count : Outline.At(Session.Outline, [.. path.SkipLast(1)])?.Children.Count ?? 0;

    private bool CanMoveBookmarkUp() => HasPickedBookmark() && SelectedBookmark!.Path[^1] > 0;

    private bool CanMoveBookmarkDown() => HasPickedBookmark() && SelectedBookmark!.Path[^1] < SiblingCount(SelectedBookmark.Path) - 1;

    private bool CanOutdentBookmark() => HasPickedBookmark() && SelectedBookmark!.Path.Count > 1;

    [RelayCommand(CanExecute = nameof(CanMoveBookmarkUp))]
    private void MoveBookmarkUp() => Rearrange(Outline.Move(Session.Outline, SelectedBookmark!.Path, -1), "Move bookmark");

    [RelayCommand(CanExecute = nameof(CanMoveBookmarkDown))]
    private void MoveBookmarkDown() => Rearrange(Outline.Move(Session.Outline, SelectedBookmark!.Path, 1), "Move bookmark");

    /// <summary>Puts the bookmark under the one above it.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveBookmarkUp))]
    private void IndentBookmark() => Rearrange(Outline.Indent(Session.Outline, SelectedBookmark!.Path), "Move bookmark");

    /// <summary>Takes the bookmark out from under its parent, to just after it.</summary>
    [RelayCommand(CanExecute = nameof(CanOutdentBookmark))]
    private void OutdentBookmark() => Rearrange(Outline.Outdent(Session.Outline, SelectedBookmark!.Path), "Move bookmark");

    private void Rearrange((IReadOnlyList<Bookmark> Tree, IReadOnlyList<int> Path) moved, string description)
    {
        Session.SetOutline(moved.Tree, description);
        RebuildBookmarks(moved.Path);
    }

    /// <summary>Points the picked bookmark at where the view is now.</summary>
    [RelayCommand(CanExecute = nameof(HasPickedBookmark))]
    private void SetBookmarkHere()
    {
        if (SelectedBookmark is not { } item)
        {
            return;
        }

        var (page, top) = ViewAt.Page >= 0 && ViewAt.Page < PageCount ? ViewAt : (CurrentPage - 1, null);
        var moved = item.Bookmark with { PageIndex = page, Top = top, Uri = null, KeptAction = null };
        Session.SetOutline(Outline.Replace(Session.Outline, item.Path, moved), "Change bookmark");
        RebuildBookmarks(item.Path);
    }
}
