using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>A new paper size in points, as the page is shown; whether the content is scaled to it.</summary>
public sealed record PageSizeChoice(double Width, double Height, bool Scale);

/// <summary>How many points to hide at each edge, as the page is shown.</summary>
public sealed record CropChoice(double Left, double Top, double Right, double Bottom);

/// <summary>Changing the pages themselves: the Pages tab and the page thumbnails.</summary>
public sealed partial class DocumentViewModel
{
    private IReadOnlyList<int> _selectedPages = [];

    /// <summary>Counts page changes, so thumbnails drawn for the pages as they were are not kept.</summary>
    public int PagesVersion { get; private set; }

    /// <summary>The pages picked in the thumbnails, in page order.</summary>
    public IReadOnlyList<int> SelectedPages
    {
        get => _selectedPages;
        set
        {
            _selectedPages = [.. value.Where(p => p >= 0 && p < PageCount).Distinct().Order()];
            OnPropertyChanged();
            OnPropertyChanged(nameof(PagesSummary));
            OnPlacesChanged();
            RefreshPageCommands();
        }
    }

    /// <summary>The pages the Pages tab acts on: those picked in the thumbnails, else the one in view.</summary>
    public IReadOnlyList<int> TargetPages => SelectedPages.Count > 0 ? SelectedPages : [Math.Clamp(CurrentPage - 1, 0, Math.Max(0, PageCount - 1))];

    public string PagesSummary => TargetPages.Count == 1 ? $"Page {TargetPages[0] + 1}" : $"{TargetPages.Count} pages";

    /// <summary>A page change is being made: the page commands wait for it.</summary>
    [ObservableProperty]
    public partial bool IsChangingPages { get; set; }

    /// <summary>After a page change, the pages to show picked in the thumbnails.</summary>
    public event Action<IReadOnlyList<int>>? PageSelectionRequested;

    /// <summary>After a page change: the thumbnails and the page view lay the pages out again.</summary>
    public event EventHandler? PagesChanged;

