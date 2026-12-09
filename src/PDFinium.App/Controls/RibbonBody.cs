using Avalonia;
using Avalonia.Controls;

namespace PDFinium.App.Controls;

/// <summary>
/// Holds the ribbon tabs' command rows (one visible at a time). When the visible row is wider
/// than the window, the body takes the "compact" class: buttons drop their labels and show
/// icons only (their tooltips and screen-reader names still say what they do), as Word does.
/// </summary>
public sealed class RibbonBody : Panel
{
    /// <summary>Each row's width with labels, measured while not compact.</summary>
    private readonly Dictionary<Control, double> _natural = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        var compact = Classes.Contains("compact");
        var visible = Children.FirstOrDefault(c => c.IsVisible);
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }

        if (visible != null && !double.IsInfinity(availableSize.Width))
        {
            if (!compact)
            {
                _natural[visible] = visible.DesiredSize.Width;
                if (visible.DesiredSize.Width > availableSize.Width)
                {
                    SetCompact(true);
                }
            }
            else if (!_natural.TryGetValue(visible, out var natural) || natural <= availableSize.Width)
            {
                // Labels fit again, or this row hasn't been measured with them yet: try with labels.
                SetCompact(false);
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

    private void SetCompact(bool on)
    {
        Classes.Set("compact", on);
        InvalidateMeasure();
    }
}
