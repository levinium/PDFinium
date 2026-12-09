using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PDFinium.App.Controls;

/// <summary>
/// Holds the ribbon tabs' command rows (one visible at a time) and shrinks the visible row in
/// steps when the window is too narrow for it, as Word does:
/// level 1 ("compact-small"): small buttons drop their labels;
/// level 2 ("compact"): large buttons drop theirs too, icons only.
/// Tooltips and screen-reader names still say what every button does.
/// </summary>
public sealed class RibbonBody : Panel
{
    private static readonly string[] LevelClasses = ["compact-small", "compact"];

    /// <summary>Each row's measured width at each level (0 = all labels).</summary>
    private readonly Dictionary<(Control Row, int Level), double> _widths = [];

    /// <summary>How compact the ribbon is: 0 all labels, 1 small buttons icon-only, 2 icons only.</summary>
    public int Level { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Children.FirstOrDefault(c => c.IsVisible);
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }

        // Right after a level change the labels disappear over several layout passes, so the row's
        // width is stale until then; decide again only once layout has settled.
        if (visible != null && !double.IsInfinity(availableSize.Width) && !_settling)
        {
            _widths[(visible, Level)] = visible.DesiredSize.Width;
            if (visible.DesiredSize.Width > availableSize.Width && Level < LevelClasses.Length)
            {
                SetLevel(Level + 1);
            }
            else if (Level > 0 && (!_widths.TryGetValue((visible, Level - 1), out var wider) || wider <= availableSize.Width))
            {
                // The less compact look fits again, or hasn't been measured for this row yet: try it.
                // A row measured too wide at that level is remembered, so this can't flip back and forth.
                SetLevel(Level - 1);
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

    private bool _settling;

    private void SetLevel(int level)
    {
        Level = level;
        for (var i = 0; i < LevelClasses.Length; i++)
        {
            Classes.Set(LevelClasses[i], level > i);
        }

        _settling = true;
        Dispatcher.UIThread.Post(() =>
        {
            _settling = false;
            InvalidateMeasure();
        }, DispatcherPriority.Background);
    }
}
