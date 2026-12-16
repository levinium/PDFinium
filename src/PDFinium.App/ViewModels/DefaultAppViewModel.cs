using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.App.Services;

namespace PDFinium.App.ViewModels;

/// <summary>
/// The File tab's quiet offer to open PDFs in PDFinium: shown only when it isn't already the
/// default, and checked again whenever the window comes back to the front (from Settings).
/// </summary>
public sealed partial class DefaultAppViewModel : ObservableObject
{
    private readonly bool _canOffer;

    /// <param name="canOffer">Whether this copy can offer it (installed, or an app bundle); the UI check passes its own.</param>
    /// <param name="isDefault">Asks whether PDFs open in PDFinium; the UI check passes its own.</param>
    /// <param name="makeDefault">Makes it so, or opens where the user does; true if it is the default now.</param>
    public DefaultAppViewModel(bool? canOffer = null, Func<bool>? isDefault = null, Func<bool>? makeDefault = null)
    {
        _canOffer = canOffer ?? DefaultPdfApp.CanOffer();
        _isDefault = isDefault ?? DefaultPdfApp.IsDefault;
        _makeDefault = makeDefault ?? DefaultPdfApp.MakeDefault;
        Refresh();
    }

    private readonly Func<bool> _isDefault;
    private readonly Func<bool> _makeDefault;

    /// <summary>The Make Default button shows: this copy can, and PDFs open elsewhere.</summary>
    [ObservableProperty]
    public partial bool CanMake { get; private set; }

    /// <summary>PDFs open in PDFinium.</summary>
    [ObservableProperty]
    public partial bool IsDefault { get; private set; }

    /// <summary>What to do next, after the button sent the user to Settings ("" otherwise).</summary>
    [ObservableProperty]
    public partial string Hint { get; private set; } = "";

    public void Refresh()
    {
        if (!_canOffer)
        {
            return;
        }

        IsDefault = _isDefault();
        CanMake = !IsDefault;
        if (IsDefault)
        {
            Hint = "";
        }
    }

    [RelayCommand]
    private void Make()
    {
        try
        {
            if (_makeDefault())
            {
                Refresh();
                return;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Hint = "Couldn't change the default app here. Choose PDFinium for PDF files in your system's settings.";
            return;
        }

        Hint = OperatingSystem.IsWindows()
            ? "In Settings, click Set Default at the top of PDFinium's page."
            : "Confirm the change in the window your system shows.";
    }
}
