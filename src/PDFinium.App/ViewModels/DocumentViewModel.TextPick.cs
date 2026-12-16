using CommunityToolkit.Mvvm.ComponentModel;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Words of the page's own text, picked with the Select tool: one rectangle per line.</summary>
public sealed record PickedText(int Page, IReadOnlyList<PdfRect> Lines, string Text);

/// <summary>Picking the page's own text with the Select tool, to copy it or link it.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>The words picked on a page with the Select tool; null when none are.</summary>
    [ObservableProperty]
    public partial PickedText? PickedText { get; set; }

    /// <summary>Puts text on the clipboard; set by the window.</summary>
    public Action<string>? CopyText { get; set; }

    partial void OnPickedTextChanged(PickedText? value)
    {
        CopyCommand.NotifyCanExecuteChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
