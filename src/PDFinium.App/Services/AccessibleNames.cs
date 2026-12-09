using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace PDFinium.App.Services;

/// <summary>
/// Gives every button a name screen readers can say. Ribbon buttons hold an icon and a label, which
/// assistive technology doesn't read by itself; the name comes from the label, or for icon-only
/// buttons from the tooltip's first phrase ("Undo" from "Undo (Ctrl+Z)").
/// </summary>
internal static class AccessibleNames
{
    public static void Install() =>
        Control.LoadedEvent.AddClassHandler<Button>((button, _) => Name(button), RoutingStrategies.Direct);

    private static void Name(Button button)
    {
        if (!string.IsNullOrEmpty(AutomationProperties.GetName(button)))
        {
            return;
        }

        var name = button.Content as string
            ?? (button.Content as ILogical)?.GetSelfAndLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
            ?? FirstPhrase(ToolTip.GetTip(button) as string);
        if (!string.IsNullOrWhiteSpace(name))
        {
            AutomationProperties.SetName(button, name);
        }
    }

    private static string? FirstPhrase(string? tip)
    {
        if (tip == null)
        {
            return null;
        }

        var end = tip.IndexOfAny(['(', ':']);
        return (end > 0 ? tip[..end] : tip).Trim();
    }
}
