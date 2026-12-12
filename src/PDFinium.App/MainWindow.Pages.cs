using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFinium.App.ViewModels;

namespace PDFinium.App;

/// <summary>The page thumbnails: picking pages, the Delete key, and dragging pages to a new place.</summary>
public partial class MainWindow
{
    private const double DragStart = 8;

    private Point? _thumbPress;
    private int _thumbPressed = -1;
    private IReadOnlyList<int> _thumbDragPages = [];
    private bool _thumbDragging;
    private DocumentViewModel? _pagesDoc;

    /// <summary>Pointer handling for the thumbnails, wired once the window's parts exist.</summary>
    private void InitThumbnails()
    {
        Thumbs.AddHandler(PointerPressedEvent, OnThumbPressed, RoutingStrategies.Tunnel);
        Thumbs.AddHandler(PointerMovedEvent, OnThumbMoved, RoutingStrategies.Tunnel);
        Thumbs.AddHandler(PointerReleasedEvent, OnThumbReleased, RoutingStrategies.Tunnel);
        Thumbs.AddHandler(PointerCaptureLostEvent, (_, _) => EndThumbDrag(), RoutingStrategies.Tunnel);
    }

    /// <summary>The document the thumbnails show changed: listen for its page changes.</summary>
    private void WatchPages(DocumentViewModel? doc)
    {
        if (_pagesDoc != null)
        {
            _pagesDoc.PageSelectionRequested -= OnPageSelectionRequested;
            _pagesDoc.PagesChanged -= OnThumbPagesChanged;
            _pagesDoc.ThumbnailsStale -= OnThumbnailsStale;
        }

        _pagesDoc = doc;
        if (doc != null)
        {
            doc.PageSelectionRequested += OnPageSelectionRequested;
            doc.PagesChanged += OnThumbPagesChanged;
            doc.ThumbnailsStale += OnThumbnailsStale;
        }
    }

