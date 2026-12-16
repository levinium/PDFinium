using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.App.ViewModels;
using PDFinium.Core.Annotations;

namespace PDFinium.App.Views;

/// <summary>
/// The small panel that opens under what is being linked, as in Word: where it goes (a web
/// address, email or phone number, or a page), how linked words look, and Remove or Done.
/// </summary>
public sealed class LinkPopup
{
    /// <summary>The link colours offered; the first is the default.</summary>
    public static readonly (string Name, uint Rgb)[] Colors =
    [
        ("Link Blue", Comment.LinkBlue), ("Black", 0x000000), ("Dark Red", 0xB71C1C), ("Green", 0x2E7D32), ("Purple", 0x6A1B9A),
    ];

    private readonly TaskCompletionSource<LinkAnswer?> _answer = new();
    private readonly int _pageCount;
    private readonly bool _forText;

    public LinkPopup(LinkAsk ask, int pageCount)
    {
        _pageCount = pageCount;
        _forText = ask.ForText;
        var current = ask.Current;
        Underline = current?.Underline ?? ask.ForText;
        Color = current?.Color ?? Comment.LinkBlue;

        Address = new TextBox
        {
            Text = current?.Target.Uri is { } uri ? Shown(uri) : ask.Suggested ?? "",
            PlaceholderText = "Web address, email or phone number",
            Width = 320,
        };
        Hint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
        ToPage = new CheckBox { Content = "Go to a Page in This Document", IsChecked = current?.Target is { Uri: null, Page: >= 0 } };
        Page = new NumericUpDown
        {
            Minimum = 1, Maximum = Math.Max(1, pageCount), Increment = 1, FormatString = "0", Width = 120,
            Value = Math.Clamp((current?.Target is { Uri: null, Page: >= 0 and var p } ? p : ask.SuggestedPage) + 1, 1, Math.Max(1, pageCount)),
        };
        UnderlineToggle = new ToggleButton { Content = Words(FluentIcons.Common.Icon.TextUnderline, "Underline"), IsChecked = Underline };
        Done = new Button { Content = Words(FluentIcons.Common.Icon.Checkmark, "Done"), IsDefault = true, Classes = { "accent" }, MinWidth = 90 };
        Remove = new Button { Content = Words(FluentIcons.Common.Icon.LinkDismiss, "Remove Link"), IsVisible = ask.CanRemove };

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var swatchButtons = new List<(Button Button, uint Rgb)>();
        void MarkSwatches()
        {
            foreach (var (b, rgb) in swatchButtons)
            {
                b.BorderBrush = rgb == Color ? Brushes.DodgerBlue : Brushes.Gray;
                b.BorderThickness = new Thickness(rgb == Color ? 3 : 1);
            }
        }

        foreach (var (name, rgb) in Colors)
        {
            var b = new Button { Width = 22, Height = 22, Padding = default, Background = new SolidColorBrush(ToColor(rgb)), Tag = name };
            b.Click += (_, _) =>
            {
                Color = rgb;
                Underline = true;
                UnderlineToggle.IsChecked = true;
                MarkSwatches();
            };
            swatchButtons.Add((b, rgb));
            swatches.Children.Add(b);
        }

        var more = new ColorPicker { Color = ToColor(Color), VerticalAlignment = VerticalAlignment.Center };
        more.ColorChanged += (_, e) =>
        {
            Color = ((uint)e.NewColor.R << 16) | ((uint)e.NewColor.G << 8) | e.NewColor.B;
            MarkSwatches();
        };
        swatches.Children.Add(more);
        MarkSwatches();
        UnderlineToggle.IsCheckedChanged += (_, _) => Underline = UnderlineToggle.IsChecked == true;

        var look = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, IsVisible = ask.ForText,
            Children = { new TextBlock { Text = "Look", VerticalAlignment = VerticalAlignment.Center, Width = 40 }, UnderlineToggle, swatches },
        };

        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(Remove, Dock.Left);
        DockPanel.SetDock(Done, Dock.Right);
        buttons.Children.Add(Remove);
        buttons.Children.Add(Done);

