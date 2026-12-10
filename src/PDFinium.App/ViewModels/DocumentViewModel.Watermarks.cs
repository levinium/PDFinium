using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Taking watermarks and backgrounds off: only while there is one.</summary>
public sealed partial class DocumentViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveWatermarksCommand))]
    public partial bool HasWatermarks { get; set; }

    private int _watermarkCheck;

    private void InitWatermarks()
    {
        Session.ContentChanged += (_, _) => RefreshWatermarks();
        Session.PagesChanged += (_, _) => RefreshWatermarks();
        RefreshWatermarks();
    }

    private async void RefreshWatermarks()
    {
        var check = ++_watermarkCheck;
        bool has;
        try
        {
            has = await Session.HasWatermarksAsync();
        }
        catch (Exception e) when (e is PdfiumException or ObjectDisposedException or InvalidOperationException)
        {
            has = false;
        }

        if (check == _watermarkCheck)
        {
            HasWatermarks = has;
        }
    }

    /// <summary>Takes every watermark and background off every page, as one undo step.</summary>
    [RelayCommand(CanExecute = nameof(HasWatermarks))]
    private async Task RemoveWatermarks()
    {
        var removed = await Session.RemoveWatermarksAsync(PageIndexes);
        Notice?.Invoke(removed switch
        {
            0 => "There were no watermarks or backgrounds to take off.",
            1 => "Took the watermarks and backgrounds off 1 page.",
            _ => $"Took the watermarks and backgrounds off {removed} pages.",
        });
    }
}
