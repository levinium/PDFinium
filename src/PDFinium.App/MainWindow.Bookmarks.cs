using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PDFinium.App.ViewModels;

namespace PDFinium.App;

/// <summary>The bookmarks list: a click goes there, a double-click or F2 renames, Delete removes.</summary>
public partial class MainWindow
{
    private void OnBookmarkTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: BookmarkItem { IsEditing: false } item } && Model?.Current is { } doc)
        {
            doc.SelectedBookmark = item;
            doc.FollowBookmark(item, OpenUrl);
        }
    }

    private void OnBookmarkDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: BookmarkItem item } && Model?.Current is { } doc)
        {
            doc.SelectedBookmark = item;
            doc.RenameBookmarkCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnAttachmentDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (Model?.Current is { } doc && doc.OpenAttachmentCommand.CanExecute(null))
        {
            doc.OpenAttachmentCommand.Execute(null);
        }
    }

    private void OnBookmarkKeyDown(object? sender, KeyEventArgs e)
    {
        if (Model?.Current is not { SelectedBookmark: { IsEditing: false } item } doc)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                doc.RenameBookmarkCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Delete:
                doc.DeleteBookmarkCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                doc.FollowBookmark(item, OpenUrl);
                e.Handled = true;
                break;
        }
    }

    private void OnBookmarkEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: BookmarkItem item } || Model?.Current is not { } doc)
        {
            return;
        }

        if (e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            doc.FinishRename(item, keep: e.Key == Key.Enter);
            BookmarkTree.Focus();
        }
    }

    private void OnBookmarkEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: BookmarkItem item } && Model?.Current is { } doc)
        {
            doc.FinishRename(item, keep: true);
        }
    }

    private void OnBookmarkEditShown(object? sender, VisualTreeAttachmentEventArgs e) => FocusEditor(sender as TextBox);

    /// <summary>A title box that appears takes the keyboard, its words picked to type over.</summary>
    private void OnBookmarkEditPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && e.NewValue is true)
        {
            FocusEditor(sender as TextBox);
        }
    }

    private static void FocusEditor(TextBox? box)
    {
        if (box is { IsVisible: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            }, DispatcherPriority.Input);
        }
    }
}
