using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace PDFinium.App.Controls;

/// <summary>
/// The button beside a row of swatches that opens the full colour picker. It shows the colour
/// in use; <see cref="Color"/> changes live while the picker is dragged, so the page follows.
/// </summary>
public sealed class ColorButton : Button
{
    public static readonly StyledProperty<Color> ColorProperty =
        AvaloniaProperty.Register<ColorButton, Color>(nameof(Color), Colors.Black, defaultBindingMode: BindingMode.TwoWay);

    /// <summary>If set, the picker shows an eyedropper that closes it and runs this.</summary>
    public static readonly StyledProperty<ICommand?> EyedropperCommandProperty =
        AvaloniaProperty.Register<ColorButton, ICommand?>(nameof(EyedropperCommand));

    public static readonly StyledProperty<object?> EyedropperParameterProperty =
        AvaloniaProperty.Register<ColorButton, object?>(nameof(EyedropperParameter));

    private readonly Border _swatch = new() { Width = 22, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
    private readonly Flyout _flyout = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private ColorChooser? _chooser;
    private PDFinium.Core.UndoStack? _undo;

    public ColorButton()
    {
        Classes.Add("colorButton");
        Padding = new Thickness(4, 2);
        MinHeight = 0;
        VerticalAlignment = VerticalAlignment.Center;
        _swatch.Bind(Border.BorderBrushProperty, _swatch.GetResourceObservable("RibbonLine"));
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children = { _swatch, new FluentIcon { Icon = Icon.ChevronDown, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } },
        };
        ToolTip.SetTip(this, "More colours");
        Avalonia.Automation.AutomationProperties.SetName(this, "More colours");
        _flyout.Opened += (_, _) => _chooser?.FocusSquare();
        _flyout.Closed += (_, _) =>
        {
            // Everything done while the picker was open undoes as one step.
            _undo?.EndGroup();
            _undo = null;
            _chooser?.RememberColor();
            _chooser = null;
            _flyout.Content = null;
        };
        UpdateSwatch();
    }

    public Color Color
    {
        get => GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    public ICommand? EyedropperCommand
    {
        get => GetValue(EyedropperCommandProperty);
        set => SetValue(EyedropperCommandProperty, value);
    }

    public object? EyedropperParameter
    {
        get => GetValue(EyedropperParameterProperty);
        set => SetValue(EyedropperParameterProperty, value);
    }

    /// <summary>Raised whenever the colour changes, from the picker or a binding.</summary>
    public event Action<Color>? ColorChanged;

    /// <summary>The open picker, for checks.</summary>
    internal ColorChooser? Chooser => _chooser;

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnClick()
    {
        base.OnClick();
        Open();
    }

    /// <summary>Opens the picker on the colour in use.</summary>
    public void Open()
    {
        Action? eyedropper = EyedropperCommand is { } command
            ? () =>
            {
                _flyout.Hide();
                if (command.CanExecute(EyedropperParameter))
                {
                    command.Execute(EyedropperParameter);
                }
            }
            : null;
        _undo?.EndGroup();
        _undo = (TopLevel.GetTopLevel(this)?.DataContext as PDFinium.App.ViewModels.MainViewModel)?.Current?.Session.Undo;
        _undo?.BeginGroup("");
        _chooser = new ColorChooser(Color, eyedropper);
        _chooser.ColorChanged += c => Color = c;
        _flyout.Content = _chooser;
        _flyout.ShowAt(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ColorProperty)
        {
            UpdateSwatch();
            ColorChanged?.Invoke(Color);
        }
    }

    private void UpdateSwatch()
    {
        _swatch.Background = new SolidColorBrush(Color);
        ToolTip.SetTip(this, "More colours (" + ColorChooser.Hex(Color) + ")");
    }
}

/// <summary>
/// A Photoshop-style colour picker, after Snipium's: a saturation/brightness square beside a hue
/// strip, a "new over current" preview (click current to go back to it), HSB, RGB and hex fields
/// that take typing and the arrow keys, an eyedropper, and the colours picked recently. It works in
/// HSB so the hue survives dragging through grey and black. Colours are opaque, as PDF colours here are.
/// </summary>
public sealed class ColorChooser : Border
{
    private const double SquareSize = 200;
    private const double StripWidth = 18;
    private const int RecentCount = 12;

    /// <summary>Colours picked this session, newest first, shared by every picker.</summary>
    private static readonly List<Color> Recent = [];

    private readonly Color _original;
    private readonly SaturationSquare _square;
    private readonly HueStrip _hue;
    private readonly Border _newSwatch = new() { Height = 30 };
    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly WrapPanel _recentRow = new() { Orientation = Orientation.Horizontal };
    private bool _updating;
    private double _h, _s, _v;

