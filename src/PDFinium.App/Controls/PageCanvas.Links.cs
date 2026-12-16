using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using PDFinium.App.ViewModels;
using PDFinium.App.Views;

namespace PDFinium.App.Controls;

/// <summary>The link popup, opened under what is being linked.</summary>
public sealed partial class PageCanvas
{
    private Popup? _linkPopup;
    private LinkPopup? _linkPanel;

    /// <summary>For the UI check: the open link popup's panel, if any.</summary>
    internal LinkPopup? LinkPopupForCheck => _linkPopup?.IsOpen == true ? _linkPanel : null;

    private async Task<LinkAnswer?> OpenLinkPopup(LinkAsk ask)
    {
        CloseLinkPopup();
        var doc = Document;
        if (doc == null || ask.Page < 0 || ask.Page >= _pageTops.Length || ask.Area.Count == 0)
        {
            return null;
        }

        // Under the words or area, scrolled into view first.
        var boxes = ask.Area.Select(q => ToView(ask.Page, q)).ToList();
        var anchor = boxes.Aggregate((a, b) => a.Union(b));
        var panel = new LinkPopup(ask, doc.PageCount);
        var popup = new Popup
        {
            Child = panel.Panel,
            PlacementTarget = this,
            PlacementRect = anchor,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4,
            IsLightDismissEnabled = true,
        };
        popup.Closed += (_, _) => panel.Cancel();
        _linkPopup = popup;
        _linkPanel = panel;
        _linkArea = (ask.Page, boxes);
        LogicalChildren.Add(popup);
        popup.Open();
        InvalidateVisual();
        Dispatcher.UIThread.Post(() =>
        {
            panel.Address.Focus();
            panel.Address.SelectAll();
        }, DispatcherPriority.Loaded);

        try
        {
            return await panel.Answer;
        }
        finally
        {
            if (ReferenceEquals(_linkPanel, panel))
            {
                CloseLinkPopup();
            }

            Focus();
        }
    }

    /// <summary>The words or area the open popup is about: kept shaded while it is open.</summary>
    private (int Page, List<Rect> Boxes)? _linkArea;

    private void CloseLinkPopup()
    {
        if (_linkPopup is { } popup)
        {
            _linkPopup = null;
            _linkPanel = null;
            _linkArea = null;
            popup.Close();
            LogicalChildren.Remove(popup);
            InvalidateVisual();
        }
    }
}