    /// <summary>The pages' content changed: the thumbnails draw it (keeping the old picture until then).</summary>
    private void OnThumbnailsStale(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var thumb in Thumbs.GetVisualDescendants().OfType<Controls.PageThumbnail>())
            {
                thumb.InvalidateVisual();
            }
        }, DispatcherPriority.Background);

    /// <summary>Every thumbnail draws its page again: the same number may be another page now.</summary>
    private void OnThumbPagesChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var thumb in Thumbs.GetVisualDescendants().OfType<Controls.PageThumbnail>())
            {
                thumb.InvalidateMeasure();
                thumb.InvalidateVisual();
            }
        }, DispatcherPriority.Loaded);

    /// <summary>After a page change: the new pages' thumbnails, once listed, show as picked.</summary>
    private void OnPageSelectionRequested(IReadOnlyList<int> pages) =>
        Dispatcher.UIThread.Post(() =>
        {
            _syncingThumbs = true;
            try
            {
                Thumbs.Selection.Clear();
                foreach (var p in pages)
                {
                    Thumbs.Selection.Select(p);
                }

                if (pages.Count > 0 && Thumbs.ContainerFromIndex(pages[0]) is { } first)
                {
                    first.BringIntoView();
                }
            }
            finally
            {
                _syncingThumbs = false;
            }
        }, DispatcherPriority.Loaded);

    private void OnThumbnailSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (Model?.Current is not { } doc)
        {
            return;
        }

        var picked = Thumbs.Selection.SelectedIndexes.ToList();
        doc.SelectedPages = picked;
        if (!_syncingThumbs && picked.Count == 1 && picked[0] != doc.CurrentPage - 1)
        {
            doc.GoToPage(picked[0]);
        }
    }

    private void OnThumbnailKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Back && Model?.Current is { } doc && doc.DeletePagesCommand.CanExecute(null))
        {
            e.Handled = true;
            doc.DeletePagesCommand.Execute(null);
        }
    }

    private int ThumbIndexAt(Point inList)
    {
        if (Thumbs.InputHitTest(inList) is Visual hit && hit.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item)
        {
            return Thumbs.IndexFromContainer(item);
        }

        return -1;
    }

    private void OnThumbPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(Thumbs);
        if (!point.Properties.IsLeftButtonPressed || Model?.Current is not { } doc)
        {
            return;
        }

        _thumbPressed = ThumbIndexAt(point.Position);
        _thumbPress = _thumbPressed >= 0 ? point.Position : null;

        // Dragging one of several picked pages moves all of them; the press itself may pick only it.
        _thumbDragPages = doc.SelectedPages.Contains(_thumbPressed) && e.KeyModifiers == KeyModifiers.None ? doc.SelectedPages : [_thumbPressed];
    }

    private void OnThumbMoved(object? sender, PointerEventArgs e)
    {
        if (_thumbPress is not { } start || Model?.Current is not { IsChangingPages: false } doc)
        {
            return;
        }

        var at = e.GetPosition(Thumbs);
        if (!_thumbDragging)
        {
            if (Math.Abs(at.Y - start.Y) < DragStart && Math.Abs(at.X - start.X) < DragStart)
            {
                return;
            }

            _thumbDragging = true;
            e.Pointer.Capture(Thumbs);
            _syncingThumbs = true;
            Thumbs.Selection.Clear();
            foreach (var p in _thumbDragPages)
            {
                Thumbs.Selection.Select(p);
            }

            _syncingThumbs = false;
        }

        e.Handled = true;
        var gap = GapAt(at, doc.PageCount, out var lineY);
        ThumbDropLine.IsVisible = gap >= 0;
        ThumbDropLine.Width = Math.Max(0, Thumbs.Bounds.Width - 24);
        Avalonia.Controls.Canvas.SetTop(ThumbDropLine, lineY - 1.5);
        AutoScrollThumbs(at);
    }

    private async void OnThumbReleased(object? sender, PointerReleasedEventArgs e)
    {
        var dragging = _thumbDragging;
        var pages = _thumbDragPages;
        var gap = dragging && Model?.Current is { } d ? GapAt(e.GetPosition(Thumbs), d.PageCount, out _) : -1;
        EndThumbDrag();
        if (!dragging)
        {
            return;
        }

        e.Handled = true;
        e.Pointer.Capture(null);
        if (gap >= 0 && Model?.Current is { } doc)
        {
            await doc.MovePagesAsync(pages, gap);
        }
    }

    private void EndThumbDrag()
    {
        _thumbPress = null;
        _thumbDragging = false;
        ThumbDropLine.IsVisible = false;
    }

    /// <summary>The gap between pages nearest <paramref name="at"/> (0 before the first, the page count after the last).</summary>
    private int GapAt(Point at, int count, out double lineY)
    {
        lineY = 0;
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < count; i++)
        {
            if (Thumbs.ContainerFromIndex(i) is not { } item || item.TranslatePoint(default, Thumbs) is not { } top)
            {
                continue;
            }

            foreach (var (gap, y) in new[] { (i, top.Y), (i + 1, top.Y + item.Bounds.Height) })
            {
                var distance = Math.Abs(at.Y - y);
                if (distance < bestDistance)
                {
                    (best, bestDistance, lineY) = (gap, distance, y);
                }
            }
        }

        return best;
    }

    /// <summary>Near the top or bottom of the list while dragging, the list scrolls.</summary>
    private void AutoScrollThumbs(Point at)
    {
        if (Thumbs.Scroll is not ScrollViewer scroller)
        {
            return;
        }

        const double Edge = 30;
        var step = at.Y < Edge ? -12 : at.Y > Thumbs.Bounds.Height - Edge ? 12 : 0;
        if (step != 0)
        {
            scroller.Offset = scroller.Offset.WithY(Math.Max(0, scroller.Offset.Y + step));
        }
    }

    public async Task<IReadOnlyList<string>> PickPdfsToInsertAsync(string title = "Insert pages from")
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter = [PdfType],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public Task<PageSizeChoice?> AskPageSizeAsync(double width, double height, string pages) =>
        Views.PageSizeDialogs.AskPageSizeAsync(this, width, height, pages);

    public Task<CropChoice?> AskCropAsync(string pages) => Views.PageSizeDialogs.AskCropAsync(this, pages);

    public Task<Views.HeaderFooterChoice?> AskHeaderFooterAsync(Core.HeaderFooter start, int pageCount, int pickedCount, bool bates) =>
        Views.HeaderFooterDialog.AskAsync(this, start, pageCount, pickedCount, bates);

    public Task<Views.WatermarkChoice?> AskWatermarkAsync(Core.Watermark start, int pageCount, int pickedCount, Func<Task<Views.ChosenPicture?>> pickPicture) =>
        Views.WatermarkDialog.AskWatermarkAsync(this, start, pageCount, pickedCount, pickPicture);

    public Task<PDFinium.Core.Document.DocumentInfo?> AskPropertiesAsync(PDFinium.Core.Document.DocumentInfo info, string fileName, int pageCount) =>
        Views.PropertiesDialog.AskAsync(this, info, fileName, pageCount);

    public async Task<IReadOnlyList<string>> PickFilesToAttachAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = "Attach files", AllowMultiple = true });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> PickAttachmentSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save attached file", SuggestedFileName = suggestedName, ShowOverwritePrompt = true,
            DefaultExtension = System.IO.Path.GetExtension(suggestedName).TrimStart('.'),
        });
        return file?.TryGetLocalPath();
    }

    public void OpenFile(string path) => _ = Launcher.LaunchFileInfoAsync(new System.IO.FileInfo(path));

    public Task<Views.BackgroundChoice?> AskBackgroundAsync(Core.PageBackground start, int pageCount, int pickedCount, Func<Task<Views.ChosenPicture?>> pickPicture) =>
        Views.WatermarkDialog.AskBackgroundAsync(this, start, pageCount, pickedCount, pickPicture);

    public Task<Core.Annotations.LinkTarget?> AskLinkAsync(Core.Annotations.LinkTarget? current, int pageCount, int currentPage) =>
        Views.LinkDialog.AskAsync(this, current, pageCount, currentPage);

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }
}
