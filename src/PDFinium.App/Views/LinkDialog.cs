using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core.Annotations;

namespace PDFinium.App.Views;

/// <summary>Where a link goes: a page in this document, or a web address.</summary>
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

    public static async Task<LinkTarget?> AskAsync(Window owner, LinkTarget? current, int pageCount, int suggestedPage)
    {
        LinkTarget? result = null;
        var window = new Window
        {
            Title = current == null ? "Add Link" : "Change Link", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MinWidth = 400,
        };

        var toPage = new RadioButton { Content = "A Page in This Document", GroupName = "target", IsChecked = current?.Uri == null };
        var toWeb = new RadioButton { Content = "A Web Address", GroupName = "target", IsChecked = current?.Uri != null };
        var page = new NumericUpDown
        {
            Minimum = 1, Maximum = Math.Max(1, pageCount), Increment = 1, FormatString = "0", Width = 130, HorizontalAlignment = HorizontalAlignment.Left,
            Value = Math.Clamp((current?.Page is >= 0 and var p ? p : suggestedPage) + 1, 1, Math.Max(1, pageCount)),
        };
        var web = new TextBox { Text = current?.Uri ?? "", PlaceholderText = "example.org", Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var problem = new TextBlock { FontSize = 12, Foreground = Brushes.Firebrick, IsVisible = false };

        static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
        {
            Classes = { "iconText" },
            Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
        };

        var ok = new Button { Content = Words(FluentIcons.Common.Icon.Link, current == null ? "Add Link" : "Change Link"), MinWidth = 90, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true };

        void Refresh()
        {
            page.IsEnabled = toPage.IsChecked == true;
            web.IsEnabled = toWeb.IsChecked == true;
            var bad = toWeb.IsChecked == true && WebAddress(web.Text) == null;
            ok.IsEnabled = !bad;
            problem.Text = (web.Text ?? "").Trim().Length == 0 ? "Type the address it opens." : "That isn't a web or email address.";
            problem.IsVisible = bad && (web.Text ?? "").Trim().Length > 0;
        }

        toPage.IsCheckedChanged += (_, _) => Refresh();
        toWeb.IsCheckedChanged += (_, _) => Refresh();
        web.TextChanged += (_, _) => Refresh();
        web.GotFocus += (_, _) => toWeb.IsChecked = true;
        Refresh();

        ok.Click += (_, _) =>
        {
            if (toWeb.IsChecked == true)
            {
                result = WebAddress(web.Text) is { } address ? LinkTarget.ToWeb(address) : null;
            }
            else
            {
                var chosen = (int)(page.Value ?? 1) - 1;
                result = LinkTarget.ToPage(chosen, current?.Page == chosen ? current.Top : null);
            }

            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        window.Content = new StackPanel
        {
            Margin = new Thickness(22, 18, 22, 18), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Link Goes To", FontSize = 17, FontWeight = FontWeight.SemiBold },
                toPage,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(28, 0, 0, 0), Children = { new TextBlock { Text = "Page", VerticalAlignment = VerticalAlignment.Center }, page, new TextBlock { Text = $"of {pageCount}", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 } } },
                toWeb,
                new StackPanel { Margin = new Thickness(28, 0, 0, 0), Spacing = 4, Children = { web, problem } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
            },
        };
        await window.ShowDialog(owner);
        return result;
    }
}
