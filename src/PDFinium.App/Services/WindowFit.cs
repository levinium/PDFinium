using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;

namespace PDFinium.App.Services;

/// <summary>
/// Keeps windows inside the screen, clear of the taskbar. A window bigger than the screen (1280 by
/// 860 on a 1080p screen at 150%, which has 1280 by 720 units) opens centred with its title bar above
/// the top edge, where it can be neither moved nor resized.
/// </summary>
internal static class WindowFit
{
    // The title bar and borders, in window units, until the window is open and its frame is known.
    private static readonly Size GuessedFrame = new(16, 40);

    // The smallest size each window asked for, so a small screen lowers it only while it has to.
    private static readonly ConditionalWeakTable<Window, object> SmallestSizes = [];

    private static bool _started;

    /// <summary>Fits every window as it opens, and again when it is restored or its screen changes.</summary>
    public static void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        Window.WindowOpenedEvent.AddClassHandler(typeof(Window), (sender, _) =>
        {
            if (sender is Window window)
            {
                Watch(window);
            }
        }, RoutingStrategies.Direct);
    }

    /// <summary>Shrinks a window that isn't open yet, so it opens at a size that fits rather than jumping to it.</summary>
    public static void BeforeOpen(Window window)
    {
        if (ScreenOf(window) is { } screen)
        {
            Shrink(window, screen.WorkingArea, window.DesktopScaling, GuessedFrame);
        }
    }

    /// <summary>
    /// Where a window's frame goes to be inside an area, both in screen pixels: no bigger than the
    /// area, and moved no further than it has to be.
    /// </summary>
    public static PixelRect Inside(PixelRect frame, PixelRect area)
    {
        var width = Math.Min(frame.Width, area.Width);
        var height = Math.Min(frame.Height, area.Height);
        return new PixelRect(
            Math.Clamp(frame.X, area.X, area.Right - width),
            Math.Clamp(frame.Y, area.Y, area.Bottom - height),
            width,
            height);
    }

    /// <summary>Fits an open window to the screen it is on; a maximized or minimized one is left alone.</summary>
    public static void Fit(Window window, bool move = true)
    {
        if (!window.IsVisible || window.WindowState != WindowState.Normal || ScreenOf(window) is not { } screen)
        {
            return;
        }

        var scale = window.DesktopScaling;
        var frame = window.FrameSize is { } whole
            ? new Size(Math.Max(0, whole.Width - window.ClientSize.Width), Math.Max(0, whole.Height - window.ClientSize.Height))
            : GuessedFrame;
        var size = Shrink(window, screen.WorkingArea, scale, frame);
        if (!move)
        {
            return;
        }

        var now = new PixelRect(window.Position, PixelSize.FromSize(size + frame, scale));
        var fitted = Inside(now, screen.WorkingArea);
        if (fitted.Position != window.Position)
        {
            window.Position = fitted.Position;
        }
    }

    // The window's size inside its frame once it fits. A dialog sized by its content keeps that size.
    private static Size Shrink(Window window, PixelRect area, double scale, Size frame)
    {
        var size = window.IsVisible ? window.ClientSize : new Size(window.Width, window.Height);
        if (window.SizeToContent != SizeToContent.Manual)
        {
            return size;
        }

        var smallest = (Size)SmallestSizes.GetValue(window, w => new Size(w.MinWidth, w.MinHeight));
        var room = new Size(Math.Max(1, Math.Floor(area.Width / scale - frame.Width)), Math.Max(1, Math.Floor(area.Height / scale - frame.Height)));
        window.MinWidth = Math.Min(smallest.Width, room.Width);
        window.MinHeight = Math.Min(smallest.Height, room.Height);
        if (size.Width > room.Width)
        {
            window.Width = room.Width;
        }

        if (size.Height > room.Height)
        {
            window.Height = room.Height;
        }

        return new Size(Math.Min(size.Width, room.Width), Math.Min(size.Height, room.Height));
    }

    private static Screen? ScreenOf(Window window) =>
        (window.IsVisible ? window.Screens.ScreenFromWindow(window) : null) ?? window.Screens.Primary ?? window.Screens.All.FirstOrDefault();

    private static void Watch(Window window)
    {
        // The event that brought us here comes before the window is on the screen; Opened, after.
        void Opened(object? sender, EventArgs e) => Fit(window);

        // Posted: the window's own size and place settle after these are raised.
        void Later(bool move) => Dispatcher.UIThread.Post(() => Fit(window, move), DispatcherPriority.Background);

        void ScreensChanged(object? sender, EventArgs e) => Later(move: true);

        // Dragged to a screen with another scale: only the size, since the window is in the user's hand.
        void ScalingChanged(object? sender, EventArgs e) => Later(move: false);

        void StateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty && window.WindowState == WindowState.Normal)
            {
                Later(move: true);
            }
        }

        void Closed(object? sender, EventArgs e)
        {
            window.Opened -= Opened;
            window.Screens.Changed -= ScreensChanged;
            window.ScalingChanged -= ScalingChanged;
            window.PropertyChanged -= StateChanged;
            window.Closed -= Closed;
        }

        window.Opened += Opened;
        window.Screens.Changed += ScreensChanged;
        window.ScalingChanged += ScalingChanged;
        window.PropertyChanged += StateChanged;
        window.Closed += Closed;
    }
}