    /// <summary>Raised on every change, including each step of a drag.</summary>
    public event Action<Color>? ColorChanged;

    public ColorChooser(Color current, Action? eyedropper = null)
    {
        _original = Opaque(current);
        (_h, _s, _v) = ToHsv(_original);
        Width = 380;

        _square = new SaturationSquare(this) { Width = SquareSize, Height = SquareSize, Focusable = true };
        _hue = new HueStrip(this) { Width = StripWidth, Height = SquareSize, Margin = new Thickness(10, 0, 0, 0) };
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        main.Children.Add(_square);
        Grid.SetColumn(_hue, 1);
        main.Children.Add(_hue);
        var right = BuildFields(eyedropper);
        Grid.SetColumn(right, 2);
        main.Children.Add(right);

        Child = new StackPanel
        {
            Spacing = 8,
            Children = { main, Caption("Recent"), _recentRow },
        };
        FillRecent();
        Sync(raise: false);
    }

    public Color Color => FromHsv(_h, _s, _v);

    /// <summary>Remembers the picked colour for the Recent row (called when the picker closes).</summary>
    public void RememberColor()
    {
        var c = Color;
        if (c == _original)
        {
            return;
        }

        Recent.RemoveAll(r => r == c);
        Recent.Insert(0, c);
        if (Recent.Count > RecentCount)
        {
            Recent.RemoveRange(RecentCount, Recent.Count - RecentCount);
        }
    }

    internal void FocusSquare() => _square.Focus();

    /// <summary>For checks: types into one of the fields (H, S, V, R, G, B or Hex) and commits it.</summary>
    internal void TypeInto(string key, string text)
    {
        _fields[key].Text = text;
        Commit(key, text);
    }

    /// <summary>For checks: a point in the square or the hue strip, as fractions of its size.</summary>
    internal void DragSquare(double x, double y) => SetSaturationValue(x, 1 - y);

    internal void DragHue(double y) => SetHue(360 * (1 - y));

    internal void PickCurrent() => SetColor(_original);

    internal int RecentShown => _recentRow.Children.OfType<Button>().Count();

    internal static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color Opaque(Color c) => Color.FromRgb(c.R, c.G, c.B);

    private Control BuildFields(Action? eyedropper)
    {
        // New over current, as in Photoshop: click "current" to go back to it.
        var current = new Border { Height = 30, Background = new SolidColorBrush(_original), Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(current, "The colour before you opened this (" + Hex(_original) + "). Click to go back to it.");
        current.PointerPressed += (_, e) =>
        {
            SetColor(_original);
            e.Handled = true;
        };
        var preview = new Border
        {
            Width = 56,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { _newSwatch, current } },
        };
        preview.Bind(BorderBrushProperty, preview.GetResourceObservable("CardLine"));
        var labels = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Children = { Caption("New"), new Border { Height = 12 }, Caption("Current") },
        };
        var head = new DockPanel();
        if (eyedropper is not null)
        {
            var drop = new Button
            {
                Classes = { "rb" },
                Content = new FluentIcon { Icon = Icon.Eyedropper, FontSize = 16 },
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(drop, "Take a colour from the page: click this, then click the page");
            Avalonia.Automation.AutomationProperties.SetName(drop, "Take a colour from the page");
            drop.Click += (_, _) => eyedropper();
            DockPanel.SetDock(drop, Dock.Right);
            head.Children.Add(drop);
        }

        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { preview, labels } });

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("14,48,14,10,14,48"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            Margin = new Thickness(0, 10, 0, 0),
        };

