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
            ItemSettings = value == null ? null : new PageItemSettings(Session, value);
            if (value != null)
            {
                SidePanel = SidePanel.Properties; // Its settings are on the Properties side.
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedItem));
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

    /// <summary>The "pick a field type" hint: only when neither a field nor a page item is picked.</summary>
    public bool ShowsPropertiesHint => !HasSelection && !HasSelectedItem;

    [RelayCommand(CanExecute = nameof(HasSelectedItem))]
    private void DeleteItem()
    {
        if (_selectedItem is { } item)
        {
            Session.DeleteItem(item);
            SelectedItem = null;
        }
    }

    private void OnContentEdited(object? sender, EventArgs e) => _itemSettings?.Refresh();
}
