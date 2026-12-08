using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using PDFinium.App.ViewModels;
using PDFinium.Core.Forms;

namespace PDFinium.App.Views;

/// <summary>
/// The right-hand panel: the selected field's settings. Most are plain bindings; the choices
/// list and "on by default" translate between what the user types and the model here.
/// </summary>
public partial class PropertiesPanel : UserControl
{
    private DocumentViewModel? _doc;
    private FormField? _field;
    private bool _loading;

    public PropertiesPanel()
    {
        InitializeComponent();
        OptionsBox.LostFocus += (_, _) => CommitOptions();
        DefaultOn.IsCheckedChanged += (_, _) =>
        {
            if (!_loading && _field != null)
            {
                _field.DefaultValue = DefaultOn.IsChecked == true ? _field.ExportValue : "";
            }
        };
    }

    /// <summary>Puts the cursor in the Name box (a double-click on a field asks for this).</summary>
    public void FocusName()
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_doc != null)
        {
            _doc.PropertyChanged -= OnDocumentPropertyChanged;
        }

        _doc = DataContext as DocumentViewModel;
        if (_doc != null)
        {
            _doc.PropertyChanged += OnDocumentPropertyChanged;
        }

        Track(_doc?.Primary);
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Primary))
        {
            Track(_doc?.Primary);
        }
    }

    private void Track(FormField? field)
    {
        if (_field == field)
        {
            return;
        }

        CommitOptions();
        if (_field != null)
        {
            _field.PropertyChanged -= OnFieldChanged;
        }

        _field = field;
        if (_field != null)
        {
            _field.PropertyChanged += OnFieldChanged;
        }

        Load();
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FormField.Options) or nameof(FormField.DefaultValue) or nameof(FormField.ExportValue))
        {
            Load();
        }
    }

    private void Load()
    {
        _loading = true;
        try
        {
            if (!OptionsBox.IsFocused)
            {
                OptionsBox.Text = _field == null ? "" : string.Join(Environment.NewLine, _field.Options);
            }

            DefaultOn.IsChecked = _field != null && _field.DefaultValue.Length > 0 && _field.DefaultValue == _field.ExportValue;
        }
        finally
        {
            _loading = false;
        }
    }

    private void CommitOptions()
    {
        if (_field is not { HasOptions: true })
        {
            return;
        }

        var lines = (OptionsBox.Text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToList();
        if (!lines.SequenceEqual(_field.Options))
        {
            _field.Options = new ObservableCollection<string>(lines);
        }
    }
}
