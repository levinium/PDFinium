using PDFinium.Core.Annotations;

namespace PDFinium.App.Views;

/// <summary>Reading a typed web or email address as a link.</summary>
public static class LinkDialog
{
    /// <summary>The web address as typed, with https:// added when it has no scheme; null if it isn't one.</summary>
    public static string? WebAddress(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            return LinkTarget.IsSafeUri(text) ? text : null;
        }

        if (!text.Contains("://", StringComparison.Ordinal) && !text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Contains('@') && !text.Contains('/') ? "mailto:" + text : "https://" + text;
        }

        return LinkTarget.IsSafeUri(text) && (text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Host.Contains('.'))
            ? text
            : null;
    }
}
