using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core.Document;

namespace PDFinium.App.Views;

/// <summary>The document's title, author, subject and keywords, with what the file says about where it came from.</summary>
public static class PropertiesDialog
{
    public static async Task<DocumentInfo?> AskAsync(Window owner, DocumentInfo info, string fileName, int pageCount)
    {
        DocumentInfo? result = null;
        var window = new Window
        {
            Title = "Document Properties", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        TextBox Box(string text, string hint) => new() { Text = text, Width = 340, PlaceholderText = hint };
        var title = Box(info.Title, "Shown instead of the file name by many readers");
        var author = Box(info.Author, "");
        var subject = Box(info.Subject, "");
        var keywords = Box(info.Keywords, "Words to find it by, separated by commas");

        var ok = new Button { Content = Words(FluentIcons.Common.Icon.Checkmark, "OK"), MinWidth = 90, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true };
        ok.Click += (_, _) =>
        {
            result = info with
            {
                Title = (title.Text ?? "").Trim(), Author = (author.Text ?? "").Trim(),
                Subject = (subject.Text ?? "").Trim(), Keywords = (keywords.Text ?? "").Trim(),
            };
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        string When(DateTimeOffset? d) => d is { } v ? v.LocalDateTime.ToString("f", CultureInfo.CurrentCulture) : "";
        var facts = new (string Label, string Value)[]
        {
            ("File", fileName),
            ("Pages", pageCount.ToString(CultureInfo.CurrentCulture)),
            ("Created", When(info.Created)),
            ("Changed", When(info.Modified)),
            ("Made With", info.Creator),
            ("PDF Made By", info.Producer),
        };

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "Document Properties", FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row("Title", title));
        panel.Children.Add(Row("Author", author));
        panel.Children.Add(Row("Subject", subject));
        panel.Children.Add(Row("Keywords", keywords));
        panel.Children.Add(new TextBlock { Text = "From the File", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        foreach (var (label, value) in facts.Where(f => f.Value.Length > 0))
        {
            panel.Children.Add(Row(label, new SelectableTextBlock { Text = value, Width = 340, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }));
        }

        panel.Children.Add(new TextBlock
        {
            Text = "Changes are saved with the document. The date it was changed is set when you save.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 450, FontSize = 12, Opacity = 0.75,
        });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        window.Content = panel;
        window.Opened += (_, _) => title.Focus();
        await window.ShowDialog(owner);
        return result;
    }

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };

    private static Control Row(string label, Control field) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 10,
        Children = { new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center }, field },
    };
}
