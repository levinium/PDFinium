using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFinium.Core.Signatures;

namespace PDFinium.App.ViewModels;

/// <summary>A certificate signature as the Signatures panel lists it.</summary>
public sealed record SignatureItem(SignatureCheck Check)
{
    public string Signer => Check.Signer;

    public string When => Check.Signed is { } time
        ? "Signed " + time.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)
        : "No signing time given";

    public string State =>
        !Check.Intact ? "Not valid. " + Check.Problem
        : Check.CoversWholeFile ? "Unchanged since it was signed."
        : "Unchanged for what it signed; changes were saved after it.";

    public string Trust => !Check.Intact ? ""
        : Check.Trusted ? "The certificate is from an authority this computer trusts."
        : "The certificate isn't from an authority this computer trusts, so the name can't be confirmed.";

    public bool HasTrust => Trust.Length > 0;

    public string Details => string.Join(" · ", new[]
    {
        Check.Reason.Length > 0 ? "Reason: " + Check.Reason : "",
        Check.Location.Length > 0 ? "Location: " + Check.Location : "",
        Check.Page is { } page ? $"Page {page + 1}" : "",
        "Field: " + Check.Field,
    }.Where(s => s.Length > 0));

    public FluentIcons.Common.Icon Icon =>
        !Check.Intact ? FluentIcons.Common.Icon.ShieldError
        : Check.Trusted && Check.CoversWholeFile ? FluentIcons.Common.Icon.ShieldCheckmark
        : FluentIcons.Common.Icon.Warning;
}

/// <summary>The certificate signatures in the file, in the left panel's Signatures list.</summary>
public sealed partial class DocumentViewModel
{
    public IReadOnlyList<SignatureItem> SignatureItems { get; private set; } = [];

    public bool HasSignatures => SignatureItems.Count > 0;

    public bool ShowingSignatures => LeftPanel == LeftPanel.Signatures;

    [ObservableProperty]
    public partial SignatureItem? SelectedSignature { get; set; }

    private bool _signaturesAnnounced;

    private void InitSignatures()
    {
        // Saving can add to the file after a signature, which changes what the panel says.
        Session.DocumentInfoChanged += (_, _) => _ = RebuildSignaturesAsync();
        _ = RebuildSignaturesAsync();
    }

    private async Task RebuildSignaturesAsync()
    {
        IReadOnlyList<SignatureCheck> checks;
        try
        {
            checks = await Session.CheckSignaturesAsync();
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            return;
        }

        SignatureItems = [.. checks.Select(c => new SignatureItem(c))];
        OnPropertyChanged(nameof(SignatureItems));
        OnPropertyChanged(nameof(HasSignatures));
        if (!_signaturesAnnounced && checks.Count > 0)
        {
            _signaturesAnnounced = true;
            var bad = checks.Count(c => !c.Intact);
            Notice?.Invoke(bad > 0
                ? $"This file has {(checks.Count == 1 ? "a signature" : $"{checks.Count} signatures")}, and {(bad == 1 ? "one is" : $"{bad} are")} not valid. See the Signatures tab."
                : $"Signed by {string.Join(", ", checks.Select(c => c.Signer).Distinct())}. The Signatures tab shows the details.");
        }
    }

    partial void OnSelectedSignatureChanged(SignatureItem? value)
    {
        if (value?.Check.Page is { } page)
        {
            CurrentPage = page + 1;
        }
    }
}
