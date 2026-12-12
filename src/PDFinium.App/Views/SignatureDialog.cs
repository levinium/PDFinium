using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Avalonia;
using PDFinium.Core.Annotations;
using PDFinium.Core.Signatures;
using Icon = FluentIcons.Common.Icon;

namespace PDFinium.App.Views;

/// <summary>The signature to place, and whether to keep it on this computer.</summary>
public sealed record SignatureChoice(ImageData Image, bool Keep);

/// <summary>A pad to sign on with the mouse, a pen or a finger.</summary>
public sealed class InkPad : Control
{
    private readonly List<List<InkPoint>> _strokes = [];
    private List<InkPoint>? _stroke;

    public InkPad()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public IReadOnlyList<IReadOnlyList<InkPoint>> Strokes => _strokes;

    public IBrush Ink { get; set; } = Brushes.Black;

    /// <summary>After a stroke ends or the pad is cleared.</summary>
    public event EventHandler? Changed;

    public void Clear()
    {
        _strokes.Clear();
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds a stroke as if drawn (for checks).</summary>
    public void AddStroke(IEnumerable<InkPoint> points)
    {
        _strokes.Add([.. points]);
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        _stroke = [new InkPoint(p.X, p.Y)];
        _strokes.Add(_stroke);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_stroke == null)
        {
            return;
        }

        foreach (var point in e.GetIntermediatePoints(this))
        {
            var p = point.Position;
            if (Math.Abs(p.X - _stroke[^1].X) + Math.Abs(p.Y - _stroke[^1].Y) >= 1)
            {
                _stroke.Add(new InkPoint(Math.Clamp(p.X, 0, Bounds.Width), Math.Clamp(p.Y, 0, Bounds.Height)));
            }
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_stroke != null)
        {
            _stroke = null;
            e.Pointer.Capture(null);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        var line = new Pen(new SolidColorBrush(Color.FromRgb(200, 200, 200)), 1, DashStyle.Dash);
        context.DrawLine(line, new Point(24, Bounds.Height * 0.72), new Point(Bounds.Width - 24, Bounds.Height * 0.72));
        var pen = new Pen(Ink, 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var stroke in _strokes)
        {
            if (stroke.Count == 1)
            {
                context.DrawEllipse(Ink, null, new Point(stroke[0].X, stroke[0].Y), 1.25, 1.25);
                continue;
            }

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(stroke[0].X, stroke[0].Y), false);
                for (var i = 1; i < stroke.Count; i++)
                {
                    g.LineTo(new Point(stroke[i].X, stroke[i].Y));
                }

                g.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);
        }
    }
}

