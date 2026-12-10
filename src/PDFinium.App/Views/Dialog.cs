using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace PDFinium.App.Views;

/// <summary>Small modal questions: a message with buttons, or a password prompt.</summary>
public static class Dialog
{
    /// <summary>A button's words with an icon for the usual answers (just the words for any other).</summary>
    private static object Label(string text)
    {
        FluentIcons.Common.Icon? icon = text switch
        {
            "Save" => FluentIcons.Common.Icon.Save,
            "Don't Save" or "Discard" => FluentIcons.Common.Icon.DocumentDismiss,
            "Cancel" or "Close" => FluentIcons.Common.Icon.Dismiss,
            "OK" => FluentIcons.Common.Icon.Checkmark,
            "Open" or "Open Recovered Copy" => FluentIcons.Common.Icon.FolderOpen,
            "Unlock" => FluentIcons.Common.Icon.LockOpen,
            "Get LibreOffice" => FluentIcons.Common.Icon.ArrowDownload,
            _ => null,
        };
        if (icon is not { } shown)
        {
            return text;
        }

        var panel = new StackPanel { Classes = { "iconText" } };
        panel.Children.Add(new FluentIcons.Avalonia.FluentIcon { Icon = shown });
        panel.Children.Add(new TextBlock { Text = text });
        return panel;
    }

    /// <summary>Shows a message; returns the index of the button pressed (Escape or closing = <paramref name="cancelIndex"/>).</summary>
    public static async Task<int> ShowAsync(Window owner, string title, string message, string[] buttons, int cancelIndex)
    {
        var result = cancelIndex;
        var window = Frame(title);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = Label(buttons[i]), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0)
            {
                button.Classes.Add("accent");
                button.IsDefault = true;
            }

            if (i == cancelIndex)
            {
                button.IsCancel = true;
            }

            button.Click += (_, _) =>
            {
                result = index;
                window.Close();
            };
            row.Children.Add(button);
        }

        window.Content = Body(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 }, row);
        await window.ShowDialog(owner);
        return result;
    }

    public static Task<string?> AskPasswordAsync(Window owner, string fileName) =>
        AskSecretAsync(owner, "Password required", $"\"{fileName}\" is protected. Enter its password to open it.", "Open");

    /// <summary>Asks for a password; null when cancelled.</summary>
    public static async Task<string?> AskSecretAsync(Window owner, string title, string message, string button)
    {
        string? result = null;
        var window = Frame(title);
        var box = new TextBox { PasswordChar = '•', PlaceholderText = "Password", MinWidth = 300 };
        var ok = new Button { Content = Label(button), MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = Label("Cancel"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) =>
        {
            result = box.Text ?? "";
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
                box,
            },
        };
        window.Content = Body(title, content, row);
        window.Opened += (_, _) => box.Focus();
        await window.ShowDialog(owner);
        return result;
    }

    private static Window Frame(string title) => new()
    {
        Title = title,
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        MinWidth = 360,
    };

    private static Control Body(string title, Control content, Control buttons) => new StackPanel
    {
        Margin = new Thickness(22, 18, 22, 18),
        Spacing = 14,
        Children =
        {
            new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
            content,
            buttons,
        },
    };
}
