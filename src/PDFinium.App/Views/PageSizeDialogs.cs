using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.App.ViewModels;

namespace PDFinium.App.Views;

/// <summary>The Page Size and Crop questions on the Pages tab.</summary>
public static class PageSizeDialogs
{
    private sealed record Paper(string Name, double Width, double Height);

    private static readonly Paper[] Papers =
    [
        new("Letter (8.5 × 11 in)", 612, 792),
        new("Legal (8.5 × 14 in)", 612, 1008),
        new("Tabloid (11 × 17 in)", 792, 1224),
        new("A3 (297 × 420 mm)", 841.89, 1190.55),
        new("A4 (210 × 297 mm)", 595.28, 841.89),
        new("A5 (148 × 210 mm)", 419.53, 595.28),
    ];

    private static readonly string[] Units = ["Inches", "Millimetres"];

    private static double PointsPer(int unit) => unit == 0 ? 72 : 72 / 25.4;

    private static NumericUpDown Number(double max) => new()
    {
        Minimum = 0, Maximum = (decimal)max, Increment = 0.25m, FormatString = "0.##", Width = 130,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    private static Control Row(string label, Control field) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 10,
        Children = { new TextBlock { Text = label, Width = 90, VerticalAlignment = VerticalAlignment.Center }, field },
    };

    private static (Button Ok, Button Cancel, StackPanel Row) Buttons(string ok, FluentIcons.Common.Icon icon)
    {
        static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
        {
            Classes = { "iconText" },
            Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
        };

        var okButton = new Button { Content = Words(icon, ok), MinWidth = 90, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true };
        return (okButton, cancel, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { okButton, cancel } });
    }

    private static Window Frame(string title) => new()
    {
        Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, MinWidth = 380,
    };

    private static Control Body(string title, string pages, Control content, Control buttons) => new StackPanel
    {
        Margin = new Thickness(22, 18, 22, 18), Spacing = 14,
        Children =
        {
            new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = "For " + pages, Opacity = 0.75 },
                },
            },
            content,
            buttons,
        },
    };

    /// <summary>Asks for a paper size; <paramref name="width"/> and <paramref name="height"/> (points, as shown) start it off.</summary>
    public static async Task<PageSizeChoice?> AskPageSizeAsync(Window owner, double width, double height, string pages)
    {
        PageSizeChoice? result = null;
        var window = Frame("Page Size");
        var paper = new ComboBox { ItemsSource = Papers.Select(p => p.Name).Append("Custom").ToList(), Width = 230 };
        var unit = new ComboBox { ItemsSource = Units, SelectedIndex = 0, Width = 130 };
        var w = Number(200);
        var h = Number(200);
        var swap = new Button
        {
            Content = new StackPanel { Classes = { "iconText" }, Children = { new FluentIcons.Avalonia.FluentIcon { Icon = FluentIcons.Common.Icon.ArrowSwap }, new TextBlock { Text = "Swap" } } },
        };
        var scale = new RadioButton { Content = "Scale the Content to Fit", IsChecked = true, GroupName = "content" };
        var keep = new RadioButton { Content = "Keep the Content Its Size", GroupName = "content" };
        var points = (W: width, H: height);
        var updating = false;

        void Show()
        {
            updating = true;
            var k = PointsPer(unit.SelectedIndex);
            w.Value = (decimal)Math.Round(points.W / k, 2);
            h.Value = (decimal)Math.Round(points.H / k, 2);
            var match = Array.FindIndex(Papers, p => (Math.Abs(p.Width - points.W) < 1 && Math.Abs(p.Height - points.H) < 1)
                || (Math.Abs(p.Height - points.W) < 1 && Math.Abs(p.Width - points.H) < 1));
            paper.SelectedIndex = match >= 0 ? match : Papers.Length;
            updating = false;
        }

        paper.SelectionChanged += (_, _) =>
        {
            if (!updating && paper.SelectedIndex >= 0 && paper.SelectedIndex < Papers.Length)
            {
                var p = Papers[paper.SelectedIndex];

                // Keeps the way round the page is now.
                points = points.W > points.H ? (Math.Max(p.Width, p.Height), Math.Min(p.Width, p.Height)) : (p.Width, p.Height);
                Show();
            }
        };
        unit.SelectionChanged += (_, _) => Show();
        void Typed()
        {
            if (!updating)
            {
                var k = PointsPer(unit.SelectedIndex);
                points = ((double)(w.Value ?? 0) * k, (double)(h.Value ?? 0) * k);
                Show();
            }
        }

        w.ValueChanged += (_, _) => Typed();
        h.ValueChanged += (_, _) => Typed();
        swap.Click += (_, _) =>
        {
            points = (points.H, points.W);
            Show();
        };
        Show();

        var (ok, cancel, row) = Buttons("Apply", FluentIcons.Common.Icon.Checkmark);
        ok.Click += (_, _) =>
        {
            if (points.W >= 18 && points.H >= 18)
            {
                result = new PageSizeChoice(points.W, points.H, scale.IsChecked == true);
                window.Close();
            }
        };
        cancel.Click += (_, _) => window.Close();
        var content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Row("Paper", paper),
                Row("Units", unit),
                Row("Width", w),
                Row("Height", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { h, swap } }),
                new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0), Children = { scale, keep } },
                new TextBlock
                {
                    Text = "Scaling makes the page's content, comments and fields larger or smaller to fit the new paper. Keeping them their size centres the new paper on them.",
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontSize = 12, Opacity = 0.75,
                },
            },
        };
        window.Content = Body("Page Size", pages, content, row);
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Asks how much to hide at each edge.</summary>
    public static async Task<CropChoice?> AskCropAsync(Window owner, string pages)
    {
        CropChoice? result = null;
        var window = Frame("Crop Margins");
        var unit = new ComboBox { ItemsSource = Units, SelectedIndex = 0, Width = 130 };
        var top = Number(100);
        var bottom = Number(100);
        var left = Number(100);
        var right = Number(100);
        foreach (var n in new[] { top, bottom, left, right })
        {
            n.Value = 0;
        }

        var (ok, cancel, row) = Buttons("Crop", FluentIcons.Common.Icon.Crop);
        ok.Click += (_, _) =>
        {
            var k = PointsPer(unit.SelectedIndex);
            double P(NumericUpDown n) => (double)(n.Value ?? 0) * k;
            result = new CropChoice(P(left), P(top), P(right), P(bottom));
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        var content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Row("Units", unit),
                Row("Top", top),
                Row("Bottom", bottom),
                Row("Left", left),
                Row("Right", right),
                new TextBlock
                {
                    Text = "Cropping hides the edges of the page as it is shown. What is under them stays in the file, so it is not a way to remove anything private.",
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontSize = 12, Opacity = 0.75,
                },
            },
        };
        window.Content = Body("Crop Margins", pages, content, row);
        await window.ShowDialog(owner);
        return result;
    }
}
