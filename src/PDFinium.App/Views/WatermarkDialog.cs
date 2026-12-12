using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core;
using PDFinium.Core.Annotations;

namespace PDFinium.App.Views;

/// <summary>What the Watermark question returns: the watermark, and whether every page gets it.</summary>
public sealed record WatermarkChoice(Watermark Spec, bool AllPages);

/// <summary>What the Background question returns.</summary>
public sealed record BackgroundChoice(PageBackground Spec, bool AllPages);

/// <summary>A picture chosen in a dialog, with its file's name to show.</summary>
public sealed record ChosenPicture(ImageData Image, string Name);

/// <summary>Watermarks (words or a picture across the page) and backgrounds (a colour or picture under it).</summary>
public static class WatermarkDialog
{
    private static readonly (string Name, uint Rgb)[] TextColors =
        [("Red", 0xC00000), ("Grey", 0x808080), ("Black", 0x000000), ("Blue", 0x1565C0), ("Green", 0x2E7D32)];

    private static readonly (string Name, uint Rgb)[] BackgroundColors =
        [("Cream", 0xFFF6D5), ("Light Grey", 0xEEEEEE), ("Light Blue", 0xE3F2FD), ("Light Green", 0xE8F5E9), ("Pink", 0xFCE4EC)];

    public static async Task<WatermarkChoice?> AskWatermarkAsync(Window owner, Watermark start, int pageCount, int pickedCount, Func<Task<ChosenPicture?>> pickPicture)
    {
        WatermarkChoice? result = null;
        var window = Frame("Watermark");
        var words = new RadioButton { Content = "Words", GroupName = "kind", IsChecked = start.Picture == null };
        var usePicture = new RadioButton { Content = "Picture", GroupName = "kind", IsChecked = start.Picture != null };
        var text = new TextBox { Text = start.Text, Width = 300, PlaceholderText = "CONFIDENTIAL" };
        var size = Number((decimal)start.Style.Size, 8, 300, 4, "0");
        var bold = new CheckBox { Content = "Bold", IsChecked = start.Style.Bold };
        var color = start.Style.Color;
        var colors = Swatches(TextColors, () => color, c => color = c);
        ImageData? picture = start.Picture;
        var pictureName = new TextBlock { Text = picture == null ? "No picture chosen" : "The picture used last time", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        var choose = new Button { Content = Words(FluentIcons.Common.Icon.Image, "Choose Picture") };
        var scale = Number((decimal)(start.PictureScale * 100), 5, 100, 5, "0");
        var angle = Number((decimal)start.Angle, -180, 180, 15, "0");
        var opacity = Number((decimal)(start.Opacity * 100), 5, 100, 5, "0");
        var front = new RadioButton { Content = "In Front of the Content", GroupName = "layer", IsChecked = !start.Behind };
        var behind = new RadioButton { Content = "Behind the Content", GroupName = "layer", IsChecked = start.Behind };
        var (allPages, picked) = PageChoice(pageCount, pickedCount);
        var (ok, cancel) = Buttons();

        var wordsPanel = new StackPanel { Spacing = 8, Children = { Row("Words", text), Row("Font Size", size), Row("", bold), Row("Colour", colors) } };
        var picturePanel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Row("Picture", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { choose, pictureName } }),
                Row("Width (% of page)", scale),
            },
        };

        Watermark Spec() => start with
        {
            Text = text.Text ?? "",
            Picture = usePicture.IsChecked == true ? picture : null,
            Style = start.Style with { Size = (double)(size.Value ?? 72), Bold = bold.IsChecked == true, Color = color },
            PictureScale = (double)(scale.Value ?? 50) / 100,
            Angle = (double)(angle.Value ?? 45),
            Opacity = (double)(opacity.Value ?? 30) / 100,
            Behind = behind.IsChecked == true,
        };

        void Refresh()
        {
            wordsPanel.IsVisible = words.IsChecked == true;
            picturePanel.IsVisible = usePicture.IsChecked == true;
            ok.IsEnabled = usePicture.IsChecked == true ? picture != null : !string.IsNullOrWhiteSpace(text.Text);
        }

        choose.Click += async (_, _) =>
        {
            if (await pickPicture() is { } chosen)
            {
                picture = chosen.Image;
                pictureName.Text = chosen.Name;
                Refresh();
            }
        };
        words.IsCheckedChanged += (_, _) => Refresh();
        text.TextChanged += (_, _) => Refresh();
        Refresh();

        ok.Click += (_, _) =>
        {
            result = new WatermarkChoice(Spec(), picked.IsChecked != true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        window.Content = Layout("Watermark",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { words, usePicture } },
            wordsPanel,
            picturePanel,
            Head("Look"),
            Row("Angle (degrees)", angle),
            Row("Opacity (%)", opacity),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { front, behind } },
            Head("Pages"),
            OnlyAllPages(pageCount, pickedCount),
            allPages,
            picked,
            Hint("The watermark is drawn on the page itself and saved with it. Remove, in the Stamp group of the Pages tab, takes it off again. Behind the content, it can't be seen through pages that are one big picture, such as scans."),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<BackgroundChoice?> AskBackgroundAsync(Window owner, PageBackground start, int pageCount, int pickedCount, Func<Task<ChosenPicture?>> pickPicture)
    {
        BackgroundChoice? result = null;
        var window = Frame("Background");
        var useColor = new RadioButton { Content = "Colour", GroupName = "kind", IsChecked = start.Picture == null };
        var usePicture = new RadioButton { Content = "Picture", GroupName = "kind", IsChecked = start.Picture != null };
        var color = start.Color;
        var colors = Swatches(BackgroundColors, () => color, c => color = c);
        ImageData? picture = start.Picture;
        var pictureName = new TextBlock { Text = picture == null ? "No picture chosen" : "The picture used last time", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        var choose = new Button { Content = Words(FluentIcons.Common.Icon.Image, "Choose Picture") };
        var opacity = Number((decimal)(start.Opacity * 100), 5, 100, 5, "0");
        var (allPages, picked) = PageChoice(pageCount, pickedCount);
        var (ok, cancel) = Buttons();
        var colorRow = Row("Colour", colors);
        var pictureRow = Row("Picture", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { choose, pictureName } });

        void Refresh()
        {
            colorRow.IsVisible = useColor.IsChecked == true;
            pictureRow.IsVisible = usePicture.IsChecked == true;
            ok.IsEnabled = useColor.IsChecked == true || picture != null;
        }

        choose.Click += async (_, _) =>
        {
            if (await pickPicture() is { } chosen)
            {
                picture = chosen.Image;
                pictureName.Text = chosen.Name;
                Refresh();
            }
        };
        useColor.IsCheckedChanged += (_, _) => Refresh();
        Refresh();

        ok.Click += (_, _) =>
        {
            var spec = start with { Color = color, Picture = usePicture.IsChecked == true ? picture : null, Opacity = (double)(opacity.Value ?? 100) / 100 };
            result = new BackgroundChoice(spec, picked.IsChecked != true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        window.Content = Layout("Background",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { useColor, usePicture } },
            colorRow,
            pictureRow,
            Row("Opacity (%)", opacity),
            Head("Pages"),
            OnlyAllPages(pageCount, pickedCount),
            allPages,
            picked,
            Hint("The background goes under everything on the page. A picture is fitted to the page. Pages that are one big picture, such as scans, hide it."),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>A row of colour buttons, the picked one outlined, and a picker for any other colour.</summary>
    private static Control Swatches((string Name, uint Rgb)[] presets, Func<uint> get, Action<uint> set)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var buttons = new List<(Button Button, uint Rgb)>();
        var more = new ColorPicker { Color = ToColor(get()), VerticalAlignment = VerticalAlignment.Center };

        void Mark()
        {
            foreach (var (b, rgb) in buttons)
            {
                b.BorderBrush = rgb == get() ? Brushes.DodgerBlue : Brushes.Gray;
                b.BorderThickness = new Thickness(rgb == get() ? 3 : 1);
            }
        }

        foreach (var (name, rgb) in presets)
        {
            var b = new Button { Width = 26, Height = 26, Padding = default, Background = new SolidColorBrush(ToColor(rgb)) };
            ToolTip.SetTip(b, name);
            b.Click += (_, _) =>
            {
                set(rgb);
                more.Color = ToColor(rgb);
                Mark();
            };
            buttons.Add((b, rgb));
            row.Children.Add(b);
        }

        more.ColorChanged += (_, e) =>
        {
            set(((uint)e.NewColor.R << 16) | ((uint)e.NewColor.G << 8) | e.NewColor.B);
            Mark();
        };
        ToolTip.SetTip(more, "More colours");
        row.Children.Add(more);
        Mark();
        return row;
    }

    private static Color ToColor(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Window Frame(string title) => new()
    {
        Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
        ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static Control Layout(string title, params Control[] rows)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Spacing = 10, MinWidth = 460 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.AddRange(rows);
        return panel;
    }

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };

    private static NumericUpDown Number(decimal value, decimal min, decimal max, decimal step, string format) => new()
    {
        Value = Math.Clamp(value, min, max), Minimum = min, Maximum = max, Increment = step, FormatString = format, Width = 130, HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>With no pages picked there is nothing to choose: a line of text, not a lone radio button.</summary>
    internal static TextBlock OnlyAllPages(int pageCount, int pickedCount) =>
        new() { Text = pageCount == 1 ? "Goes on the page." : $"Goes on all {pageCount} pages.", IsVisible = pickedCount <= 1 };

    private static (RadioButton All, RadioButton Picked) PageChoice(int pageCount, int pickedCount) => (
        new RadioButton { Content = $"All {pageCount} pages", GroupName = "pages", IsChecked = true, IsVisible = pickedCount > 1 },
        new RadioButton { Content = $"The {pickedCount} picked pages", GroupName = "pages", IsVisible = pickedCount > 1 });

    private static (Button Ok, Button Cancel) Buttons() => (
        new Button { Content = Words(FluentIcons.Common.Icon.Add, "Add"), MinWidth = 90, IsDefault = true, Classes = { "accent" } },
        new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true });

    private static Control ButtonRow(Button ok, Button cancel) =>
        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };

    private static TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, FontSize = 12, Opacity = 0.75 };

    private static Control Row(string label, Control field) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 10,
        Children = { new TextBlock { Text = label, Width = 140, VerticalAlignment = VerticalAlignment.Center }, field },
    };
}