/// <summary>Sign: a kept signature, or a new one typed, drawn or taken from a picture.</summary>
public static class SignatureDialog
{
    public static async Task<SignatureChoice?> AskAsync(Window owner, SignatureStore store, Func<Task<string?>> pickPicture)
    {
        SignatureChoice? result = null;
        var window = new Window
        {
            Title = "Sign", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        // Ink colour, shared by typed and drawn signatures.
        var black = new RadioButton { Content = "Black", GroupName = "ink", IsChecked = true };
        var blue = new RadioButton { Content = "Blue", GroupName = "ink" };
        uint Ink() => blue.IsChecked == true ? SignatureArt.Blue : SignatureArt.Black;
        IBrush InkBrush() => new SolidColorBrush(Color.FromUInt32(0xFF000000 | Ink()));

        // Type.
        var name = new TextBox { PlaceholderText = "Your name", Width = 476, HorizontalAlignment = HorizontalAlignment.Left };
        var fonts = new ListBox { Height = 196, Width = 476, HorizontalAlignment = HorizontalAlignment.Left };
        var fontNames = SignatureArt.Fonts();
        var typedImages = new ImageData?[fontNames.Count];

        // Draw.
        var pad = new InkPad { Width = 476, Height = 170, HorizontalAlignment = HorizontalAlignment.Left };
        var clear = new Button { Content = Words(Icon.Eraser, "Clear") };
        clear.Click += (_, _) => pad.Clear();

        // Picture.
        ImageData? picture = null;
        byte[]? pictureFile = null;
        var paper = new CheckBox { Content = "Take Away the Paper", IsChecked = true };
        var preview = new Image { Height = 120, MaxWidth = 476, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        var choose = new Button { Content = Words(Icon.Image, "Choose Picture") };
        var pictureProblem = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        var tabs = new TabControl
        {
            Padding = new Thickness(0),
            Items =
            {
                new TabItem
                {
                    Header = "Type", FontSize = 15,
                    Content = Stack(8, name, fonts),
                },
                new TabItem
                {
                    Header = "Draw", FontSize = 15,
                    Content = Stack(8,
                        Hint("Sign in the box with the mouse, a pen or a finger."),
                        new Border { BorderBrush = Brushes.Silver, BorderThickness = new Thickness(1), Child = pad, HorizontalAlignment = HorizontalAlignment.Left },
                        clear),
                },
                new TabItem
                {
                    Header = "Picture", FontSize = 15,
                    Content = Stack(8,
                        Hint("A photo or scan of your signature on plain paper."),
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { choose, paper } },
                        pictureProblem,
                        preview),
                },
            },
        };

        var keep = new CheckBox { Content = "Keep It on This Computer for Next Time", IsChecked = true };
        var (ok, cancel) = (
            new Button { Content = Words(Icon.Signature, "Place"), MinWidth = 90, IsDefault = true, Classes = { "accent" } },
            new Button { Content = Words(Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true });

        ImageData? Chosen() => tabs.SelectedIndex switch
        {
            0 => fonts.SelectedIndex >= 0 ? SignatureArt.Typed(name.Text ?? "", fontNames[fonts.SelectedIndex], Ink()) : null,
            1 => SignatureArt.Drawn(pad.Strokes, Ink()),
            _ => picture,
        };

        void Refresh() => ok.IsEnabled = tabs.SelectedIndex switch
        {
            0 => fonts.SelectedIndex >= 0 && !string.IsNullOrWhiteSpace(name.Text),
            1 => pad.Strokes.Count > 0,
            _ => picture != null,
        };

        void Retype()
        {
            var selected = Math.Max(0, fonts.SelectedIndex);
            var items = new List<Control>();
            // Before a name is typed, each style shows its own name written in it.
            var words = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text;
            for (var i = 0; i < fontNames.Count; i++)
            {
                typedImages[i] = SignatureArt.Typed(words ?? fontNames[i], fontNames[i], Ink());
                items.Add(typedImages[i] is { } image
                    ? new Image { Source = Controls.PageCanvas.BitmapOf(image), Height = 40, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 2) }
                    : new TextBlock { Text = fontNames[i], Opacity = 0.6, Margin = new Thickness(4, 10) });
            }

            fonts.ItemsSource = items;
            fonts.SelectedIndex = selected;
            Refresh();
        }

        var retype = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        retype.Tick += (_, _) =>
        {
            retype.Stop();
            Retype();
        };
        name.TextChanged += (_, _) =>
        {
            Refresh();
            retype.Stop();
            retype.Start();
        };

        void Repicture()
        {
            if (pictureFile == null)
            {
                return;
            }

            try
            {
                picture = SignatureArt.FromPicture(pictureFile, paper.IsChecked == true);
                preview.Source = Controls.PageCanvas.BitmapOf(picture);
                pictureProblem.IsVisible = false;
            }
            catch (InvalidDataException e)
            {
                (picture, preview.Source) = (null, null);
                (pictureProblem.Text, pictureProblem.IsVisible) = (e.Message, true);
            }

            Refresh();
        }

        choose.Click += async (_, _) =>
        {
            if (await pickPicture() is { } path)
            {
                try
                {
                    pictureFile = await File.ReadAllBytesAsync(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    (pictureProblem.Text, pictureProblem.IsVisible) = (e.Message, true);
                    return;
                }

                Repicture();
            }
        };
        paper.IsCheckedChanged += (_, _) => Repicture();
        void Reink()
        {
            pad.Ink = InkBrush();
            pad.InvalidateVisual();
            Retype();
        }

        blue.IsCheckedChanged += (_, _) => Reink();
        pad.Changed += (_, _) => Refresh();
        fonts.SelectionChanged += (_, _) => Refresh();
        tabs.SelectionChanged += (_, _) => Refresh();

        ok.Click += (_, _) =>
        {
            if (Chosen() is { } image)
            {
                result = new SignatureChoice(image, keep.IsChecked == true);
                window.Close();
            }
        };
        cancel.Click += (_, _) => window.Close();

        // Kept signatures: click one to place it; the cross forgets it.
        var savedPanel = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = 480 };
        var savedSection = Stack(6, Head("Your Signatures"), Hint("Click one to place it, or make a new one below."), new ScrollViewer { Content = savedPanel, MaxHeight = 170, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        void Resaved()
        {
            savedPanel.Children.Clear();
            foreach (var saved in store.List())
            {
                var use = new Button
                {
                    Content = new Image { Source = Controls.PageCanvas.BitmapOf(saved.Image), Height = 44, MaxWidth = 180, Stretch = Stretch.Uniform },
                    Background = Brushes.White, Padding = new Thickness(8, 4), Margin = new Thickness(0, 0, 0, 6),
                };
                use.Click += (_, _) =>
                {
                    result = new SignatureChoice(saved.Image, false);
                    window.Close();
                };
                var forget = new Button { Content = new FluentIcon { Icon = Icon.Dismiss, FontSize = 12 }, Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 0, 10, 0) };
                ToolTip.SetTip(forget, "Forget this signature");
                forget.Click += (_, _) =>
                {
                    try
                    {
                        store.Delete(saved);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // It stays listed; nothing else to do.
                    }

                    Resaved();
                };
                savedPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { use, forget } });
            }

            savedSection.IsVisible = savedPanel.Children.Count > 0;
        }

        Resaved();
        Retype();
        if (fontNames.Count > 0)
        {
            fonts.SelectedIndex = 0;
        }

        var panel = Stack(10,
            new TextBlock { Text = "Sign", FontSize = 17, FontWeight = FontWeight.SemiBold },
            savedSection,
            Head("New Signature"),
            tabs,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new TextBlock { Text = "Ink", VerticalAlignment = VerticalAlignment.Center }, black, blue } },
            keep,
            Hint("Kept signatures stay on this computer only. The signature goes on the page as a picture you can move and resize; it is not a digital (certificate) signature."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        panel.Margin = new Thickness(22, 18, 22, 18);
        panel.Width = 520;
        window.Content = panel;
        window.Opened += (_, _) => name.Focus();
        await window.ShowDialog(owner);
        retype.Stop();
        return result;
    }

    private static StackPanel Stack(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.AddRange(children);
        return panel;
    }

    private static TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };

    private static object Words(Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };
}