        var pageRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { ToPage, Page } };
        Panel = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = current == null ? "Link To" : "Edit Link", FontWeight = FontWeight.SemiBold },
                    Address, Hint, pageRow, look, buttons,
                },
            },
        };

        // The theme's flyout colours, so it reads in dark mode as in light.
        Panel.Bind(Border.BackgroundProperty, Panel.GetResourceObservable("FlyoutPresenterBackground"));
        Panel.Bind(Border.BorderBrushProperty, Panel.GetResourceObservable("FlyoutBorderThemeBrush"));

        Address.TextChanged += (_, _) =>
        {
            if ((Address.Text ?? "").Trim().Length > 0)
            {
                ToPage.IsChecked = false;
            }

            Refresh();
        };
        ToPage.IsCheckedChanged += (_, _) => Refresh();
        Page.ValueChanged += (_, _) => Refresh();
        Done.Click += (_, _) => Finish();
        Remove.Click += (_, _) => _answer.TrySetResult(new LinkAnswer(null, Remove: true));
        Panel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _answer.TrySetResult(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Done.IsEnabled)
            {
                Finish();
                e.Handled = true;
            }
        };
        Refresh();
    }

    public Border Panel { get; }

    public TextBox Address { get; }

    public TextBlock Hint { get; }

    public CheckBox ToPage { get; }

    public NumericUpDown Page { get; }

    public ToggleButton UnderlineToggle { get; }

    public Button Done { get; }

    public Button Remove { get; }

    public bool Underline { get; private set; }

    public uint Color { get; private set; }

    /// <summary>The answer: a choice, Remove, or null when closed without one.</summary>
    public Task<LinkAnswer?> Answer => _answer.Task;

    /// <summary>Closed some other way (a click elsewhere): no change.</summary>
    public void Cancel() => _answer.TrySetResult(null);

    /// <summary>Where it goes, as typed so far; null when it doesn't say yet.</summary>
    public LinkTarget? Target()
    {
        if (ToPage.IsChecked == true)
        {
            return LinkTarget.ToPage((int)(Page.Value ?? 1) - 1);
        }

        return Parse(Address.Text) is { } uri ? LinkTarget.ToWeb(uri) : null;
    }

    private void Finish()
    {
        if (Target() is { } target)
        {
            _answer.TrySetResult(new LinkAnswer(new LinkChoice(target, _forText && Underline, Color), Remove: false));
        }
    }

    private void Refresh()
    {
        Page.IsEnabled = ToPage.IsChecked == true;
        var typed = (Address.Text ?? "").Trim();
        var target = Target();
        Done.IsEnabled = target != null;
        Hint.Foreground = target == null && typed.Length > 0 && ToPage.IsChecked != true ? Brushes.Firebrick : Brushes.Gray;
        Hint.Text = target switch
        {
            { Uri: { } uri } when uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) => "Writes an email to " + Uri.UnescapeDataString(uri[7..]) + ".",
            { Uri: { } uri } when uri.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) => "Calls " + Uri.UnescapeDataString(uri[4..]) + ".",
            { Uri: { } uri } => "Opens " + uri + " in the browser.",
            { Page: >= 0 and var p } => $"Goes to page {p + 1} of {_pageCount}.",
            _ when typed.Length > 0 => "That isn't a web address, email or phone number.",
            _ => "Type where the link goes, or pick a page.",
        };
    }

    /// <summary>
    /// What a person types, as a link: a web address (https:// added), an email address, or a
    /// phone number (seven digits or more). Null when it is none of these.
    /// </summary>
    public static string? Parse(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var digits = text.Count(char.IsDigit);
        if (digits >= 7 && text.All(ch => char.IsDigit(ch) || ch is ' ' or '-' or '.' or '(' or ')' or '+'))
        {
            return "tel:" + (text.StartsWith('+') ? "+" : "") + new string([.. text.Where(char.IsDigit)]);
        }

        return LinkDialog.WebAddress(text);
    }

    /// <summary>A link's address as a person would type it.</summary>
    private static string Shown(string uri) =>
        uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(uri[7..])
        : uri.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(uri[4..])
        : uri;

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };

    private static Color ToColor(uint rgb) => Avalonia.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
