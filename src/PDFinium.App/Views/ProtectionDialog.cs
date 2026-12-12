using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core;
using PDFinium.Core.Pdf;

namespace PDFinium.App.Views;

/// <summary>What the password question returns: the new protection, or none.</summary>
public sealed record ProtectionChoice(Protection? Protection);

/// <summary>Passwords to open the file and to lift limits on what others may do.</summary>
public static class ProtectionDialog
{
    private static readonly (PdfPermissions Flag, string Label)[] Rights =
    [
        (PdfPermissions.Print, "Print"),
        (PdfPermissions.Copy, "Copy Text and Pictures"),
        (PdfPermissions.FillForms, "Fill In Forms"),
        (PdfPermissions.Comment, "Add Comments"),
        (PdfPermissions.Change, "Change Pages and Content"),
    ];

    public static async Task<ProtectionChoice?> AskAsync(Window owner, ProtectionStatus now, Protection? pending)
    {
        ProtectionChoice? result = null;
        var window = new Window
        {
            Title = "Password", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        TextBox Secret(string text, string hint) => new() { Text = text, PasswordChar = '•', Width = 260, PlaceholderText = hint };

        var needOpen = new CheckBox { Content = "Require a Password to Open", IsChecked = pending?.OpenPassword.Length > 0 || (pending == null && now.HasOpenPassword) };
        var open = Secret(pending?.OpenPassword ?? "", "Password");
        var openAgain = Secret(pending?.OpenPassword ?? "", "Type it again");
        var limit = new CheckBox { Content = "Limit What Others Can Do", IsChecked = pending is { PermissionsPassword.Length: > 0 } || (pending == null && now.Allowed != PdfPermissions.All) };
        var perms = Secret(pending?.PermissionsPassword ?? "", "Permissions password");
        var permsAgain = Secret(pending?.PermissionsPassword ?? "", "Type it again");
        var allowed = pending?.Allowed ?? now.Allowed;
        var boxes = Rights.Select(r => (r.Flag, Box: new CheckBox { Content = r.Label, IsChecked = allowed.HasFlag(r.Flag) })).ToList();
        // What's wrong shows right under the passwords it is about.
        var openProblem = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, FontSize = 12 };
        var limitProblem = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, FontSize = 12 };

        var ok = new Button { Content = Words(FluentIcons.Common.Icon.LockClosed, "Protect"), MinWidth = 90, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true };
        var openPanel = new StackPanel { Spacing = 6, Margin = new Thickness(26, 0, 0, 0), Children = { Row("Password", open), Row("Confirm", openAgain), openProblem } };
        var limitPanel = new StackPanel { Spacing = 6, Margin = new Thickness(26, 0, 0, 0), Children = { Row("Password", perms), Row("Confirm", permsAgain), limitProblem, new TextBlock { Text = "Others can:", Margin = new Thickness(0, 4, 0, 0) } } };
        foreach (var (_, box) in boxes)
        {
            limitPanel.Children.Add(box);
        }

        string? OpenProblem() =>
            needOpen.IsChecked != true ? null
            : string.IsNullOrEmpty(open.Text) ? "Type the password to open the file."
            : open.Text != openAgain.Text ? "The two passwords aren't the same."
            : null;

        string? LimitProblem() =>
            limit.IsChecked != true ? null
            : string.IsNullOrEmpty(perms.Text) ? "Type a permissions password, so only you can lift the limits."
            : perms.Text != permsAgain.Text ? "The two passwords aren't the same."
            : needOpen.IsChecked == true && perms.Text == open.Text ? "Use a permissions password that differs from the open password, or anyone who can open the file can lift the limits."
            : null;

        void Refresh()
        {
            openPanel.IsEnabled = needOpen.IsChecked == true;
            limitPanel.IsEnabled = limit.IsChecked == true;
            var (o, l) = (OpenProblem(), LimitProblem());
            openProblem.Text = o ?? "";
            openProblem.IsVisible = o != null;
            limitProblem.Text = l ?? "";
            limitProblem.IsVisible = l != null;
            ok.IsEnabled = o == null && l == null;
            ok.Content = needOpen.IsChecked == true || limit.IsChecked == true
                ? Words(FluentIcons.Common.Icon.LockClosed, "Protect")
                : Words(FluentIcons.Common.Icon.LockOpen, now.IsProtected ? "Remove Protection" : "OK");
        }

        foreach (var c in new[] { needOpen, limit })
        {
            c.IsCheckedChanged += (_, _) => Refresh();
        }

        foreach (var t in new[] { open, openAgain, perms, permsAgain })
        {
            t.TextChanged += (_, _) => Refresh();
        }

        ok.Click += (_, _) =>
        {
            var useOpen = needOpen.IsChecked == true;
            var useLimit = limit.IsChecked == true;
            var rights = useLimit ? boxes.Where(b => b.Box.IsChecked == true).Aggregate(PdfPermissions.None, (a, b) => a | b.Flag) : PdfPermissions.All;
            result = new ProtectionChoice(useOpen || useLimit
                ? new Protection(useOpen ? open.Text ?? "" : "", useLimit ? perms.Text ?? "" : "", rights)
                : null);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        var current = !now.IsProtected ? "This file isn't protected."
            : $"This file is protected ({now.Method}). "
              + (now.HasOpenPassword ? "It needs a password to open. " : "It opens without a password. ")
              + (now.Allowed == PdfPermissions.All ? "Others can do anything with it." : "Others can: " + Describe(now.Allowed) + ".");
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Spacing = 10, Width = 470 };
        panel.Children.Add(new TextBlock { Text = "Password", FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = current + (now.Pending ? " (Changes when you save.)" : ""), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(needOpen);
        panel.Children.Add(openPanel);
        panel.Children.Add(limit);
        panel.Children.Add(limitPanel);
        panel.Children.Add(new TextBlock
        {
            Text = "Saving protects the file with AES-256. Keep the passwords somewhere safe: nobody, PDFinium included, can open the file without them. PDF readers honour the limits, but anyone who can open the file can read everything in it.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75,
        });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        window.Content = panel;
        Refresh();
        await window.ShowDialog(owner);
        return result;
    }

    public static string Describe(PdfPermissions allowed)
    {
        var names = Rights.Where(r => allowed.HasFlag(r.Flag)).Select(r => r.Label.ToLowerInvariant()).ToList();
        return names.Count == 0 ? "only read it" : string.Join(", ", names);
    }

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };

    private static Control Row(string label, Control field) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 10,
        Children = { new TextBlock { Text = label, Width = 80, VerticalAlignment = VerticalAlignment.Center }, field },
    };
}
