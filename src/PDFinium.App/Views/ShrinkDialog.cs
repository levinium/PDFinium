using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core.Pdf;

namespace PDFinium.App.Views;

/// <summary>How much to shrink a copy of the document.</summary>
public static class ShrinkDialog
{
    private static readonly (string Label, string Hint, int? Dpi)[] Choices =
    [
        ("Keep Pictures As They Are", "Packs the file tightly and drops what nothing uses. Nothing looks different.", null),
        ("High Quality Pictures", "Pictures at 200 dots per inch: good for printing.", 200),
        ("Medium Quality Pictures", "Pictures at 150 dots per inch: good on screen and for most printing.", 150),
        ("Small Pictures", "Pictures at 100 dots per inch: for email and the web.", 100),
    ];

    public static async Task<ShrinkOptions?> AskAsync(Window owner)
    {
        ShrinkOptions? result = null;
        var window = new Window
        {
            Title = "Save Smaller Copy", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var radios = Choices.Select((c, i) => new RadioButton
        {
            GroupName = "shrink", IsChecked = c.Dpi == 150,
            Content = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock { Text = c.Label },
                    new TextBlock { Text = c.Hint, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 },
                },
            },
        }).ToList();

        // A size to fit under: the settings are chosen for it.
        var megabytes = new NumericUpDown { Value = 10, Minimum = 0.1m, Maximum = 10000, Increment = 1, FormatString = "0.#", Width = 130 };
        var fit = new RadioButton
        {
            GroupName = "shrink",
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "Fit Under a Size" },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { megabytes, new TextBlock { Text = "MB", VerticalAlignment = VerticalAlignment.Center } } },
                    new TextBlock { Text = "Pictures as fine as the size allows: for an email or upload limit.", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 },
                },
            },
        };
        megabytes.ValueChanged += (_, _) => fit.IsChecked = true;
        radios.Add(fit);

        var ok = new Button { Content = Words(FluentIcons.Common.Icon.SaveCopy, "Save Copy"), MinWidth = 90, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true };
        ok.Click += (_, _) =>
        {
            var picked = radios.FindIndex(r => r.IsChecked == true);
            result = fit.IsChecked == true
                ? new ShrinkOptions(null, TargetBytes: (long)((megabytes.Value ?? 10) * 1024 * 1024))
                : new ShrinkOptions(Choices[Math.Max(0, picked)].Dpi);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Spacing = 10, Width = 440 };
        panel.Children.Add(new TextBlock { Text = "Save Smaller Copy", FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.AddRange(radios);
        panel.Children.Add(new TextBlock
        {
            Text = "The copy is saved under a new name; this document stays as it is. Pictures are only made smaller, never larger, and only where they are finer than they appear on the page.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75,
        });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        window.Content = panel;
        await window.ShowDialog(owner);
        return result;
    }

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };
}
