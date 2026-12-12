using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PDFinium.App.Controls;

/// <summary>
/// Holds the ribbon tabs' command rows (one visible at a time) and, when the window is too narrow
/// for the visible row, shrinks its groups one step at a time from the right, so the groups on
/// the left (the everyday tools) keep their labels longest. Each step works on one group:
/// first its small buttons drop their labels ("compact-small"), then its large ones ("compact").
/// Tooltips and screen-reader names still say what every button does.
/// </summary>
public sealed class RibbonBody : Panel
{
    /// <summary>Each row's measured width at each step, while the row's content stays the same.</summary>
    private readonly Dictionary<(Control Row, int Step), double> _widths = [];

    /// <summary>How many steps each row has been shrunk by.</summary>
    private readonly Dictionary<Control, int> _steps = [];

    private bool _settling;

    /// <summary>How far the visible row is shrunk: 0 is every label shown.</summary>
    public int Level => Children.FirstOrDefault(c => c.IsVisible) is { } row ? _steps.GetValueOrDefault(row) : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Children.FirstOrDefault(c => c.IsVisible);
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }

        // Right after a step the labels disappear over several layout passes, so the row's width
        // is stale until then; decide again only once layout has settled.
        if (visible != null && !double.IsInfinity(availableSize.Width) && !_settling)
        {
            var step = _steps.GetValueOrDefault(visible);
            var width = visible.DesiredSize.Width;
            if (_widths.TryGetValue((visible, step), out var known) && Math.Abs(known - width) > 1)
            {
                // The row itself changed (a group shown or hidden, longer words): what was
                // measured before no longer holds.
                foreach (var key in _widths.Keys.Where(k => k.Row == visible).ToList())
                {
                    _widths.Remove(key);
                }
            }

            _widths[(visible, step)] = width;
            if (width > availableSize.Width && step < MaxSteps(visible))
            {
                SetStep(visible, step + 1);
            }
            else if (step > 0 && (!_widths.TryGetValue((visible, step - 1), out var wider) || wider <= availableSize.Width))
            {
                // One step less fits again, or hasn't been measured for this row yet: try it. A row
                // measured too wide at that step is remembered, so this can't flip back and forth.
                SetStep(visible, step - 1);
            }
        }

        var height = Children.Where(c => c.IsVisible).Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
        return new Size(double.IsInfinity(availableSize.Width) ? visible?.DesiredSize.Width ?? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            child.Arrange(new Rect(0, 0, Math.Max(finalSize.Width, child.DesiredSize.Width), finalSize.Height));
        }

        return finalSize;
    }

    /// <summary>A row's groups, right to left: the order they shrink in.</summary>
    private static List<Control> Groups(Control row) =>
        row is Panel panel ? [.. panel.Children.Where(c => c.IsVisible && c.Classes.Contains("group")).Reverse()] : [];

    private static int MaxSteps(Control row) => Groups(row).Count * 2;

    private void SetStep(Control row, int step)
    {
        _steps[row] = step;
        var groups = Groups(row);
        for (var i = 0; i < groups.Count; i++)
        {
            // Steps 2i+1 and 2i+2 shrink the i-th group from the right.
            var level = Math.Clamp(step - 2 * i, 0, 2);
            groups[i].Classes.Set("compact-small", level >= 1);
            groups[i].Classes.Set("compact", level >= 2);
        }

        _settling = true;
        Dispatcher.UIThread.Post(() =>
        {
            _settling = false;
            InvalidateMeasure();
        }, DispatcherPriority.Background);
    }
}
