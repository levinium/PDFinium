using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFinium.App.ViewModels;
using PDFinium.Core.Annotations;
using PDFinium.Pdfium;
using Icon = FluentIcons.Common.Icon;

namespace PDFinium.App.Controls;

/// <summary>
/// The small bar of actions under whatever is picked (words, words being typed, a picture,
/// shape or text box, a link), as in Word: what can be done with it, in one click.
/// </summary>
public sealed partial class PageCanvas
{
    private Border? _bar;
    private StackPanel? _barRow;
    private string _barKey = "";
    private Func<Rect?>? _barAnchor;

    /// <summary>When the page itself was last pressed: leaving typed words by pressing the page lets go of them.</summary>
    private long _lastPagePress;

    /// <summary>Typed words being found on the page after they were put there.</summary>
    private Task _settling = Task.CompletedTask;

    /// <summary>For the UI check: the bar's buttons, by their words, while it shows.</summary>
    internal IReadOnlyList<Button> ActionBarForCheck =>
        _bar is { IsVisible: true } && _barRow != null ? [.. _barRow.Children.OfType<Button>()] : [];

    /// <param name="Typing">For words being typed: the button doesn't take the focus, so typing goes on.</param>
    /// <param name="Menu">Opens this instead of acting (the colours).</param>
    private sealed record BarAction(string Label, Icon Icon, Action Act, bool Typing = false, FlyoutBase? Menu = null);

    /// <summary>A button of the bar is being pressed: the bar stays as it is until it is let go, so the click lands.</summary>
    private bool _barPressed;

    /// <summary>The button pressed is one for words being typed: the editor stays open, and gets the focus back.</summary>
    private bool _barTyping;