    private void InitPages()
    {
        Session.ContentChanged += (_, _) =>
        {
            PickedText = null;
            PagesVersion++;
            foreach (var (page, bitmap) in Thumbnails)
            {
                if (StaleThumbnails.Remove(page, out var older))
                {
                    older.Dispose();
                }

                StaleThumbnails[page] = bitmap;
            }

            Thumbnails.Clear();
            ThumbnailsStale?.Invoke(this, EventArgs.Empty);
        };
        Session.PagesChanged += (_, _) =>
        {
            PagesVersion++;
            foreach (var bitmap in Thumbnails.Values.Concat(StaleThumbnails.Values))
            {
                bitmap.Dispose();
            }

            Thumbnails.Clear();
            StaleThumbnails.Clear();
            _selectedPages = [.. _selectedPages.Where(p => p < PageCount)];
            if (CurrentPage > PageCount)
            {
                CurrentPage = PageCount;
            }

            OnPropertyChanged(nameof(PageCount));
            OnPropertyChanged(nameof(PageIndexes));
            OnPropertyChanged(nameof(PagesSummary));
            OnPlacesChanged();
            PagesChanged?.Invoke(this, EventArgs.Empty);
            RefreshPageCommands();
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    partial void OnIsChangingPagesChanged(bool value)
    {
        RefreshPageCommands();
        OnPropertyChanged(nameof(CanFlatten));
    }

    partial void OnCurrentPageChanged(int value)
    {
        if (SelectedPages.Count == 0)
        {
            OnPropertyChanged(nameof(PagesSummary));
            OnPlacesChanged();
            RefreshPageCommands();
        }
    }

    /// <summary>Where Insert puts pages, named in the menus so it is never a guess.</summary>
    public string InsertBeforeLabel => $"Insert Blank Page Before Page {TargetPages[0] + 1}";

    public string InsertAfterLabel => $"Insert Blank Page After Page {TargetPages[^1] + 1}";

    public string InsertFileLabel => $"Insert Pages From a File After Page {TargetPages[^1] + 1}…";

    public string BlankPageTip => $"Add an empty page after page {TargetPages[^1] + 1}, the same size. To add one at the end, use Add Page under the thumbnails.";

    public string FromFileTip => $"Put the pages of other PDFs after page {TargetPages[^1] + 1}, to combine files";

    private void OnPlacesChanged()
    {
        OnPropertyChanged(nameof(InsertBeforeLabel));
        OnPropertyChanged(nameof(InsertAfterLabel));
        OnPropertyChanged(nameof(InsertFileLabel));
        OnPropertyChanged(nameof(BlankPageTip));
        OnPropertyChanged(nameof(FromFileTip));
    }

    private void RefreshPageCommands()
    {
        RotatePagesLeftCommand.NotifyCanExecuteChanged();
        RotatePagesRightCommand.NotifyCanExecuteChanged();
        DeletePagesCommand.NotifyCanExecuteChanged();
        DuplicatePagesCommand.NotifyCanExecuteChanged();
        InsertBlankPageCommand.NotifyCanExecuteChanged();
        InsertBlankPageBeforeCommand.NotifyCanExecuteChanged();
        AddPageAtEndCommand.NotifyCanExecuteChanged();
        MovePagesUpCommand.NotifyCanExecuteChanged();
        MovePagesDownCommand.NotifyCanExecuteChanged();
    }

    private bool CanChangePages() => !IsChangingPages && PageCount > 0 && Session.CanSave;

    /// <summary>Makes a page change, then picks <paramref name="select"/> and brings the first into view.</summary>
    public async Task ChangePagesAsync(string description, IReadOnlyList<PageStep> steps, IReadOnlyList<int> select)
    {
        if (IsChangingPages)
        {
            return;
        }

        IsChangingPages = true;
        try
        {
            SelectedItem = null;
            Selected.Clear();
            await Session.ChangePagesAsync(description, steps);
            SelectedPages = select;
            PageSelectionRequested?.Invoke(SelectedPages);
            if (SelectedPages.Count > 0)
            {
                GoToPage(SelectedPages[0]);
            }
        }
        finally
        {
            IsChangingPages = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task RotatePagesLeft() => ChangePagesAsync("Rotate pages", [new PageStep.Rotate(TargetPages, -1)], TargetPages);

    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task RotatePagesRight() => ChangePagesAsync("Rotate pages", [new PageStep.Rotate(TargetPages, 1)], TargetPages);

    private bool CanDeletePages() => CanChangePages() && TargetPages.Count < PageCount;

    /// <summary>Takes the pages out; every page can't go, a PDF has at least one.</summary>
    [RelayCommand(CanExecute = nameof(CanDeletePages))]
    private Task DeletePages()
    {
        var pages = TargetPages;
        var after = Math.Min(pages[0], PageCount - pages.Count - 1);
        return ChangePagesAsync(pages.Count == 1 ? "Delete page" : "Delete pages", [new PageStep.Delete(pages)], [after]);
    }

    /// <summary>Copies of the pages, put straight after the last of them.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task DuplicatePages()
    {
        var pages = TargetPages;
        var at = pages[^1] + 1;
        return ChangePagesAsync(pages.Count == 1 ? "Duplicate page" : "Duplicate pages", [new PageStep.Copy(pages, at)], [.. Enumerable.Range(at, pages.Count)]);
    }

    /// <summary>An empty page the size of the page it follows, as that page is shown.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task InsertBlankPage()
    {
        var after = TargetPages[^1];
        var g = Session.Pages[after].Geometry;
        return ChangePagesAsync("Add page", [new PageStep.Blank(after + 1, g.Width, g.Height)], [after + 1]);
    }

    /// <summary>An empty page in front of the first target page, the same size as it.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task InsertBlankPageBefore()
    {
        var before = TargetPages[0];
        var g = Session.Pages[before].Geometry;
        return ChangePagesAsync("Add page", [new PageStep.Blank(before, g.Width, g.Height)], [before]);
    }

    /// <summary>An empty page after the last one, the same size as it, whatever is picked.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePages))]
    private Task AddPageAtEnd()
    {
        var g = Session.Pages[PageCount - 1].Geometry;
        return ChangePagesAsync("Add page", [new PageStep.Blank(PageCount, g.Width, g.Height)], [PageCount]);
    }

    private bool CanMovePagesUp() => CanChangePages() && TargetPages[0] > 0;

    private bool CanMovePagesDown() => CanChangePages() && TargetPages[^1] < PageCount - 1;

    [RelayCommand(CanExecute = nameof(CanMovePagesUp))]
    private Task MovePagesUp() => MovePagesAsync(TargetPages, TargetPages[0] - 1);

    [RelayCommand(CanExecute = nameof(CanMovePagesDown))]
    private Task MovePagesDown() => MovePagesAsync(TargetPages, TargetPages[^1] + 2);

    /// <summary>Moves <paramref name="pages"/> together to the gap before page <paramref name="gap"/> (the page count for the end).</summary>
    public Task MovePagesAsync(IReadOnlyList<int> pages, int gap)
    {
        var to = gap - pages.Count(p => p < gap);
        var moved = Enumerable.Range(to, pages.Count).ToList();
        if (moved.SequenceEqual(pages))
        {
            return Task.CompletedTask;
        }

        return ChangePagesAsync(pages.Count == 1 ? "Move page" : "Move pages", [new PageStep.Move(pages, to)], moved);
    }

    /// <summary>The size the Page Size question starts from: the first target page as it is shown.</summary>
    public (double Width, double Height) TargetSize => Session.Pages[TargetPages[0]].Geometry is var g ? (g.Width, g.Height) : (612, 792);

    public Task ResizePagesAsync(PageSizeChoice size) =>
        ChangePagesAsync("Change page size", [new PageStep.Resize(TargetPages, size.Width, size.Height, size.Scale)], TargetPages);

    public Task CropPagesAsync(CropChoice crop) =>
        ChangePagesAsync("Crop pages", [new PageStep.CropMargins(TargetPages, crop.Left, crop.Top, crop.Right, crop.Bottom)], TargetPages);

    /// <summary>Pages of other files, put after the target pages.</summary>
    /// <summary>The pages of other PDFs, after the target pages or at <paramref name="gap"/>, picked afterwards.</summary>
    public Task InsertFilesAsync(IReadOnlyList<(byte[] Bytes, int Pages)> files, int? gap = null)
    {
        var at = gap ?? TargetPages[^1] + 1;
        var steps = new List<PageStep>();
        var next = at;
        foreach (var (bytes, pages) in files)
        {
            steps.Add(new PageStep.Insert(next, bytes, null));
            next += pages;
        }

        return ChangePagesAsync(next - at == 1 ? "Insert page" : "Insert pages", steps, [.. Enumerable.Range(at, next - at)]);
    }
}