        void Field(string key, string label, string unit, int row, int col)
        {
            var l = Caption(label);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, row);
            Grid.SetColumn(l, col);
            var box = NumberBox(key);
            ToolTip.SetTip(box, key switch
            {
                "H" => "Hue, 0 to 359 degrees",
                "S" => "Saturation, 0 to 100",
                "V" => "Brightness, 0 to 100",
                "R" => "Red, 0 to 255",
                "G" => "Green, 0 to 255",
                _ => "Blue, 0 to 255",
            });
            Grid.SetRow(box, row);
            Grid.SetColumn(box, col + 1);
            grid.Children.Add(l);
            grid.Children.Add(box);
            if (unit.Length > 0)
            {
                var u = Caption(unit);
                u.VerticalAlignment = VerticalAlignment.Center;
                u.Margin = new Thickness(3, 0, 0, 0);
                Grid.SetRow(u, row);
                Grid.SetColumn(u, col + 2);
                grid.Children.Add(u);
            }
        }

        Field("H", "H", "°", 0, 0);
        Field("S", "S", "%", 1, 0);
        Field("V", "B", "%", 2, 0);
        Field("R", "R", "", 0, 4);
        Field("G", "G", "", 1, 4);
        Field("B", "B", "", 2, 4);

        var hexRow = new Grid { ColumnDefinitions = new ColumnDefinitions("14,*"), Margin = new Thickness(0, 4, 0, 0) };
        var hash = Caption("#");
        hash.VerticalAlignment = VerticalAlignment.Center;
        var hex = Box("Hex", 7);
        ToolTip.SetTip(hex, "Hex, as RRGGBB or RGB");
        Grid.SetColumn(hex, 1);
        hexRow.Children.Add(hash);
        hexRow.Children.Add(hex);

        return new StackPanel { Margin = new Thickness(14, 0, 0, 0), Children = { head, grid, hexRow } };
    }

    private TextBox NumberBox(string key)
    {
        var box = Box(key, 3);
        box.HorizontalContentAlignment = HorizontalAlignment.Right;

        // Arrow keys nudge the value, Shift for steps of ten, as in Photoshop.
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down) || !int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return;
            }

            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            box.Text = (n + (e.Key == Key.Up ? step : -step)).ToString(CultureInfo.InvariantCulture);
            Commit(key, box.Text);
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        return box;
    }

    private TextBox Box(string key, int maxLength)
    {
        var box = new TextBox
        {
            Padding = new Thickness(5, 2),
            MinHeight = 24,
            MinWidth = 0,
            FontSize = 13,
            Margin = new Thickness(0, 2),
            MaxLength = maxLength,
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            Commit(key, box.Text);
            box.SelectAll();
            e.Handled = true;
        };
        box.LostFocus += (_, _) => Commit(key, box.Text);
        box.GotFocus += (_, _) => box.SelectAll();
        _fields[key] = box;
        return box;
    }

    private void Commit(string key, string? text)
    {
        if (_updating)
        {
            return;
        }

        text = (text ?? "").Trim();
        if (key == "Hex")
        {
            var t = text.TrimStart('#');
            if (t.Length == 3)
            {
                t = string.Concat(t.Select(ch => new string(ch, 2)));
            }

            if (t.Length == 6 && uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                SetColor(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
            else
            {
                Sync(raise: false);
            }

            return;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            Sync(raise: false);
            return;
        }

        var c = Color;
        switch (key)
        {
            case "H": _h = ((n % 360) + 360) % 360; break;
            case "S": _s = Math.Clamp(n, 0, 100) / 100.0; break;
            case "V": _v = Math.Clamp(n, 0, 100) / 100.0; break;
            case "R": SetColor(Color.FromRgb((byte)Math.Clamp(n, 0, 255), c.G, c.B)); return;
            case "G": SetColor(Color.FromRgb(c.R, (byte)Math.Clamp(n, 0, 255), c.B)); return;
            case "B": SetColor(Color.FromRgb(c.R, c.G, (byte)Math.Clamp(n, 0, 255))); return;
        }

        Sync(raise: true);
    }

    private void SetColor(Color c)
    {
        var (h, s, v) = ToHsv(c);

        // Keep the hue (and saturation) when the colour has none of its own.
        if (s > 0 && v > 0)
        {
            _h = h;
        }

        if (v > 0)
        {
            _s = s;
        }

        _v = v;
        Sync(raise: true);
    }

    private void SetSaturationValue(double s, double v)
    {
        _s = Math.Clamp(s, 0, 1);
        _v = Math.Clamp(v, 0, 1);
        Sync(raise: true);
    }

    private void SetHue(double h)
    {
        _h = Math.Clamp(h, 0, 360);
        Sync(raise: true);
    }

    private (double H, double S, double V) Hsv => (_h, _s, _v);

    /// <summary>Brings every part of the picker in line with the current colour.</summary>
    private void Sync(bool raise)
    {
        var c = Color;
        _updating = true;
        try
        {
            _newSwatch.Background = new SolidColorBrush(c);
            ToolTip.SetTip(_newSwatch, Hex(c));
            Set("H", Math.Round(_h) % 360);
            Set("S", Math.Round(_s * 100));
            Set("V", Math.Round(_v * 100));
            Set("R", c.R);
            Set("G", c.G);
            Set("B", c.B);
            if (_fields.TryGetValue("Hex", out var hex) && !hex.IsFocused)
            {
                hex.Text = Hex(c)[1..];
            }
        }
        finally
        {
            _updating = false;
        }

        _square.InvalidateVisual();
        _hue.InvalidateVisual();
        if (raise)
        {
            ColorChanged?.Invoke(c);
        }

        void Set(string key, double value)
        {
            if (_fields.TryGetValue(key, out var box) && !box.IsFocused)
            {
                box.Text = value.ToString("0", CultureInfo.InvariantCulture);
            }
        }
    }

    private void FillRecent()
    {
        _recentRow.Children.Clear();
        if (Recent.Count == 0)
        {
            _recentRow.Children.Add(new TextBlock { Text = "Colours you pick appear here.", Classes = { "hint" } });
            return;
        }

        foreach (var c in Recent)
        {
            var b = new Button
            {
                Classes = { "swatch" },
                Margin = new Thickness(0, 0, 6, 6),
                Background = new SolidColorBrush(c),
            };
            ToolTip.SetTip(b, Hex(c));
            Avalonia.Automation.AutomationProperties.SetName(b, Hex(c));
            b.Click += (_, _) => SetColor(c);
            _recentRow.Children.Add(b);
        }
    }

    private static TextBlock Caption(string text) => new() { Text = text, Classes = { "label" }, FontSize = 12, Margin = default };

    internal static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r)
            {
                h = 60 * (((g - b) / d) % 6);
            }
            else if (max == g)
            {
                h = 60 * ((b - r) / d + 2);
            }
            else
            {
                h = 60 * ((r - g) / d + 4);
            }
        }

        if (h < 0)
        {
            h += 360;
        }

        return (h, max == 0 ? 0 : d / max, max);
    }

    internal static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }

    /// <summary>A control that tracks a drag from press to release.</summary>
    private abstract class DragArea : Control
    {
        private bool _dragging;

        protected DragArea() => Cursor = new Cursor(StandardCursorType.Cross);

        protected abstract void Track(Point p);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            _dragging = true;
            e.Pointer.Capture(this);
            Track(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_dragging)
            {
                Track(e.GetPosition(this));
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _dragging = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _dragging = false;
        }

        protected static void Ring(DrawingContext ctx, Point at, double radius)
        {
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), at, radius, radius);
            ctx.DrawEllipse(null, new Pen(Brushes.White, 1.5), at, radius, radius);
        }
    }

    /// <summary>Saturation left to right, brightness bottom to top, at the current hue. Arrow keys nudge it.</summary>
    private sealed class SaturationSquare(ColorChooser owner) : DragArea
    {
        private static readonly IBrush WhiteToClear = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
        };

        private static readonly IBrush ClearToBlack = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1) },
        };

        protected override void Track(Point p) =>
            owner.SetSaturationValue(p.X / Bounds.Width, 1 - p.Y / Bounds.Height);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 0.01;
            var (_, s, v) = owner.Hsv;
            switch (e.Key)
            {
                case Key.Left: owner.SetSaturationValue(s - step, v); break;
                case Key.Right: owner.SetSaturationValue(s + step, v); break;
                case Key.Up: owner.SetSaturationValue(s, v + step); break;
                case Key.Down: owner.SetSaturationValue(s, v - step); break;
                default: return;
            }

            e.Handled = true;
        }

        public override void Render(DrawingContext ctx)
        {
            var (h, s, v) = owner.Hsv;
            var r = new Rect(Bounds.Size);
            using (ctx.PushClip(new RoundedRect(r, 6)))
            {
                ctx.FillRectangle(new SolidColorBrush(FromHsv(h, 1, 1)), r);
                ctx.FillRectangle(WhiteToClear, r);
                ctx.FillRectangle(ClearToBlack, r);
            }

            Ring(ctx, new Point(s * r.Width, (1 - v) * r.Height), 6);
        }
    }

    /// <summary>The hue strip: red at the top and bottom, as in Photoshop.</summary>
    private sealed class HueStrip(ColorChooser owner) : DragArea
    {
        private static readonly IBrush Rainbow = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#FF0000"), 0),
                new GradientStop(Color.Parse("#FF00FF"), 1 / 6.0),
                new GradientStop(Color.Parse("#0000FF"), 2 / 6.0),
                new GradientStop(Color.Parse("#00FFFF"), 3 / 6.0),
                new GradientStop(Color.Parse("#00FF00"), 4 / 6.0),
                new GradientStop(Color.Parse("#FFFF00"), 5 / 6.0),
                new GradientStop(Color.Parse("#FF0000"), 1),
            },
        };

        protected override void Track(Point p) => owner.SetHue(360 * (1 - Math.Clamp(p.Y / Bounds.Height, 0, 1)));

        public override void Render(DrawingContext ctx)
        {
            var r = new Rect(Bounds.Size);
            ctx.DrawRectangle(Rainbow, null, r, 4, 4);
            var y = Math.Clamp((1 - owner.Hsv.H / 360) * r.Height, 0, r.Height);
            var bar = new Rect(-2, y - 3, r.Width + 4, 6);
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), bar, 3, 3);
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), bar, 3, 3);
        }
    }
}