    private void WatchForBar()
    {
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (_bar is { IsVisible: true, IsPointerOver: true })
            {
                _barPressed = true;
                _barTyping = _barRow?.Children.OfType<Button>().Any(b => b.IsPointerOver && !b.Focusable) == true;
            }
            else
            {
                HideBar();
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _barPressed = false;
            UpdateActionBar();
        }, DispatcherPriority.Background), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, _) => Dispatcher.UIThread.Post(UpdateActionBar, DispatcherPriority.Background), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void HideBar()
    {
        if (_bar is { IsVisible: true } bar)
        {
            bar.IsVisible = false;
            _barKey = "";
        }
    }

    /// <summary>Shows the bar for what is picked now, or hides it when nothing is.</summary>
    private void UpdateActionBar()
    {
        if (_barPressed)
        {
            return;
        }

        var doc = Document;
        var (anchor, actions) = doc == null || _drag != Drag.None || _linkPopup != null ? (null, []) : BarFor(doc);
        if (actions.Count == 0 || anchor == null)
        {
            if (_bar != null)
            {
                _bar.IsVisible = false;
            }

            _barKey = "";
            _barAnchor = null;
            return;
        }

        _barAnchor = anchor;
        var key = string.Join("|", actions.Select(a => a.Label));
        if (_bar == null || _barRow == null)
        {
            _barRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _bar = new Border
            {
                Child = _barRow,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(3),
                BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000"),
                Cursor = new Cursor(StandardCursorType.Arrow),
            };
            _bar.Bind(Border.BackgroundProperty, _bar.GetResourceObservable("FlyoutPresenterBackground"));
            _bar.Bind(Border.BorderBrushProperty, _bar.GetResourceObservable("FlyoutBorderThemeBrush"));
            VisualChildren.Add(_bar);
            LogicalChildren.Add(_bar);
        }

        if (key != _barKey)
        {
            _barRow.Children.Clear();
            foreach (var a in actions)
            {
                // Icons only, so the bar stays small; the words show when pointing at one.
                var b = new Button
                {
                    Content = new FluentIcons.Avalonia.FluentIcon { Icon = a.Icon, FontSize = 18 },
                    Padding = new Thickness(7, 5),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Tag = a.Label,
                    Focusable = !a.Typing,
                    Flyout = a.Menu,
                };
                ToolTip.SetTip(b, a.Label);
                var act = a.Act;
                var typing = a.Typing;
                b.Click += (_, _) =>
                {
                    act();
                    if (typing && a.Menu == null && _lineEditor is { } editing)
                    {
                        Dispatcher.UIThread.Post(() => editing.Focus(), DispatcherPriority.Input);
                    }
                };
                _barRow.Children.Add(b);
            }

            _barKey = key;
        }

        _bar.IsVisible = true;
        InvalidateArrange();
    }

    /// <summary>The text colours, for the picked words being typed.</summary>
    private Flyout ColourMenu(RichTextBox box)
    {
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        var menu = new Flyout { Content = row, Placement = PlacementMode.Bottom };
        foreach (var (name, rgb) in new (string, uint)[] { ("Black", 0x000000), ("Grey", 0x666666), ("Blue", 0x1565C0), ("Red", 0xC62828), ("Green", 0x2E7D32), ("White", 0xFFFFFF) })
        {
            var swatch = new Button
            {
                Width = 22, Height = 22, Padding = default, Background = RichTextBox.BrushOf(rgb), Tag = name,
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Focusable = false,
            };
            ToolTip.SetTip(swatch, name);
            swatch.Click += (_, _) =>
            {
                box.Restyle(s => s with { Color = rgb });
                menu.Hide();
                Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Input);
            };
            row.Children.Add(swatch);
        }

        return menu;
    }

    /// <summary>Puts the bar just under what it is for, or above it when there's no room below.</summary>
    private void ArrangeBar()
    {
        if (_bar is not { IsVisible: true } bar || _barAnchor?.Invoke() is not { } anchor)
        {
            return;
        }

        bar.Measure(Size.Infinity);
        var size = bar.DesiredSize;
        var seen = VisibleRect;
        var x = Math.Clamp(anchor.Left, seen.Left + 4, Math.Max(seen.Left + 4, seen.Right - size.Width - 4));
        var y = anchor.Bottom + 6;
        if (y + size.Height > seen.Bottom - 4 && anchor.Top - 6 - size.Height >= seen.Top)
        {
            y = anchor.Top - 6 - size.Height;
        }

        bar.Arrange(new Rect(new Point(x, y), size));
    }

    /// <summary>What the bar offers for what is picked now, and where that is on screen.</summary>
    private (Func<Rect?>? Anchor, List<BarAction> Actions) BarFor(DocumentViewModel doc)
    {
        var copy = Icon.Copy;
        var link = new BarAction("Link", Icon.Link, () => doc.LinkCommand.Execute(null));

        // Linked already: change it or take it away, in place of Link.
        List<BarAction> LinkOrEdit(Comment? existing) => existing == null ? [link] :
        [
            new BarAction("Edit Link", Icon.Link, () => _ = doc.EditLinkAsync(existing)),
            new BarAction("Remove Link", Icon.LinkDismiss, () => doc.RemoveLink(existing)),
        ];

        // Words being typed, with some picked.
        if (((TextBox?)_lineEditor ?? _boxEditor) is { } box && Picked(box) is var (pickFrom, pickTo) && pickFrom != pickTo)
        {
            var page = _editingLine?.PageIndex ?? _boxDraft?.PageIndex ?? 0;
            var typedLink = EditorPick(box, page, wholeIfEmpty: false) is { } typed ? doc.LinkOn(typed) : null;
            List<BarAction> looks = box is RichTextBox rich
                ?
                [
                    new BarAction("Bold (Ctrl+B)", Icon.TextBold, () => rich.Toggle(bold: true), Typing: true),
                    new BarAction("Italic (Ctrl+I)", Icon.TextItalic, () => rich.Toggle(bold: false), Typing: true),
                    new BarAction("Colour", Icon.TextColor, () => { }, Typing: true, Menu: ColourMenu(rich)),
                ]
                : [];
            return (() => Union(EditorRects(box)),
                [new BarAction("Copy", copy, box.Copy), .. looks, .. LinkOrEdit(typedLink)]);
        }

        // The caret resting in linked words: their link can be edited or removed without picking them all.
        if (((TextBox?)_lineEditor ?? _boxEditor) is { IsFocused: true } caretBox && (caretBox.Text ?? "") is { Length: > 0 } typing)
        {
            var page = _editingLine?.PageIndex ?? _boxDraft?.PageIndex ?? 0;
            var at = Math.Clamp(caretBox.CaretIndex, 0, typing.Length);
            Comment? under = null;
            foreach (var i in new[] { at, at - 1 }.Where(i => i >= 0 && i < typing.Length && !char.IsWhiteSpace(typing[i])))
            {
                var rects = EditorRects(caretBox, i, i + 1);
                if (rects.Count > 0 && page < _pageTops.Length && doc.LinkOn(new PickedText(page, [.. rects.Select(r => ToUser(page, r))], typing[i..(i + 1)])) is { } found)
                {
                    under = found;
                    break;
                }
            }

            if (under != null)
            {
                var linkPage = under.PageIndex;
                var quads = under.Quads.Count > 0 ? under.Quads : [under.Rect];
                return (() => linkPage < _pageTops.Length ? Union(quads.Select(q => ToView(linkPage, q))) : null, LinkOrEdit(under));
            }
        }

        if (_lineEditor != null || _boxEditor != null || _editor != null)
        {
            return (null, []);
        }

        // Words of the page's own text.
        if (doc.PickedText is { } words && words.Page < _pageTops.Length)
        {
            void Mark(CommentKind kind)
            {
                doc.AddMarkup(kind, words.Page, words.Lines, words.Text);
                doc.PickedText = null;
            }

            return (() => doc.PickedText is { } w && w.Page < _pageTops.Length ? Union(w.Lines.Select(q => ToView(w.Page, q))) : null,
            [
                new BarAction("Copy", copy, () => doc.CopyCommand.Execute(null)),
                new BarAction("Highlight", Icon.Highlight, () => Mark(CommentKind.Highlight)),
                new BarAction("Underline", Icon.TextUnderline, () => Mark(CommentKind.Underline)),
                new BarAction("Strike", Icon.TextStrikethrough, () => Mark(CommentKind.StrikeOut)),
                .. LinkOrEdit(doc.LinkOn(words)),
            ]);
        }

        // A link picked with the Link tool.
        if (doc.SelectedComment is { IsLink: true } picked && picked.PageIndex < _pageTops.Length)
        {
            return (() => ToView(picked.PageIndex, picked.Rect),
            [
                new BarAction("Edit Link", Icon.Link, () => _ = doc.EditLinkAsync(picked)),
                new BarAction("Open", Icon.Open, () => doc.FollowLink(picked)),
                new BarAction("Copy Address", copy, () => doc.CopyLinkAddress(picked)),
                new BarAction("Remove Link", Icon.LinkDismiss, () => doc.RemoveLink(picked)),
            ]);
        }

        // A picture, shape or text box comment.
        if (doc.SelectedComment is { } item && DocumentViewModel.Linkable(item) && item.PageIndex < _pageTops.Length && doc.FieldsFill)
        {
            return (() => ToView(item.PageIndex, item.Rect),
            [
                .. LinkOrEdit(doc.LinkOver(item.PageIndex, item.Rect)),
                new BarAction("Delete", Icon.Delete, () => doc.DeleteComment(item)),
            ]);
        }

        // A piece of the page picked with Edit.
        if (doc.Tool == EditorTool.EditContent && _selectedItem is { } piece && piece.PageIndex < _pageTops.Length)
        {
            return (() => _selectedItem == piece ? ToView(piece.PageIndex, doc.Session.BoundsOf(piece)) : null,
            [
                .. LinkOrEdit(doc.LinkOver(piece.PageIndex, doc.Session.BoundsOf(piece)) ?? doc.LinkIn(piece.PageIndex, doc.Session.BoundsOf(piece))),
                new BarAction("Delete", Icon.Delete, () => DeleteSelectedItem(doc)),
            ]);
        }

        return (null, []);
    }

    private static Rect? Union(IEnumerable<Rect> rects, IEnumerable<Rect>? more = null)
    {
        Rect? all = null;
        foreach (var r in rects.Concat(more ?? []).Where(r => r.Width > 0 || r.Height > 0))
        {
            all = all is { } a ? a.Union(r) : r;
        }

        return all;
    }

    /// <summary>
    /// The letters last picked in an edit box while it had the focus: a text box lets go of its
    /// pick when it loses the focus, which is just when Link (on the ribbon or the bar) needs it.
    /// </summary>
    private (TextBox Box, int From, int To)? _typedRange;

    private (int From, int To) Picked(TextBox box) =>
        box.IsFocused || _typedRange is not { } kept || kept.Box != box
            ? (Math.Min(box.SelectionStart, box.SelectionEnd), Math.Max(box.SelectionStart, box.SelectionEnd))
            : (kept.From, kept.To);

    /// <summary>The picked letters of an edit box, one rectangle per line, in this control's coordinates.</summary>
    private List<Rect> EditorRects(TextBox box, int? from = null, int? to = null)
    {
        var lines = new List<Rect>();
        var (pickedFrom, pickedTo) = Picked(box);
        var start = from ?? pickedFrom;
        var end = to ?? pickedTo;
        if (end <= start
            || box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter
            || presenter.TransformToVisual(this) is not { } toHere)
        {
            return lines;
        }

        foreach (var r in presenter.TextLayout.HitTestTextRange(start, end - start))
        {
            var v = r.TransformToAABB(toHere);
            if (lines.Count > 0 && Math.Abs(lines[^1].Center.Y - v.Center.Y) < v.Height / 2)
            {
                lines[^1] = lines[^1].Union(v);
            }
            else
            {
                lines.Add(v);
            }
        }

        return lines;
    }

    /// <summary>
    /// The words picked in an edit box, as words picked on the page: where the box shows them,
    /// and what they say (spaces at either end left out). With none picked, all of its words.
    /// </summary>
    private PickedText? EditorPick(TextBox box, int page, bool wholeIfEmpty)
    {
        var text = box.Text ?? "";
        var (from, to) = Picked(box);
        if (to <= from)
        {
            if (!wholeIfEmpty)
            {
                return null;
            }

            (from, to) = (0, text.Length);
        }

        to = Math.Min(to, text.Length);
        while (from < to && char.IsWhiteSpace(text[from]))
        {
            from++;
        }

        while (to > from && char.IsWhiteSpace(text[to - 1]))
        {
            to--;
        }

        var rects = EditorRects(box, from, to);
        return to <= from || rects.Count == 0 || page >= _pageTops.Length ? null
            : new PickedText(page, [.. rects.Select(r => ToUser(page, r))], text[from..to]);
    }

    /// <summary>
    /// An edit box is closing because something outside the page took the focus (the ribbon, the
    /// bar, a menu): the words picked in it stay picked once they are on the page.
    /// </summary>
    private void KeepTypedPick(PickedText? typed)
    {
        if (typed == null || Document is not { } doc)
        {
            return;
        }

        _settling = Settle();

        async Task Settle()
        {
            var found = await doc.FindOnPageAsync(typed);
            if (ReferenceEquals(Document, doc))
            {
                doc.PickedText = found;
                UpdateActionBar();
            }
        }
    }

    /// <summary>Whether the edit box lost the focus to something other than a press on the page.</summary>
    private bool LeftForElsewhere => Environment.TickCount64 - _lastPagePress > 400;

    /// <summary>Link asks first: words being typed go on the page and stay picked; a piece picked with Edit is given back.</summary>
    private async Task<(int Page, PdfRect Area)?> PrepareLinkAsync()
    {
        if (Document is not { } doc)
        {
            return null;
        }

        if (_lineEditor is { } line && _editingLine is { } typing)
        {
            var typed = EditorPick(line, typing.PageIndex, wholeIfEmpty: true);
            CloseLineEditor(commit: true);
            KeepTypedPick(typed);
        }
        else if (_boxEditor is { } boxEditor && _boxDraft is { } draft)
        {
            var typed = EditorPick(boxEditor, draft.PageIndex, wholeIfEmpty: false);
            CloseBoxEditor(commit: true);
            KeepTypedPick(typed);
        }

        await _settling;
        return doc.PickedText == null && doc.Tool == EditorTool.EditContent && _selectedItem is { } piece
            ? (piece.PageIndex, doc.Session.BoundsOf(piece))
            : null;
    }

    /// <summary>An edit box on the page: Ctrl+K links its picked words, and its right-click menu can too.</summary>
    private void AddLinking(TextBox box)
    {
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers.HasFlag(PlatformKeys.Command) && Document is { } doc)
            {
                doc.LinkCommand.Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        box.PropertyChanged += (_, e) =>
        {
            if ((e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty) && box.IsFocused)
            {
                _typedRange = (box, Math.Min(box.SelectionStart, box.SelectionEnd), Math.Max(box.SelectionStart, box.SelectionEnd));
                Dispatcher.UIThread.Post(UpdateActionBar, DispatcherPriority.Background);
            }
        };

        MenuItem Item(string header, Action act, KeyGesture? gesture = null)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture };
            item.Click += (_, _) => act();
            return item;
        }

        var cmd = PlatformKeys.Command;
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Cut", box.Cut, new KeyGesture(Key.X, cmd)));
        menu.Items.Add(Item("Copy", box.Copy, new KeyGesture(Key.C, cmd)));
        menu.Items.Add(Item("Paste", box.Paste, new KeyGesture(Key.V, cmd)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Link…", () => Document?.LinkCommand.Execute(null), new KeyGesture(Key.K, cmd)));
        box.ContextFlyout = menu;
    }

    /// <summary>For the UI check: the edit box being typed in, if any.</summary>
    internal TextBox? TypingBoxForCheck => (TextBox?)_lineEditor ?? _boxEditor;
}
