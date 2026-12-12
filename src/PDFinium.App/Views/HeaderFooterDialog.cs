using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;

namespace PDFinium.App.Views;

/// <summary>What the Header and Footer question returns: the words, and whether every page gets them.</summary>
public sealed record HeaderFooterChoice(HeaderFooter Spec, bool AllPages);

/// <summary>Header, footer, page numbers and Bates numbers: six places for words, filled in per page.</summary>
public static class HeaderFooterDialog
{
    public static async Task<HeaderFooterChoice?> AskAsync(Window owner, HeaderFooter start, int pageCount, int pickedCount, bool bates)
    {
        HeaderFooterChoice? result = null;
        var window = new Window
        {
            Title = bates ? "Bates Numbers" : "Header & Footer", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        TextBox Slot(string text) => new() { Text = text, Width = 190 };
        var slots = new[]
        {
            Slot(start.TopLeft), Slot(start.TopCenter), Slot(start.TopRight),
            Slot(start.BottomLeft), Slot(start.BottomCenter), Slot(start.BottomRight),
        };
        var focused = slots[4];
        foreach (var box in slots)
        {
            box.GotFocus += (_, _) => focused = box;
        }

        static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
        {
            Classes = { "iconText" },
            Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
        };

        Button Token(string label, string token, FluentIcons.Common.Icon icon)
        {
            var b = new Button { Content = Words(icon, label) };
            b.Click += (_, _) =>
            {
                var at = Math.Clamp(focused.CaretIndex, 0, (focused.Text ?? "").Length);
                focused.Text = (focused.Text ?? "").Insert(at, token);
                focused.CaretIndex = at + token.Length;
                focused.Focus();
            };
            return b;
        }

        NumericUpDown Number(decimal value, decimal min, decimal max, decimal step, string format) => new()
        {
            Value = value, Minimum = min, Maximum = max, Increment = step, FormatString = format, Width = 130, HorizontalAlignment = HorizontalAlignment.Left,
        };

        var size = Number((decimal)start.Style.Size, 4, 72, 1, "0.#");
        var margin = Number((decimal)(start.Margin / 72), 0, 3, 0.125m, "0.###");
        var firstNumber = Number(start.FirstNumber, 0, 100000, 1, "0");
        var prefix = new TextBox { Text = start.BatesPrefix, Width = 130, PlaceholderText = "ACME-" };
        var suffix = new TextBox { Text = start.BatesSuffix, Width = 130 };
        var batesStart = Number(start.BatesStart, 0, 999999999999, 1, "0");
        var digits = Number(start.BatesDigits, 1, 12, 1, "0");
        var allPages = new RadioButton { Content = $"All {pageCount} pages", GroupName = "pages", IsChecked = true, IsVisible = pickedCount > 1 };
        var picked = new RadioButton { Content = $"The {pickedCount} picked pages", GroupName = "pages", IsVisible = pickedCount > 1 };
        var preview = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
        var (ok, cancel) = (
            new Button { Content = Words(FluentIcons.Common.Icon.Add, "Add"), MinWidth = 90, IsDefault = true, Classes = { "accent" } },
            new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true });

        HeaderFooter Spec() => start with
        {
            TopLeft = slots[0].Text ?? "", TopCenter = slots[1].Text ?? "", TopRight = slots[2].Text ?? "",
            BottomLeft = slots[3].Text ?? "", BottomCenter = slots[4].Text ?? "", BottomRight = slots[5].Text ?? "",
            Style = new TextStyle(FieldFont.Helvetica, (double)(size.Value ?? 10), false, false, 0),
            Margin = (double)(margin.Value ?? 0.5m) * 72,
            FirstNumber = (int)(firstNumber.Value ?? 1),
            BatesPrefix = prefix.Text ?? "", BatesSuffix = suffix.Text ?? "",
            BatesStart = (long)(batesStart.Value ?? 1), BatesDigits = (int)(digits.Value ?? 6),
        };

        void Refresh()
        {
            var spec = Spec();
            ok.IsEnabled = !spec.IsEmpty;
            var count = picked.IsChecked == true ? pickedCount : pageCount;
            var shown = new[] { spec.TopLeft, spec.TopCenter, spec.TopRight, spec.BottomLeft, spec.BottomCenter, spec.BottomRight }
                .Select(s => spec.Fill(s, 0, pageCount, DateTime.Now).Trim()).Where(s => s.Length > 0).ToList();
            preview.Text = shown.Count == 0
                ? "Type words in any of the six places. They go on the page itself, as text."
                : $"First page: {string.Join("  ·  ", shown)}" + (spec.UsesBates && count > 1 ? $"   (last Bates number {spec.Bates(count - 1)})" : "");
        }

        foreach (var box in slots.Concat([prefix, suffix]))
        {
            box.TextChanged += (_, _) => Refresh();
        }

        foreach (var n in new[] { firstNumber, batesStart, digits })
        {
            n.ValueChanged += (_, _) => Refresh();
        }

        picked.IsCheckedChanged += (_, _) => Refresh();
        Refresh();

        ok.Click += (_, _) =>
        {
            result = new HeaderFooterChoice(Spec(), picked.IsChecked != true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        Control Row(string label, Control field) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = label, Width = 140, VerticalAlignment = VerticalAlignment.Center }, field } };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 8, RowSpacing = 6 };
        void Put(Control c, int row, int col)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, col);
            grid.Children.Add(c);
        }

        Put(new TextBlock { Text = "Left", Opacity = 0.75 }, 0, 1);
        Put(new TextBlock { Text = "Centre", Opacity = 0.75 }, 0, 2);
        Put(new TextBlock { Text = "Right", Opacity = 0.75 }, 0, 3);
        Put(Label("Header"), 1, 0);
        Put(Label("Footer"), 2, 0);
        for (var i = 0; i < 6; i++)
        {
            Put(slots[i], 1 + i / 3, 1 + i % 3);
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(22, 18, 22, 18), Spacing = 10,
            Children =
            {
                new TextBlock { Text = bates ? "Bates Numbers" : "Header & Footer", FontSize = 17, FontWeight = FontWeight.SemiBold },
                grid,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Insert", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 },
                        Token("Page Number", "{page}", FluentIcons.Common.Icon.NumberSymbol),
                        Token("Page Count", "{pages}", FluentIcons.Common.Icon.DocumentCopy),
                        Token("Date", "{date}", FluentIcons.Common.Icon.Calendar),
                        Token("Bates Number", "{bates}", FluentIcons.Common.Icon.Tag),
                    },
                },
                preview,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 30,
                    Children =
                    {
                        new StackPanel
                        {
                            Spacing = 8,
                            Children =
                            {
                                Head("Look"),
                                Row("Font Size", size),
                                Row("From the Edge (in)", margin),
                                Row("First Page Number", firstNumber),
                                Head("Pages"),
                                WatermarkDialog.OnlyAllPages(pageCount, pickedCount),
                                allPages,
                                picked,
                            },
                        },
                        new StackPanel
                        {
                            Spacing = 8,
                            Children =
                            {
                                Head("Bates Number"),
                                Row("Prefix", prefix),
                                Row("Start At", batesStart),
                                Row("Digits", digits),
                                Row("Suffix", suffix),
                            },
                        },
                    },
                },
                new TextBlock
                {
                    Text = "The words become text on the page, which Edit Content can change or delete one by one. Pages turned on their side are left out.",
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 640, FontSize = 12, Opacity = 0.75,
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
            },
        };
        await window.ShowDialog(owner);
        return result;
    }
}
