using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFinium.App.ViewModels;
using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.App.Controls;

/// <summary>The key that goes with shortcuts: Cmd on macOS, Ctrl everywhere else.</summary>
public static class PlatformKeys
{
    public static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>The key held to move or delete a word at a time: Option on a Mac, else Ctrl.</summary>
    public static KeyModifiers Word => OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control;
}

/// <summary>
/// The document view: every page in one continuous column, rendered by PDFium only while it is
/// on screen, with the form fields drawn on top from the model. All placing, moving, resizing and
/// filling of fields happens here.
///
/// Lives inside a ScrollViewer: it reports the column's full size and draws only what the
/// viewport shows, so a 500-page file costs no more than the pages in view.
/// </summary>
public sealed partial class PageCanvas : Control
{
    public static readonly StyledProperty<DocumentViewModel?> DocumentProperty =
        AvaloniaProperty.Register<PageCanvas, DocumentViewModel?>(nameof(Document));

    /// <summary>Raised on a double-click in edit mode: the properties panel should take focus.</summary>
    public event EventHandler? EditPropertiesRequested;

    public DocumentViewModel? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    private const double PageMargin = 16;
    private const double Gap = 16;
    private const double HandleSize = 8;
    private const double SnapPixels = 6;
    private const int MaxBitmapPixels = 5000;

    private static readonly IBrush PageShadow = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
    private static readonly IBrush FieldFill = new SolidColorBrush(Color.FromArgb(40, 0, 102, 204));
    private static readonly IBrush FieldFillSelected = new SolidColorBrush(Color.FromArgb(70, 0, 102, 204));
    private static readonly IPen FieldPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 102, 204)), 1);
    // Found by Find fields and not yet kept: dashed in the accent colour.
    private static readonly IBrush KindTagBrush = new SolidColorBrush(Color.FromArgb(170, 0, 70, 140));
    private static readonly IPen GroupPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 102, 204)), 1, new DashStyle([2, 2], 0));
    private static readonly IBrush GroupLabelBrush = new SolidColorBrush(Color.FromRgb(0, 85, 170));
    private static readonly IPen ProposedPen = new Pen(new SolidColorBrush(Color.FromRgb(180, 35, 42)), 1.5, new DashStyle([3, 2], 0));
    private static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 90, 190)), 2);
    private static readonly IPen GuidePen = new Pen(new SolidColorBrush(Color.FromRgb(230, 0, 120)), 1, new DashStyle([4, 3], 0));
    private static readonly IPen MarqueePen = new Pen(new SolidColorBrush(Color.FromRgb(0, 102, 204)), 1, new DashStyle([3, 2], 0));
    private static readonly IBrush MarqueeFill = new SolidColorBrush(Color.FromArgb(30, 0, 102, 204));
    private static readonly IBrush HitFill = new SolidColorBrush(Color.FromArgb(90, 255, 200, 0));
    private static readonly IBrush CurrentHitFill = new SolidColorBrush(Color.FromArgb(140, 255, 140, 0));
    private static readonly IPen FillBorder = new Pen(new SolidColorBrush(Color.FromRgb(140, 140, 140)), 1);
    private static readonly IPen RequiredBorder = new Pen(new SolidColorBrush(Color.FromRgb(200, 30, 30)), 1.5);
    private static readonly IBrush FillBackground = new SolidColorBrush(Color.FromArgb(235, 232, 240, 255));
    private static readonly IBrush TabBadge = new SolidColorBrush(Color.FromRgb(180, 35, 42));
    private static readonly IBrush ListSelection = new SolidColorBrush(Color.FromRgb(153, 191, 219));

    private readonly Dictionary<int, (Bitmap Bitmap, double Scale)> _bitmaps = [];
    private readonly HashSet<int> _rendering = [];
    private double[] _pageTops = [];
    private ScrollViewer? _scroller;
    private DocumentViewModel? _subscribed;
    private CancellationTokenSource _renderCancel = new();

    // Interaction state.
    private enum Drag { None, Move, Resize, Marquee, Place, Pan, MoveNote, SelectText, WidenText, DrawShape, ShapeHandle, Item, TypingWidth, Ink, GroupBox }

    // Drawing freehand: the points the pointer has passed through so far, in view space.
    private readonly List<Point> _inkPoints = [];

    // Where the pointer is while the eyedropper waits for a click, for the hint beside it.
    private Point? _pickHint;
    private Drag _drag;
    private Point _dragStart;
    private int _dragPage;
    private int _handle;
    private Dictionary<FormField, PdfRect> _dragOriginals = [];

    // A radio group's box being sized: its buttons, the corner (0 TL, 1 TR, 2 BR, 3 BL) and the box at the start.
    private List<FormField> _boxMembers = [];
    private int _boxCorner;
    private Rect _boxStart;

    // Group boxes that move with a drag: those whose every button is moving.
    private Dictionary<FormField, PdfRect>? _boxOriginals;
    private Rect? _marquee;
    private Rect? _placing;
    private readonly List<(Point A, Point B)> _guides = [];
    private bool _dragMoved;
    private IDisposable? _dragGroup;

    // Dragging across text with Highlight, Underline or Strikethrough: the page, the first
    // character, and the lines and words picked so far (user space).
    private int _textFrom = -1;
    private List<PdfRect> _textLines = [];
    private string _textQuote = "";
    private static readonly IBrush TextSelectionFill = new SolidColorBrush(Color.FromArgb(80, 0, 110, 230));
    private static readonly IPen MarkupSelectedPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 90, 190)), 1.5, new DashStyle([3, 2], 0));

    // Text box comments are yellow, so they don't look like page text or fields (blue): a faint
    // outline always, a stronger one with yellow grips when picked or typed in, a speech bubble on hover.
    private static readonly IPen CommentOutlinePen = new Pen(new SolidColorBrush(Color.FromArgb(150, 232, 176, 0)), 1);
    private static readonly IPen CommentSelectedPen = new Pen(new SolidColorBrush(Color.FromRgb(214, 150, 0)), 1.5, new DashStyle([3, 2], 0));
    private static readonly IPen CommentGripPen = new Pen(new SolidColorBrush(Color.FromRgb(214, 150, 0)), 1.5);
    private static readonly IBrush BubbleFill = new SolidColorBrush(Color.FromRgb(255, 204, 0));
    private static readonly IPen BubbleEdge = new Pen(new SolidColorBrush(Color.FromRgb(184, 128, 0)), 1);
    private static readonly IPen BubbleLines = new Pen(new SolidColorBrush(Color.FromRgb(120, 84, 0)), 1);

    /// <summary>The text box comment under the pointer, which shows its speech bubble.</summary>
    private Comment? _hoverBox;

    /// <summary>A small speech bubble with its tail at <paramref name="tail"/>, its body up and to the right.</summary>
    private static void DrawCommentBubble(DrawingContext context, Point tail)
    {
        var body = new Rect(tail.X, tail.Y - 15, 16, 12);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(body.Left + 3, body.Top), true);
            g.LineTo(new Point(body.Right - 3, body.Top));
            g.ArcTo(new Point(body.Right, body.Top + 3), new Size(3, 3), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(body.Right, body.Bottom - 3));
            g.ArcTo(new Point(body.Right - 3, body.Bottom), new Size(3, 3), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(body.Left + 7, body.Bottom));
            g.LineTo(tail);
            g.LineTo(new Point(body.Left + 3, body.Bottom));
            g.ArcTo(new Point(body.Left, body.Bottom - 3), new Size(3, 3), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(body.Left, body.Top + 3));
            g.ArcTo(new Point(body.Left + 3, body.Top), new Size(3, 3), 0, false, SweepDirection.Clockwise);
            g.EndFigure(true);
        }

        context.DrawGeometry(BubbleFill, BubbleEdge, shape);
        context.DrawLine(BubbleLines, new Point(body.Left + 4, body.Top + 4.5), new Point(body.Right - 4, body.Top + 4.5));
        context.DrawLine(BubbleLines, new Point(body.Left + 4, body.Top + 7.5), new Point(body.Right - 6, body.Top + 7.5));
    }

    // Dragging a comment's note: the note and where it started.
    private Comment? _movingNote;
    private PdfRect _noteStart;

    /// <summary>A note's icon keeps one size on screen at every zoom, as in other viewers.</summary>
    private const double NoteIcon = 22;
    private static readonly IPen NoteSelectedPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 90, 190)), 2);
    private static readonly IBrush NoteLines = new SolidColorBrush(Color.FromArgb(150, 60, 45, 0));
    private static readonly IBrush NoteBadge = new SolidColorBrush(Color.FromRgb(70, 70, 70));
    private static readonly IPen ResolvedTick = new Pen(new SolidColorBrush(Color.FromRgb(20, 130, 60)), 2.2);

    // Ctrl/Cmd on a field: a drag copies the selection, a click without one toggles the field.
    private FormField? _copyFrom;

    // Panning: where the pointer and the scroll position were when the drag began.
    private Point _panStart;
    private Vector _panOffset;

    // Fill mode: the control editing a field, if any.
    private Control? _editor;
    private FormField? _editing;

    public PageCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        ContextRequested += OnContextRequested;
        WatchForBar();

        // Grips of what is being typed in sit on its edges, over the editor: they reach the canvas first.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var at = e.GetPosition(this);
            if (!ReferenceEquals(e.Source, this) && Document is { } doc && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && TypingGripAt(at) is { } code)
            {
                StartTypingGrip(doc, at, code, e);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (((Control?)_lineEditor ?? _boxEditor) is { } editor && _drag == Drag.None)
            {
                editor.Cursor = TypingGripAt(e.GetPosition(this)) is { } code ? new Cursor(GripCursor(code)) : new Cursor(StandardCursorType.Ibeam);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private Cursor ToolCursor() => Document switch
    {
        { ColorPickTarget: not null } or { IsInkTool: true } => new Cursor(StandardCursorType.Cross),
        { IsMarkupTool: true } or { Tool: EditorTool.AddText } => new Cursor(StandardCursorType.Ibeam),
        { IsPlacing: true } or { Tool: EditorTool.RedactArea } => new Cursor(StandardCursorType.Cross),
        { Tool: EditorTool.Hand } => new Cursor(StandardCursorType.Hand),
        _ => Cursor.Default,
    };

    /// <summary>Device-independent pixels per PDF point at the current zoom.</summary>
    private double Scale => (Document?.Zoom ?? 1) * 96.0 / 72.0;

    /// <summary>The document's pages, kept from when it was attached (pages don't change while it's open).</summary>
    private IReadOnlyList<Core.Pdf.SourcePage> Pages { get; set; } = [];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroller = this.FindAncestorOfType<ScrollViewer>();
        if (_scroller != null)
        {
            _scroller.ScrollChanged += OnScrollChanged;
            _scroller.SizeChanged += (_, _) => ApplyZoomMode();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_scroller != null)
        {
            _scroller.ScrollChanged -= OnScrollChanged;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            Attach(change.GetNewValue<DocumentViewModel?>());
        }
    }

    private void Attach(DocumentViewModel? doc)
    {
        if (_subscribed != null)
        {
            if (_scroller != null)
            {
                _subscribed.ScrollOffset = _scroller.Offset;
            }

            _subscribed.Changed -= OnDocumentChanged;
            _subscribed.PagePicturesChanged -= OnPagePicturesChanged;
            _subscribed.ScrollRequested -= OnScrollRequested;
            _subscribed.PropertyChanged -= OnDocumentPropertyChanged;
            _subscribed.PagesChanged -= OnPagesChanged;
            _subscribed.ScrollToTopRequested -= OnScrollToTopRequested;
            _subscribed.AskLink = null;
            _subscribed.PrepareLink = null;
        }

        CloseLinkPopup();
        ForgetPages();
        _subscribed = doc;
        Pages = doc?.Session.Pages ?? [];
        if (doc != null)
        {
            doc.Changed += OnDocumentChanged;
            doc.PagePicturesChanged += OnPagePicturesChanged;
            doc.ScrollRequested += OnScrollRequested;
            doc.PropertyChanged += OnDocumentPropertyChanged;
            doc.PagesChanged += OnPagesChanged;
            doc.ScrollToTopRequested += OnScrollToTopRequested;
            doc.AskLink = OpenLinkPopup;
            doc.PrepareLink = PrepareLinkAsync;
        }

        ApplyZoomMode();
        InvalidateMeasure();
        InvalidateVisual();
        RestoreScroll(doc);
    }

    /// <summary>Pages were added, removed, moved or turned: every page is laid out and drawn again.</summary>
    private void OnPagesChanged(object? sender, EventArgs e)
    {
        ForgetPages();
        Pages = _subscribed?.Session.Pages ?? [];
        ApplyZoomMode();
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Drops what was drawn or being edited for the pages as they were.</summary>
    private void ForgetPages()
    {
        CloseEditor(commit: true);
        _renderCancel.Cancel();
        _renderCancel = new CancellationTokenSource();
        foreach (var (bitmap, _) in _bitmaps.Values)
        {
            bitmap.Dispose();
        }

        _bitmaps.Clear();
        _bitmapVersions.Clear();
        _rendering.Clear();
        _held.Clear();
        _hoverItem = null;
        _itemPreview = null;
    }

    private void RestoreScroll(DocumentViewModel? doc)
    {
        // Each tab comes back where it was left; a new one starts at the top. After layout, so
        // the pages are measured and the offset isn't clamped to the previous document's size.
        var offset = doc?.ScrollOffset ?? default;
        if (_scroller != null)
        {
            _scroller.Offset = default;
            Dispatcher.UIThread.Post(() =>
            {
                if (_scroller != null && ReferenceEquals(Document, doc))
                {
                    _scroller.Offset = offset;
                }
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>The page's own text changed: every page picture is drawn again.</summary>
    private void OnPagePicturesChanged(object? sender, EventArgs e)
    {
        // The old pictures stay on screen (marked out of date) until the new ones are drawn.
        _renderCancel.Cancel();
        _renderCancel = new CancellationTokenSource();
        foreach (var page in _bitmaps.Keys.ToList())
        {
            _bitmaps[page] = (_bitmaps[page].Bitmap, -1);
        }

        _rendering.Clear();

        // After a save the page's items are read again: what was picked is gone.
        if (Document is { } doc)
        {
            if (_selectedItem is { } picked && doc.ItemsIfReady(picked.PageIndex)?.Contains(picked) != true)
            {
                _selectedItem = null;
            }

            if (_hoverItem is { } hovered && doc.ItemsIfReady(hovered.PageIndex)?.Contains(hovered) != true)
            {
                _hoverItem = null;
            }
        }

        InvalidateVisual();
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(UpdateActionBar, DispatcherPriority.Background);
        if (_editing != null && Document?.Session.Fields.Contains(_editing) != true)
        {
            CloseEditor(commit: false);
        }

        InvalidateVisual();
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(UpdateActionBar, DispatcherPriority.Background);
        switch (e.PropertyName)
        {
            case nameof(DocumentViewModel.Zoom):
                InvalidateMeasure();
                InvalidateVisual();
                break;
            case nameof(DocumentViewModel.ZoomMode):
                ApplyZoomMode();
                break;
            case nameof(DocumentViewModel.Tool):
                Cursor = ToolCursor();
                break;
            case nameof(DocumentViewModel.IsFillMode) or nameof(DocumentViewModel.FieldsFill):
                CloseEditor(commit: true);
                break;
            case nameof(DocumentViewModel.PageTextStyle):
                RestyleDraft();
                break;
        }
    }

    // ---- Layout --------------------------------------------------------------------------

    private Size ViewportSize => _scroller?.Viewport ?? Bounds.Size;

    private void ApplyZoomMode()
    {
        var doc = Document;
        if (doc == null || doc.ZoomMode == ZoomMode.Custom || ViewportSize.Width <= 0 || doc.PageCount == 0)
        {
            return;
        }

        var pages = Pages;
        var maxWidth = pages.Max(p => p.Geometry.Width);
        var current = pages[Math.Clamp(doc.CurrentPage - 1, 0, pages.Count - 1)].Geometry;
        var width = (ViewportSize.Width - 2 * PageMargin - 12) / (maxWidth * 96 / 72);
        var zoom = doc.ZoomMode == ZoomMode.FitPage
            ? Math.Min(width, (ViewportSize.Height - 2 * PageMargin) / (current.Height * 96 / 72))
            : width;
        zoom = Math.Clamp(zoom, DocumentViewModel.MinZoom, DocumentViewModel.MaxZoom);
        if (Math.Abs(zoom - doc.Zoom) > 0.0005)
        {
            var mode = doc.ZoomMode;
            doc.Zoom = zoom;
            doc.ZoomMode = mode; // Setting Zoom from here keeps the fit mode.
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _editor?.Measure(Size.Infinity);

        var pages = Pages;
        var s = Scale;
        _pageTops = new double[pages.Count];
        var y = PageMargin;
        var maxWidth = 0.0;
        for (var i = 0; i < pages.Count; i++)
        {
            _pageTops[i] = y;
            y += pages[i].Geometry.Height * s + Gap;
            maxWidth = Math.Max(maxWidth, pages[i].Geometry.Width * s);
        }

        var height = pages.Count == 0 ? 0 : y - Gap + PageMargin;
        return new Size(Math.Max(maxWidth + 2 * PageMargin, ViewportSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editor != null && _editing != null && PageRect(_editing.PageIndex) != null)
        {
            _editor.Arrange(FieldViewRect(_editing));
        }

        if (_lineEditor != null && _editingLine is { } editingLine && Document is { } lineDoc && PageRect(editingLine.PageIndex) != null)
        {
            ArrangeTyping(lineDoc, editingLine, _lineEditor);
        }

        if (_boxEditor != null && _boxDraft is { } draft && PageRect(draft.PageIndex) != null)
        {
            // Over the words, where they sit in the box; a box as wide as its words never wraps, with room to type on.
            var s = Scale;
            var bounds = TextBoxLayout.Bounds(draft);
            var wordsTop = TextBoxLayout.WordsTop(draft);
            var fits = DocumentSession.FitsWidth(draft.Sizing);
            _boxEditor.TextWrapping = fits ? TextWrapping.NoWrap : TextWrapping.Wrap;
            var corner = ToView(draft.PageIndex, new PdfRect(bounds.Left, wordsTop, bounds.Left, wordsTop)).TopLeft;

            // The editor puts its first line as far down as the screen font's ascent; the page, as
            // far as Helvetica's (see DrawTextBoxes). Raised by the difference, the words stay put.
            var (ascent, _) = PDFinium.Core.Forms.FontMetrics.Vertical(FieldFont.Helvetica);
            var raise = Text("X", draft.FontSize * s, Brushes.Black, Helvetica).Baseline - draft.FontSize * ascent * s;
            var turn = Pages[draft.PageIndex].Geometry.Rotate * Math.PI / 180;
            corner += new Point(raise * Math.Sin(turn), -raise * Math.Cos(turn));
            _boxEditor.Arrange(new Rect(corner, new Size((bounds.Width + (fits ? draft.FontSize : 0)) * s, (TextBoxLayout.Height(draft) + draft.FontSize * TextBoxLayout.LineSpacing) * s)));
        }

        ArrangeBar();
        return finalSize;
    }

    /// <summary>A page's rectangle in this control's coordinates.</summary>
    private Rect? PageRect(int index)
    {
        var pages = Pages;
        if (index < 0 || index >= pages.Count || index >= _pageTops.Length)
        {
            return null;
        }

        var g = pages[index].Geometry;
        var s = Scale;
        var w = g.Width * s;
        var x = Math.Max(PageMargin, (Bounds.Width - w) / 2);
        return new Rect(x, _pageTops[index], w, g.Height * s);
    }

    private Rect FieldViewRect(FormField f) => ToView(f.PageIndex, f.Rect);

    private Rect ToView(int page, PdfRect rect)
    {
        var origin = PageRect(page)!.Value;
        var v = Pages[page].Geometry.ToView(rect);
        var s = Scale;
        return new Rect(origin.X + v.X * s, origin.Y + v.Y * s, v.Width * s, v.Height * s);
    }

    private PdfRect ToUser(int page, Rect r)
    {
        var origin = PageRect(page)!.Value;
        var s = Scale;
        return Pages[page].Geometry.ToUser(new ViewRect((r.X - origin.X) / s, (r.Y - origin.Y) / s, r.Width / s, r.Height / s));
    }

    private int PageAt(Point p)
    {
        for (var i = 0; i < _pageTops.Length; i++)
        {
            if (PageRect(i) is { } r && r.Contains(p))
            {
                return i;
            }
        }

        return -1;
    }

    private Rect VisibleRect => _scroller == null ? Bounds : new Rect(new Point(_scroller.Offset.X, _scroller.Offset.Y), _scroller.Viewport);

    private IEnumerable<int> VisiblePages()
    {
        var visible = VisibleRect;
        for (var i = 0; i < _pageTops.Length; i++)
        {
            if (PageRect(i) is { } r && r.Intersects(visible))
            {
                yield return i;
            }
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var doc = Document;
        if (doc != null && _pageTops.Length > 0)
        {
            // The current page is the one under the middle of the view.
            var mid = VisibleRect.Center.Y;
            var page = Array.FindLastIndex(_pageTops, top => top <= mid);
            doc.CurrentPage = Math.Max(page, 0) + 1;

            // What is at the top of the view, for a new bookmark: a height on an upright page.
            var topEdge = VisibleRect.Y + 8;
            var under = Array.FindLastIndex(_pageTops, top => top <= topEdge);
            if (under >= 0 && PageRect(under) is { } r && r.Bottom > topEdge)
            {
                doc.ViewAt = Pages[under].Geometry.Rotate == 0
                    ? (under, Math.Round(ToUser(under, new Rect(r.X, topEdge, 1, 1)).Top))
                    : (under, null);
            }
            else
            {
                doc.ViewAt = (Math.Max(page, 0), null);
            }
        }

        InvalidateVisual();
    }

    /// <summary>Puts a height on a page (or the page's top) at the top of the view: where a bookmark points.</summary>
    private void OnScrollToTopRequested(int page, double? top) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_scroller == null || PageRect(page) is not { } r)
            {
                return;
            }

            var y = top is { } t && Pages[page].Geometry.Rotate == 0 ? ToView(page, new PdfRect(0, t, 0, t)).Y - 8 : r.Y - PageMargin;
            _scroller.Offset = new Vector(_scroller.Offset.X, Math.Max(0, y));
        }, DispatcherPriority.Background);

    private void OnScrollRequested(int page, PdfRect? rect)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_scroller == null || PageRect(page) is not { } r)
            {
                return;
            }

            var y = r.Y - PageMargin;
            var x = _scroller.Offset.X;
            if (rect is { } target)
            {
                var v = ToView(page, target);
                var visible = VisibleRect;
                if (visible.Contains(v))
                {
                    InvalidateVisual();
                    return;
                }

                y = v.Y - _scroller.Viewport.Height / 3;
                x = v.X < visible.X || v.Right > visible.Right ? Math.Max(0, v.X - 40) : x;
            }

            _scroller.Offset = new Vector(x, Math.Max(0, y));
        }, DispatcherPriority.Background);
    }

    // ---- Rendering -----------------------------------------------------------------------

    public override void Render(DrawingContext context)
    {
        // Transparent fill so the whole surface takes pointer input, pages or not.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var doc = Document;
        if (doc == null)
        {
            return;
        }

        var s = Scale;
        var visible = VisiblePages().ToList();
        foreach (var i in visible)
        {
            var r = PageRect(i)!.Value;
            context.FillRectangle(PageShadow, r.Translate(new Vector(1, 2)).Inflate(1));
            context.FillRectangle(Brushes.White, r);
            if (_bitmaps.TryGetValue(i, out var cached))
            {
                context.DrawImage(cached.Bitmap, new Rect(cached.Bitmap.Size), r);
            }

            if (!_bitmaps.TryGetValue(i, out var b) || Math.Abs(b.Scale - s) > 0.001)
            {
                RequestRender(i);
            }
        }

        Evict(visible);

        foreach (var hit in doc.Hits)
        {
            if (visible.Contains(hit.Page))
            {
                var brush = doc.CurrentHit >= 0 && doc.Hits[doc.CurrentHit] == hit ? CurrentHitFill : HitFill;
                foreach (var rect in hit.Rects)
                {
                    context.FillRectangle(brush, ToView(hit.Page, rect));
                }
            }
        }

        foreach (var f in doc.Session.Fields)
        {
            if (visible.Contains(f.PageIndex) && f.PageIndex < _pageTops.Length && f != _editing)
            {
                if (doc.FieldsFill)
                {
                    DrawFilled(context, f, FieldViewRect(f), doc.HighlightFields);
                }
                else
                {
                    DrawEditing(context, f, FieldViewRect(f), doc.Selected.Contains(f));
                }
            }
        }

        if (!doc.FieldsFill)
        {
            DrawRadioGroups(context, doc, visible);
            if (SelectionFrame(doc) is { } frame)
            {
                context.DrawRectangle(null, GroupPen, frame, 3, 3);
                DrawMoveGrip(context, MoveGripAt(frame), new Pen(GroupLabelBrush, 1.2));
            }
        }

        if (doc.ShowTabOrder && !doc.FieldsFill)
        {
            var order = 1;
            foreach (var f in doc.Session.Fields)
            {
                if (visible.Contains(f.PageIndex) && f.PageIndex < _pageTops.Length)
                {
                    var r = FieldViewRect(f);
                    var label = Text(order.ToString(CultureInfo.CurrentCulture), 11, Brushes.White, new Typeface(FontFamily.Default, weight: FontWeight.Bold));
                    // Just left of the field, level with its middle: the field itself stays readable.
                    var width = Math.Max(16, label.Width + 8);
                    var badge = new Rect(r.X - width - 3, r.Center.Y - 8, width, 16);
                    context.DrawRectangle(TabBadge, null, badge, 8, 8);
                    context.DrawText(label, new Point(badge.X + (badge.Width - label.Width) / 2, badge.Y + (badge.Height - label.Height) / 2));
                }

                order++;
            }
        }

        if (IsEditingContent || _lineEditor != null || _held.Count > 0)
        {
            DrawEditableItems(context, doc, visible);
        }

        DrawMarkups(context, doc, visible);

        // Pictures, shapes and text boxes one over another, in their order: later is in front.
        foreach (var c in doc.Session.Comments.Where(c => DocumentSession.IsLayered(c) && visible.Contains(c.PageIndex)))
        {
            if (c.IsImage)
            {
                DrawImages(context, doc, visible, c);
            }
            else if (c.IsShape)
            {
                DrawShapes(context, doc, visible, c);
            }
            else
            {
                DrawTextBoxes(context, doc, visible, c);
            }
        }
        if (_drag == Drag.DrawShape)
        {
            DrawShapePreview(context, doc);
        }

        if (_drag == Drag.Ink && _inkPoints.Count > 0)
        {
            var pen = InkSettings.Current;
            DrawInk(context, [[.. _inkPoints]], pen.Width * Scale, pen.Color, pen.Opacity);
        }

        DrawHoverLink(context, doc);
        if (doc.ColorPickTarget != null && _pickHint is { } hint)
        {
            var words = Text("Click to take this colour (Esc to cancel)", 11, Brushes.White, Typeface.Default);
            var tag = new Rect(hint.X + 16, hint.Y + 16, words.Width + 12, words.Height + 6);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(220, 40, 40, 40)), null, tag, 4, 4);
            context.DrawText(words, new Point(tag.X + 6, tag.Y + 3));
            if (ColorAt(hint) is { } under)
            {
                context.DrawRectangle(BrushOf(under), new Pen(new SolidColorBrush(Color.FromRgb(40, 40, 40)), 1.5), new Rect(hint.X + 16 - 24, hint.Y + 16, 20, 20), 3, 3);
            }
        }
        foreach (var line in _textLines)
        {
            context.FillRectangle(TextSelectionFill, ToView(_dragPage, line));
        }

        if (_linkArea is { } linking)
        {
            foreach (var box in linking.Boxes)
            {
                context.FillRectangle(TextSelectionFill, box);
            }
        }

        if (doc.PickedText is { } picked && _drag != Drag.SelectText && picked.Page < _pageTops.Length)
        {
            foreach (var line in picked.Lines)
            {
                context.FillRectangle(TextSelectionFill, ToView(picked.Page, line));
            }
        }

        DrawLinks(context, doc, visible);
        DrawRedactionMarks(context, doc, visible);
        DrawNotes(context, doc, visible);

        if (!doc.FieldsFill)
        {
            foreach (var f in doc.Selected.Where(f => visible.Contains(f.PageIndex)))
            {
                foreach (var (_, h) in FieldHandles(FieldViewRect(f)))
                {
                    context.FillRectangle(Brushes.White, h);
                    context.DrawRectangle(FieldPen, h);
                }
            }
        }

        foreach (var (a, bPoint) in _guides)
        {
            context.DrawLine(GuidePen, a, bPoint);
        }

        if (_marquee is { } m)
        {
            context.DrawRectangle(MarqueeFill, MarqueePen, m);
        }

        if (_placing is { } p)
        {
            context.DrawRectangle(FieldFill, FieldPen, p);
        }

        DrawTypingGrips(context);
    }

    private Rect NoteViewRect(Comment c) => new(ToView(c.PageIndex, c.Rect).TopLeft, new Size(NoteIcon, NoteIcon));

    private IEnumerable<Comment> Notes() =>
        Document!.Session.Comments.Where(c => c.Kind == CommentKind.Note && !c.IsReply && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    private IEnumerable<Comment> Markups() =>
        Document!.Session.Comments.Where(c => c.IsMarkup && !c.IsReply && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    // Drawing a shape: where the drag is now, and whether Shift keeps the tool afterwards.
    private Point _shapeEnd;
    private bool _shapeKeepTool;

    // Dragging a shape's corner or end: which one, and the shape's ends before the drag.
    private int _shapeHandle;
    private PdfRect _endsStart;

    // Editing the page's own content: what is picked, dragged, or typed into.
    private PageItem? _selectedItem
    {
        get => Document?.SelectedItem;
        set
        {
            if (Document is { } doc)
            {
                doc.SelectedItem = value;
            }
        }
    }

    private PageItem? _hoverItem;
    private PdfRect _itemStart;
    private int _itemHandle;
    private PdfRect? _itemPreview;
    private PdfRect? _endsPreview;
    private bool _pressToMove;
    private PdfRect _itemEndsStart;
    private PageItem? _editingLine;
    private bool _editingDraft;
    // Changing the width of the text being typed, from the grip on one side of its editor.
    private TextSizing _typingSizing;
    private PdfRect _typingItemStart;
    private int _typingSide;
    private PdfRect _typingStart;
    private RichTextBox? _lineEditor;

    /// <summary>The look new text had when it was last applied to the draft being typed.</summary>
    private TextStyle? _draftLook;

    // A move or delete the page picture doesn't show yet: drawn over it until a picture made
    // after the change arrives.
    private readonly List<(PageItem Item, PdfRect From, PdfRect? To, int Version)> _held = [];
    private readonly Dictionary<int, int> _bitmapVersions = [];

    private static readonly IPen EditableLinePen = new Pen(new SolidColorBrush(Color.FromArgb(90, 60, 123, 217)), 1, new DashStyle([2, 2], 0));
    private static readonly IPen HoverLinePen = new Pen(new SolidColorBrush(Color.FromRgb(60, 123, 217)), 1.5);

    private bool IsEditingContent => Document?.Tool == EditorTool.EditContent;

    private IEnumerable<PageItem> LiveItems(DocumentViewModel doc, int page) =>
        Pages[page].Geometry.Rotate == 0 && doc.ItemsIfReady(page) is { } items
            ? items.Where(i => !doc.Session.EditOf(i).Deleted)
            : [];

    /// <summary>Text first (it sits on top of boxes); otherwise the smallest picture or graphic under the point.</summary>
    private PageItem? ItemAt(DocumentViewModel doc, Point p)
    {
        var page = PageAt(p);
        if (page < 0)
        {
            return null;
        }

        var items = LiveItems(doc, page).ToList();
        return items.LastOrDefault(i => i.IsText && ToView(page, doc.Session.BoundsOf(i)).Inflate(5).Contains(p))
            ?? items.Where(i => !i.IsText && ToView(page, doc.Session.BoundsOf(i)).Inflate(3).Contains(p))
                .MinBy(i => doc.Session.BoundsOf(i).Width * doc.Session.BoundsOf(i).Height);
    }

    // Grips: 0-3 corners (top left, top right, bottom right, bottom left), 4 and 5 the left and
    // right edges, 8 and 9 the top and bottom edges, 6 and 7 a line's start and end.
    private const int StartGrip = 6, EndGrip = 7, MoveGrip = 10;

    /// <summary>On the edge of text rather than in its words: pressing there moves it instead of typing.</summary>
    private bool OnTextBorder(DocumentViewModel doc, PageItem item, Point p) =>
        item.IsText && !ToView(item.PageIndex, doc.Session.BoundsOf(item)).Deflate(1).Contains(p);

    /// <summary>
    /// The grips an item has: text a move handle, its corners (a set width and height) and its
    /// sides (a set width, the height following its words); lines move by their ends, thin rules
    /// stretch along their length, everything else by its corners.
    /// </summary>
    private List<(Point P, int Code)> Grips(DocumentViewModel doc, PageItem item)
    {
        var page = item.PageIndex;
        if (item is AddedShape { IsLine: true } line)
        {
            var e = _endsPreview ?? doc.Session.EndsOf(line);
            return [(ViewPoint(page, e.Left, e.Bottom), StartGrip), (ViewPoint(page, e.Right, e.Top), EndGrip)];
        }

        var bounds = ReferenceEquals(item, _selectedItem) && _itemPreview is { } preview ? preview : doc.Session.BoundsOf(item);
        var r = ToView(page, bounds).Inflate(1.5);
        if (item.IsText)
        {
            if (!DocumentSession.CanSize(item))
            {
                return [(MoveGripAt(r), MoveGrip)];
            }

            return TextGrips(r);
        }

        if (!item.CanResize)
        {
            return [];
        }

        var (cx, cy) = ((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);

        if (IsRule(item))
        {
            return item.Bounds.Height <= item.Bounds.Width
                ? [(new Point(r.Left, cy), 4), (new Point(r.Right, cy), 5)]
                : [(new Point(cx, r.Top), 8), (new Point(cx, r.Bottom), 9)];
        }

        return [(r.TopLeft, 0), (r.TopRight, 1), (r.BottomRight, 2), (r.BottomLeft, 3)];
    }

    /// <summary>The grips of text, picked or being typed in: the move handle, its corners, its sides, its top and bottom.</summary>
    private static List<(Point P, int Code)> TextGrips(Rect r)
    {
        var (left, right) = SideGrips(r);
        var middle = (r.Left + r.Right) / 2;
        return [(TextMoveGripAt(r), MoveGrip), (r.TopLeft, 0), (r.TopRight, 1), (r.BottomRight, 2), (r.BottomLeft, 3), (left, 4), (right, 5), (new Point(middle, r.Top), 8), (new Point(middle, r.Bottom), 9)];
    }

    /// <summary>
    /// The width grips of wrapping text: a square on each side, a little outside the box so it
    /// never covers the words, level with the middle of the text. The same whether the text is
    /// picked or being typed in.
    /// </summary>
    private static (Point Left, Point Right) SideGrips(Rect text)
    {
        var gap = HandleSize / 2 + 4;
        var y = (text.Top + text.Bottom) / 2;
        return (new Point(text.Left - gap, y), new Point(text.Right + gap, y));
    }

    /// <summary>The move handle of text being typed, a group or a selection: just off its top-left corner, clear of the words and the width grips.</summary>
    private static Point MoveGripAt(Rect text) => new(text.Left - 10, text.Top - 10);

    /// <summary>The move handle of picked text: further out, clear of its top-left corner grip too.</summary>
    private static Point TextMoveGripAt(Rect text) => new(text.Left - 18, text.Top - 18);

    /// <summary>
    /// How text is sized once a grip has been dragged, as design tools do it: a side sets its width
    /// (the height follows its words), the top, bottom or a corner its height too.
    /// </summary>
    private static TextSizing SizingAfter(TextSizing was, int grip) => grip switch
    {
        0 or 1 or 2 or 3 => TextSizing.Fixed,
        4 or 5 => DocumentSession.SizingFor(false, DocumentSession.FitsHeight(was)),
        8 or 9 => DocumentSession.SizingFor(DocumentSession.FitsWidth(was), false),
        _ => was,
    };

    private static TextSizing SizingAfter(DocumentViewModel doc, PageItem item, int grip) => SizingAfter(doc.Session.SizingOf(item), grip);

    /// <summary>Whether text being typed or picked wraps to a set width: new text by how it was started, the rest as the page has it.</summary>
    private bool WrapsNow(DocumentViewModel doc, PageItem item) =>
        _editingDraft && ReferenceEquals(item, _editingLine) && item is AddedText draft ? !DocumentSession.FitsWidth(draft.Sizing) : doc.Session.Wraps(item);

    private const double MoveGripSize = 14;

    /// <summary>A small square with four arrows: drag it to move the text.</summary>
    private static void DrawMoveGrip(DrawingContext context, Point at, IPen pen)
    {
        var half = MoveGripSize / 2;
        context.DrawRectangle(Brushes.White, pen, new Rect(at.X - half, at.Y - half, MoveGripSize, MoveGripSize), 2, 2);
        var arrow = new Pen(pen.Brush, 1);
        var (x, y, a, h) = (at.X, at.Y, half - 3, 2.0);
        context.DrawLine(arrow, new Point(x - a, y), new Point(x + a, y));
        context.DrawLine(arrow, new Point(x, y - a), new Point(x, y + a));
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            var tip = new Point(x + dx * a, y + dy * a);
            context.DrawLine(arrow, tip, new Point(tip.X - dx * h + dy * h, tip.Y - dy * h + dx * h));
            context.DrawLine(arrow, tip, new Point(tip.X - dx * h - dy * h, tip.Y - dy * h - dx * h));
        }
    }

    private static bool OnGrip(Point p, Point grip, int code) =>
        Math.Abs(p.X - grip.X) <= (code == MoveGrip ? MoveGripSize / 2 + 1 : HandleSize) && Math.Abs(p.Y - grip.Y) <= (code == MoveGrip ? MoveGripSize / 2 + 1 : HandleSize);

    private static void DrawGrip(DrawingContext context, Point at, IPen pen)
    {
        var box = new Rect(at.X - HandleSize / 2, at.Y - HandleSize / 2, HandleSize, HandleSize);
        context.FillRectangle(Brushes.White, box);
        context.DrawRectangle(null, pen, box);
    }

    /// <summary>A line drawn by the file (a rule, an underline): thinner than 4 points one way.</summary>
    private static bool IsRule(PageItem item) => item is PageGraphic { IsAdded: false } && Math.Min(item.Bounds.Width, item.Bounds.Height) < 4;

    /// <summary>The grip of the selected item under the point.</summary>
    private int? ItemHandleAt(DocumentViewModel doc, Point p)
    {
        if (_selectedItem is not { } item)
        {
            return null;
        }

        foreach (var (grip, code) in Grips(doc, item))
        {
            if (OnGrip(p, grip, code))
            {
                return code;
            }
        }

        return null;
    }

    private static StandardCursorType GripCursor(int code) => code switch
    {
        0 or 2 => StandardCursorType.TopLeftCorner,
        1 or 3 => StandardCursorType.TopRightCorner,
        4 or 5 => StandardCursorType.SizeWestEast,
        MoveGrip => StandardCursorType.SizeAll,
        8 or 9 => StandardCursorType.SizeNorthSouth,
        _ => StandardCursorType.Cross,
    };

    /// <summary>
    /// Drawn from the model, not from the page picture: stretching a picture of them would distort them.
    /// A paragraph of the file's text is, once it rewraps; moved as it is, the page's own picture of it moves.
    /// </summary>
    private bool DrawsFromModel(DocumentViewModel doc, PageItem item, PdfRect? preview = null) => item switch
    {
        AddedText or AddedShape => true,
        TextParagraph p => doc.Session.Rewraps(p) || preview is { } b && Math.Abs(b.Width - doc.Session.BoundsOf(p).Width) > 0.5,
        TextLine l => doc.Session.InBox(l) || preview != null && _itemHandle >= 0 && ReferenceEquals(l, _selectedItem),
        _ => false,
    };

    /// <summary>Words and the spaces between them, each on its own, in order.</summary>
    private static IEnumerable<string> SplitKeepingSpaces(string text)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == ' ')
            {
                if (i > start)
                {
                    yield return text[start..i];
                }

                if (i < text.Length)
                {
                    yield return " ";
                }

                start = i + 1;
            }
        }
    }

    /// <summary>The distance between the lines of wrapping text being typed or drawn.</summary>
    private double LineStep(DocumentViewModel doc, PageItem item) =>
        _editingDraft && ReferenceEquals(item, _editingLine) ? doc.PageTextStyle.Size * DocumentSession.AddedLineSpacing : doc.Session.LineStepOf(item);

    /// <summary>
    /// In Edit: a faint outline round the text and pictures that can be edited, a stronger one
    /// under the pointer, grips on the selected item, and changes the page picture doesn't show yet.
    /// </summary>
    private void DrawEditableItems(DrawingContext context, DocumentViewModel doc, List<int> visible)
    {
        _held.RemoveAll(h => _bitmapVersions.GetValueOrDefault(h.Item.PageIndex) >= h.Version);
        foreach (var held in _held.Where(h => visible.Contains(h.Item.PageIndex)))
        {
            if (DrawsFromModel(doc, held.Item))
            {
                FillWhite(context, held.Item.PageIndex, held.From);
                if (!doc.Session.EditOf(held.Item).Deleted && (!held.Item.IsAdded || doc.Session.Added.Contains(held.Item)))
                {
                    DrawFromModel(context, doc, held.Item, doc.Session.BoundsOf(held.Item), null);
                }
            }
            else
            {
                DrawMoved(context, held.Item.PageIndex, held.From, held.To);
            }
        }

        if (_itemPreview is { } preview && _selectedItem is { } dragged)
        {
            if (DrawsFromModel(doc, dragged, preview))
            {
                FillWhite(context, dragged.PageIndex, _itemStart);
                DrawFromModel(context, doc, dragged, preview, _endsPreview);
            }
            else
            {
                DrawMoved(context, dragged.PageIndex, _itemStart, preview);
            }
        }

        foreach (var page in visible)
        {
            foreach (var item in LiveItems(doc, page))
            {
                var bounds = ReferenceEquals(item, _selectedItem) && _itemPreview is { } moving ? moving : doc.Session.BoundsOf(item);
                var r = ToView(page, bounds).Inflate(1.5);
                if (ReferenceEquals(item, _editingLine) && !_editingDraft)
                {
                    // The page still shows the old words under the box being typed into.
                    context.FillRectangle(Brushes.White, r);
                }
                else if (ReferenceEquals(item, _selectedItem) || ReferenceEquals(item, _hoverItem))
                {
                    if (item is not AddedShape { IsLine: true })
                    {
                        context.DrawRectangle(null, HoverLinePen, r);
                    }
                }
                else if (IsEditingContent && (item is not PageGraphic || item.IsAdded))
                {
                    context.DrawRectangle(null, EditableLinePen, r);
                }
            }
        }

        if (IsEditingContent && _selectedItem is { } selected && _editingLine == null)
        {
            foreach (var (grip, code) in Grips(doc, selected))
            {
                if (code == MoveGrip)
                {
                    DrawMoveGrip(context, grip, HoverLinePen);
                }
                else
                {
                    DrawGrip(context, grip, HoverLinePen);
                }
            }
        }
    }

    private void FillWhite(DrawingContext context, int page, PdfRect area) => context.FillRectangle(Brushes.White, ToView(page, area).Inflate(0.5));

    /// <summary>
    /// Draws added text or an added shape as it will be saved, at <paramref name="box"/>: text
    /// wrapped to the box's width under its top, a shape filling it (a line between its ends).
    /// </summary>
    private void DrawFromModel(DrawingContext context, DocumentViewModel doc, PageItem item, PdfRect box, PdfRect? ends)
    {
        var s = Scale;
        var page = item.PageIndex;
        var session = doc.Session;
        if (item.IsText)
        {
            // Piece by piece as the page will have them: their looks, alignment and spacing.
            var sizing = ReferenceEquals(item, _selectedItem) && _itemHandle >= 0 && _itemPreview != null ? SizingAfter(doc, item, _itemHandle) : (TextSizing?)null;
            foreach (var piece in session.PlacedPieces(item, box, sizing))
            {
                var look = piece.Style;
                var typeface = new Typeface(FontFamilyFor(look.Family), look.Italic ? FontStyle.Italic : FontStyle.Normal, look.Bold ? FontWeight.Bold : FontWeight.Normal);
                var text = new FormattedText(piece.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, Math.Max(1, look.DrawnSize * s), RichTextBox.BrushOf(look.Color));
                var spacing = look.WordSpacing + piece.Spread;

                var at = ViewPoint(page, piece.X, piece.Y + look.Rise);
                var reach = session.MeasureIn(item, piece.Text.TrimEnd(), look) + look.LetterSpacing * piece.Text.TrimEnd().Length + spacing * piece.Text.TrimEnd().Count(c => c == ' ');
                foreach (var (rise, thickness) in look.Lines())
                {
                    var tall = Math.Max(1, thickness * s);
                    context.FillRectangle(RichTextBox.BrushOf(look.Color), new Rect(at.X, at.Y - rise * s - tall / 2, reach * s, tall));
                }

                if (look.LetterSpacing == 0 && spacing == 0)
                {
                    context.DrawText(text, new Point(at.X, at.Y - text.Baseline));
                    continue;
                }

                // Spaced: letter by letter (or word by word), where the page puts them.
                var along = 0.0;
                foreach (var part in look.LetterSpacing != 0 ? piece.Text.Select(c => c.ToString()) : SplitKeepingSpaces(piece.Text))
                {
                    var bit = new FormattedText(part, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, Math.Max(1, look.Size * s), RichTextBox.BrushOf(look.Color));
                    context.DrawText(bit, new Point(at.X + along * s, at.Y - bit.Baseline));
                    along += session.MeasureIn(item, part, look) + look.LetterSpacing * part.Length + spacing * part.Count(c => c == ' ');
                }
            }

            return;
        }

        if (item is not AddedShape shape)
        {
            return;
        }

        var edit = session.EditOf(shape);
        var width = edit.StrokeWidth ?? shape.StrokeWidth;
        var stroke = edit.Stroke ?? shape.Stroke;
        var fill = edit.NoFill ? null : edit.Color ?? shape.Fill;
        IBrush? Brush(uint? c) => c is { } v ? new SolidColorBrush(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)) : null;
        var pen = Brush(stroke) is { } strokeBrush ? new Pen(strokeBrush, Math.Max(0.5, width * s)) : null;
        if (pen != null && edit.Dash is { } dash && dash != LineDash.Solid)
        {
            // Avalonia measures dashes in line widths; the page's pattern is in points.
            pen.DashStyle = new DashStyle(LineDashes.Pattern(dash, width).Select(d => d / width), 0);
        }
        if (shape.IsLine)
        {
            var e = ends ?? session.EndsOf(shape);
            if (pen == null)
            {
                return;
            }

            context.DrawLine(pen, ViewPoint(page, e.Left, e.Bottom), ViewPoint(page, e.Right, e.Top));
            if (shape.Kind == CommentKind.Arrow && CommentWriter.ArrowHead(e, width) is { } head)
            {
                var tip = ViewPoint(page, e.Right, e.Top);
                context.DrawLine(pen, ViewPoint(page, head.A.X, head.A.Y), tip);
                context.DrawLine(pen, ViewPoint(page, head.B.X, head.B.Y), tip);
            }

            return;
        }

        var inset = pen != null ? width / 2 : 0;
        var r = ToView(page, new PdfRect(box.Left + inset, box.Bottom + inset, box.Right - inset, box.Top - inset));
        if (shape.Kind == CommentKind.Ellipse)
        {
            context.DrawEllipse(Brush(fill), pen, r.Center, r.Width / 2, r.Height / 2);
        }
        else
        {
            context.DrawRectangle(Brush(fill), pen, r);
        }
    }

    /// <summary>
    /// Covers <paramref name="from"/> in white and draws what the page picture has there at
    /// <paramref name="to"/> (nothing for a delete).
    /// </summary>
    private void DrawMoved(DrawingContext context, int page, PdfRect from, PdfRect? to)
    {
        if (PageRect(page) is not { } pageRect || !_bitmaps.TryGetValue(page, out var cached))
        {
            return;
        }

        var source = ToView(page, from);
        context.FillRectangle(Brushes.White, source.Inflate(0.5));
        if (to is { } target)
        {
            var k = cached.Bitmap.Size.Width / pageRect.Width;
            var crop = new Rect((source.X - pageRect.X) * k, (source.Y - pageRect.Y) * k, source.Width * k, source.Height * k);
            context.DrawImage(cached.Bitmap, crop, ToView(page, target));
        }
    }

    /// <summary>Where the dragged item would go with the pointer at <paramref name="p"/>.</summary>
    private PdfRect DraggedBounds(Point p, bool shift)
    {
        var (dx, dy) = ((p.X - _dragStart.X) / Scale, -(p.Y - _dragStart.Y) / Scale);
        var r = _itemStart;
        if (_itemHandle < 0)
        {
            return new PdfRect(r.Left + dx, r.Bottom + dy, r.Right + dx, r.Top + dy);
        }

        // Never smaller than 4 points, but never thicker than it was: a thin rule stays thin. Text never narrower than 24.
        var (minW, minH) = (_selectedItem?.IsText == true ? 24 : Math.Min(4, r.Width), Math.Min(4, r.Height));
        if (_itemHandle is 4 or 5)
        {
            return _itemHandle == 4
                ? r with { Left = Math.Min(r.Left + dx, r.Right - Math.Max(minW, _selectedItem?.IsText == true ? 24 : 0)) }
                : r with { Right = Math.Max(r.Right + dx, r.Left + Math.Max(minW, _selectedItem?.IsText == true ? 24 : 0)) };
        }

        if (_itemHandle is 8 or 9)
        {
            return _itemHandle == 8 ? r with { Top = Math.Max(r.Top + dy, r.Bottom + minH) } : r with { Bottom = Math.Min(r.Bottom + dy, r.Top - minH) };
        }

        // A corner: the opposite corner stays put.
        var (left, right) = _itemHandle is 0 or 3 ? (Math.Min(r.Left + dx, r.Right - minW), r.Right) : (r.Left, Math.Max(r.Right + dx, r.Left + minW));
        var (bottom, top) = _itemHandle is 2 or 3 ? (Math.Min(r.Bottom + dy, r.Top - minH), r.Top) : (r.Bottom, Math.Max(r.Top + dy, r.Bottom + minH));

        // Pictures keep their proportions unless Shift is held (graphics the other way round).
        if (_selectedItem is PagePicture != shift && r.Width > 0.01 && r.Height > 0.01)
        {
            var k = Math.Max((right - left) / r.Width, (top - bottom) / r.Height);
            var (w, h) = (r.Width * k, r.Height * k);
            (left, right) = _itemHandle is 0 or 3 ? (r.Right - w, r.Right) : (r.Left, r.Left + w);
            (bottom, top) = _itemHandle is 2 or 3 ? (r.Top - h, r.Top) : (r.Bottom, r.Bottom + h);
        }

        return new PdfRect(left, bottom, right, top);
    }

    /// <summary>A line's ends with the dragged one at the pointer; Shift keeps it level, upright or at 45 degrees.</summary>
    private PdfRect DraggedEnds(Point p, bool shift)
    {
        var e = _itemEndsStart;
        var (x, y) = UserPoint(_dragPage, Clamp(p, PageRect(_dragPage)!.Value));
        var (fx, fy) = _itemHandle == StartGrip ? (e.Right, e.Top) : (e.Left, e.Bottom);
        if (shift)
        {
            var angle = Math.Round(Math.Atan2(y - fy, x - fx) / (Math.PI / 4)) * (Math.PI / 4);
            var length = Math.Sqrt((x - fx) * (x - fx) + (y - fy) * (y - fy));
            (x, y) = (fx + length * Math.Cos(angle), fy + length * Math.Sin(angle));
        }

        return _itemHandle == StartGrip ? e with { Left = x, Bottom = y } : e with { Right = x, Top = y };
    }

    private void PressEditContent(DocumentViewModel doc, Point p, PointerPressedEventArgs e)
    {
        CloseEditor(commit: true);
        var handle = ItemHandleAt(doc, p);
        var item = handle != null ? _selectedItem : ItemAt(doc, p);
        _selectedItem = item;
        if (item != null)
        {
            _itemHandle = handle is null or MoveGrip ? -1 : handle.Value;
            _pressToMove = handle == MoveGrip || OnTextBorder(doc, item, p);
            _itemStart = doc.Session.BoundsOf(item);
            _itemEndsStart = item is AddedShape { IsLine: true } line ? doc.Session.EndsOf(line) : default;
            _dragPage = item.PageIndex;
            _drag = Drag.Item;
            e.Pointer.Capture(this);
        }

        InvalidateVisual();
    }

    private void ReleaseEditContent(DocumentViewModel doc)
    {
        if (_selectedItem is not { } item)
        {
            return;
        }

        if (_endsPreview is { } ends && item is AddedShape line)
        {
            _endsPreview = null;
            _itemPreview = null;
            using (doc.Session.Undo.Group("Move"))
            {
                doc.Session.MoveEnds(line, ends);
                doc.CarryLinks(item.PageIndex, _itemStart, doc.Session.BoundsOf(item));
            }

            _held.Add((item, _itemStart, doc.Session.BoundsOf(item), doc.Session.ContentVersion));
        }
        else if (_itemPreview is { } sized && item.IsText && _itemHandle >= 0)
        {
            // A grip of text: a new width (and height, from a corner); the words rewrap in it.
            var sizing = SizingAfter(doc, item, _itemHandle);
            _itemPreview = null;
            doc.Session.ResizeText(item, sized, sizing);
            _held.Add((item, _itemStart, doc.Session.BoundsOf(item), doc.Session.ContentVersion));
            doc.ItemSettings?.Refresh();
        }
        else if (_itemPreview is { } bounds)
        {
            _itemPreview = null;
            using (doc.Session.Undo.Group("Move"))
            {
                doc.Session.MoveItem(item, bounds);
                doc.CarryLinks(item.PageIndex, _itemStart, bounds);
            }

            _held.Add((item, _itemStart, bounds, doc.Session.ContentVersion));
        }
        else if (!_dragMoved && item.IsText && !_pressToMove)
        {
            OpenTextEditor(doc, item, draft: false, at: _dragStart);
        }

        InvalidateVisual();
    }

    private void DeleteSelectedItem(DocumentViewModel doc)
    {
        if (_selectedItem is not { } item)
        {
            return;
        }

        var from = doc.Session.BoundsOf(item);
        using (doc.Session.Undo.Group("Delete"))
        {
            doc.DropLinks(item.PageIndex, from);
            doc.Session.DeleteItem(item);
        }

        _held.Add((item, from, null, doc.Session.ContentVersion));
        _selectedItem = null;
        InvalidateVisual();
    }

    private void NudgeSelectedItem(DocumentViewModel doc, double dx, double dy)
    {
        if (_selectedItem is not { } item)
        {
            return;
        }

        var from = doc.Session.BoundsOf(item);
        var to = new PdfRect(from.Left + dx, from.Bottom + dy, from.Right + dx, from.Top + dy);
        using (doc.Session.Undo.Group("Move"))
        {
            doc.Session.MoveItem(item, to);
            doc.CarryLinks(item.PageIndex, from, to);
        }

        _held.Add((item, from, to, doc.Session.ContentVersion));
        InvalidateVisual();
    }

    private static readonly IBrush OnPageSelection = new SolidColorBrush(Color.FromArgb(0x66, 0x3C, 0x7B, 0xD9));

    /// <summary>
    /// The caret for typing on the page: the text's own colour (the theme's would be white in
    /// dark mode, on a white page), or blue when the text is too pale to see on white.
    /// </summary>
    private static IBrush CaretBrushFor(Color text) =>
        new SolidColorBrush(0.299 * text.R + 0.587 * text.G + 0.114 * text.B > 170 ? Color.FromRgb(0x3C, 0x7B, 0xD9) : text);

    /// <summary>The box added text being typed is laid out in: its own (or, for new text, the draft's).</summary>
    private PdfRect TypingBox(DocumentViewModel doc, PageItem item) =>
        _editingDraft ? item.Bounds : doc.Session.EditOf(item).Bounds ?? item.Bounds;

    /// <summary>The page and the user-space box of the text being typed, if any: added text, a line of the file's text or a text box comment.</summary>
    private (int Page, PdfRect Box)? TypingArea()
    {
        if (Document is not { } doc)
        {
            return null;
        }

        if (_lineEditor != null && _editingLine is { } added && doc.Session.InBox(added))
        {
            // Text as wide as its words: its box is as wide as the editor's lines.
            var box = TypingBox(doc, added);
            return (added.PageIndex, WrapsNow(doc, added) ? box : box with { Right = box.Left + _lineEditor.Layout.Width });
        }

        if (_lineEditor != null && _editingLine is TextLine { Angle: 0 } line && Pages[line.PageIndex].Geometry.Rotate == 0)
        {
            return (line.PageIndex, doc.Session.BoundsOf(line));
        }

        if (_boxEditor != null && _boxDraft is { } draft && Pages[draft.PageIndex].Geometry.Rotate == 0)
        {
            return (draft.PageIndex, TextBoxLayout.Bounds(draft));
        }

        return null;
    }

    /// <summary>
    /// The whole box of the text being typed, on screen: the same box it has when picked, room to
    /// spare in a set height included, drawn as one outline with the same grips.
    /// </summary>
    private Rect? TypingFrame() => TypingFrameBox() is { } frame ? ToView(frame.Page, frame.Box) : null;

    /// <summary>The whole box of the text being typed, in the page's own units.</summary>
    private (int Page, PdfRect Box)? TypingFrameBox()
    {
        if (_boxEditor != null && _boxDraft is { } boxDraft)
        {
            return Pages[boxDraft.PageIndex].Geometry.Rotate == 0 && PageRect(boxDraft.PageIndex) != null ? (boxDraft.PageIndex, TextBoxLayout.Bounds(boxDraft)) : null;
        }

        if (Document is not { } doc || _lineEditor is not { } editor || _editingLine is not { } item)
        {
            return null;
        }

        if (!doc.Session.InBox(item))
        {
            // A line of the file's text: the box is its words, where the editor has them.
            return item is TextLine { Angle: 0 } && PageRect(item.PageIndex) is not null ? (item.PageIndex, ToUser(item.PageIndex, editor.Bounds.Deflate(RichTextBox.Pad))) : null;
        }

        if (TypingArea() is not { } area)
        {
            return null;
        }

        var (height, sizing, align) = (editor.Layout.Height, doc.Session.SizingOf(item), doc.Session.VAlignOf(item));
        var top = DocumentSession.AnchoredTop(area.Box, height, align);
        return (area.Page, DocumentSession.FitsHeight(sizing) ? area.Box with { Top = top, Bottom = top - height } : DocumentSession.SetHeightBox(area.Box, height, align).Box);
    }

    /// <summary>
    /// The grips of what is being typed in: the grips it has when picked (corners, sides, top and
    /// bottom, the move handle), for page text and text box comments alike.
    /// </summary>
    private List<(Point P, int Code)> TypingGrips()
    {
        if (_lineEditor != null && _editingLine is { } item)
        {
            if (TypingFrame() is not { } frame)
            {
                return [];
            }

            var r = frame.Inflate(1.5);
            return DocumentSession.CanSize(item) ? TextGrips(r) : [(MoveGripAt(r), MoveGrip)];
        }

        return _boxEditor != null && TypingFrame() is { } boxFrame ? TextGrips(boxFrame.Inflate(1.5)) : [];
    }

    private int? TypingGripAt(Point p)
    {
        foreach (var (grip, code) in TypingGrips())
        {
            if (OnGrip(p, grip, code))
            {
                return code;
            }
        }

        // The outline of text being typed moves it, as the outline of picked text does.
        if (TypingFrame() is { } frame && frame.Inflate(5).Contains(p) && !frame.Deflate(2).Contains(p))
        {
            return MoveGrip;
        }

        return null;
    }

    private void DrawTypingGrips(DrawingContext context)
    {
        // A text box comment being typed is yellow, as it is when picked; page text blue.
        var (framePen, gripPen) = _boxEditor != null ? (CommentSelectedPen, CommentGripPen) : (HoverLinePen, HoverLinePen);
        if (TypingFrame() is { } frame)
        {
            context.DrawRectangle(null, framePen, frame.Inflate(1.5));
        }

        foreach (var (grip, code) in TypingGrips())
        {
            if (code == MoveGrip)
            {
                DrawMoveGrip(context, grip, gripPen);
            }
            else
            {
                DrawGrip(context, grip, gripPen);
            }
        }
    }

    /// <summary>
    /// Drags a grip of what is being typed in, as the same grip of picked text drags: a side sets
    /// the width, the top or bottom the height, a corner both, the move handle or outline moves it.
    /// The words relayout as it goes, and typing carries on.
    /// </summary>
    private void DragTypingGrip(Point p)
    {
        if (Document is not { } doc || TypingArea() is not { } area || PageRect(area.Page) is not { } pageRect)
        {
            return;
        }

        var page = ToUser(area.Page, pageRect);
        var r = _typingStart;
        var box = GripDragged(r, _typingSide, (p.X - _dragStart.X) / Scale, -(p.Y - _dragStart.Y) / Scale, page);
        if (_boxDraft is { } boxDraft && _boxEditor != null)
        {
            // Moved, its own box goes as far as the outline did; resized, it takes the dragged box.
            var start = _typingItemStart;
            var (mx, my) = (box.Left - r.Left, box.Top - r.Top);
            boxDraft.Rect = _typingSide == MoveGrip ? new PdfRect(start.Left + mx, start.Bottom + my, start.Right + mx, start.Top + my) : box;
            boxDraft.Sizing = _typingSide == MoveGrip ? _typingSizing : SizingAfter(_typingSizing, _typingSide);
            InvalidateArrange();
            InvalidateVisual();
            return;
        }

        if (_lineEditor is not { } editor || _editingLine is not { } item)
        {
            return;
        }

        var sizing = _typingSide == MoveGrip ? _typingSizing : SizingAfter(_typingSizing, _typingSide);
        if (_editingDraft && item is AddedText draft)
        {
            _editingLine = draft with { Bounds = box, Sizing = sizing };
        }
        else if (_typingSide == MoveGrip)
        {
            // Moved as the picked item moves: its own box, by as far as the outline went.
            var start = _typingItemStart;
            doc.Session.MoveItem(item, new PdfRect(start.Left + box.Left - r.Left, start.Bottom + box.Top - r.Top, start.Right + box.Left - r.Left, start.Top + box.Top - r.Top), (item, _dragStart));
        }
        else
        {
            doc.Session.ResizeText(item, box, sizing, "Resize", (item, _dragStart));
        }

        editor.Relayout();
        InvalidateArrange();
        InvalidateVisual();
    }

    /// <summary>
    /// A box with one grip dragged by (<paramref name="dx"/>, <paramref name="dy"/>) points, as text's
    /// grips drag: the move handle moves it, a side, the top or bottom moves that edge, a corner two.
    /// It stays on the page and never gets narrower than 24 points or shorter than 4.
    /// </summary>
    private static PdfRect GripDragged(PdfRect r, int grip, double dx, double dy, PdfRect page) => grip switch
    {
        MoveGrip => MovedWithin(r, dx, dy, page),
        4 => r with { Left = Math.Clamp(r.Left + dx, page.Left, r.Right - 24) },
        5 => r with { Right = Math.Clamp(r.Right + dx, r.Left + 24, page.Right) },
        8 => r with { Top = Math.Clamp(r.Top + dy, r.Bottom + 4, page.Top) },
        9 => r with { Bottom = Math.Clamp(r.Bottom + dy, page.Bottom, r.Top - 4) },
        _ => new PdfRect(
            grip is 0 or 3 ? Math.Clamp(r.Left + dx, page.Left, r.Right - 24) : r.Left,
            grip is 2 or 3 ? Math.Clamp(r.Bottom + dy, page.Bottom, r.Top - 4) : r.Bottom,
            grip is 1 or 2 ? Math.Clamp(r.Right + dx, r.Left + 24, page.Right) : r.Right,
            grip is 0 or 1 ? Math.Clamp(r.Top + dy, r.Bottom + 4, page.Top) : r.Top),
    };

    /// <summary>A grip or the outline of what is being typed in, pressed: dragged as when picked, then typing carries on.</summary>
    private bool StartTypingGrip(DocumentViewModel doc, Point p, int grip, PointerPressedEventArgs e)
    {
        if ((TypingFrameBox() ?? TypingArea()) is not { } typing)
        {
            return false;
        }

        _drag = Drag.TypingWidth;
        _dragStart = p;
        _dragMoved = false;
        _typingSide = grip;
        _typingStart = typing.Box;
        _typingSizing = _editingLine is { } typedItem ? doc.Session.SizingOf(typedItem) : _boxDraft?.Sizing ?? TextSizing.AutoWidth;
        _typingItemStart = _editingLine is { } held ? (_editingDraft ? typing.Box : doc.Session.BoundsOf(held)) : _boxDraft?.Rect ?? typing.Box;
        e.Pointer.Capture(this);
        e.Handled = true;
        return true;
    }

    /// <summary><paramref name="r"/> moved by (<paramref name="dx"/>, <paramref name="dy"/>), kept on the page.</summary>
    private static PdfRect MovedWithin(PdfRect r, double dx, double dy, PdfRect page)
    {
        var left = Math.Clamp(r.Left + dx, page.Left, Math.Max(page.Left, page.Right - r.Width));
        var top = Math.Clamp(r.Top + dy, Math.Min(page.Top, page.Bottom + r.Height), page.Top);
        return new PdfRect(left, top - r.Height, left + r.Width, top);
    }

    /// <summary>
    /// Opens the editor on text: one line for a line of the file's text, wrapping lines for
    /// added text. A draft is new text, put on the page only once it has words.
    /// </summary>
    /// <param name="at">Where the words were clicked: wrapping text puts the caret there.</param>
    private void OpenTextEditor(DocumentViewModel doc, PageItem item, bool draft, Point? at = null)
    {
        CloseEditor(commit: true);
        var s = Scale;
        var style = draft ? doc.PageTextStyle : doc.Session.StyleOf(item);
        var multi = doc.Session.InBox(item);
        var color = Color.FromRgb((byte)(style.Color >> 16), (byte)(style.Color >> 8), (byte)style.Color);
        var box = new RichTextBox(draft ? [new StyledRun("", style)] : doc.Session.RunsOf(item), s, draft ? [doc.PageParagraph] : doc.Session.ParagraphsOf(item))
        {
            CaretBrush = CaretBrushFor(color),
            SelectionBrush = OnPageSelection,
            // One outline for the box, drawn by the canvas with its grips; a turned line's editor draws its own.
            BorderBrush = item is TextLine { Angle: not 0 } ? HoverLinePen.Brush : null,
            // Laid out as the page will have it, so what is typed looks as it will.
            // Text as wide as its words lays out unwrapped; a side grip dragged while typing gives it a width.
            LayOut = (runs, paragraphs) => _editingLine is { } typed && (ReferenceEquals(typed, item) || _editingDraft)
                ? doc.Session.LayOutTyped(typed, runs, paragraphs, WrapsNow(doc, typed) ? TypingBox(doc, typed).Width : null)
                : doc.Session.LayOutTyped(item, runs, paragraphs, doc.Session.Wraps(item) ? TypingBox(doc, item).Width : null),
        };

        box.TextChanged += (_, _) => InvalidateArrange();
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            // As in Word, Enter starts a paragraph and Shift+Enter a line; Ctrl+Enter finishes, Escape leaves the words as they were.
            // On the way down, before the text box takes Enter as a new paragraph.
            if (e.Key == Key.Escape || (e.Key == Key.Enter && e.KeyModifiers == PlatformKeys.Command))
            {
                CloseLineEditor(commit: e.Key == Key.Enter);
                Focus();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Losing the focus finishes the text, but only after the click that took it is handled:
        // a press on one of the editor's grips resizes it and gives the focus back.
        box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_lineEditor == box && !box.IsFocused && _drag != Drag.TypingWidth && !FocusInPanel() && !(_barPressed && _barTyping))
            {
                var typed = LeftForElsewhere ? EditorPick(box, item.PageIndex, wholeIfEmpty: false) : null;
                CloseLineEditor(commit: true);
                KeepTypedPick(typed);
            }
        }, DispatcherPriority.Background);
        if (!draft)
        {
            _selectedItem = item;
        }

        AddLinking(box);
        box.LooksChanged += (_, _) => { InvalidateArrange(); doc.ItemSettings?.Refresh(); doc.RefreshNewText(); };
        box.PropertyChanged += (_, e) =>
        {
            if ((e.Property == RichTextBox.SelectionStartProperty || e.Property == RichTextBox.SelectionEndProperty) && box.IsFocused)
            {
                doc.ItemSettings?.Refresh();
                doc.RefreshNewText();
            }
        };
        _draftLook = draft ? style : null;
        doc.Typing = new TypingLooks(box, draft ? null : item, () => Dispatcher.UIThread.Post(() => BackToTyping(box), DispatcherPriority.Input));
        _editingLine = item;
        _editingDraft = draft;
        _lineEditor = box;
        VisualChildren.Add(box);
        LogicalChildren.Add(box);
        InvalidateArrange();
        InvalidateVisual();
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            if (multi)
            {
                box.CaretIndex = at is { } clicked && CaretAt(box, clicked) is { } index ? index : box.Text?.Length ?? 0;
            }
            else
            {
                box.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    /// <summary>
    /// Whether the focus went to the Properties panel (or a list or colour picker it opened): new
    /// text keeps being typed while its look is set there, and a click on the page finishes it.
    /// </summary>
    private bool FocusInPanel()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        return focused != null
            && (focused.FindAncestorOfType<PDFinium.App.Views.PropertiesPanel>(includeSelf: true) != null
                || focused.FindAncestorOfType<PDFinium.App.Views.CommentsPanel>(includeSelf: true) != null
                || TopLevel.GetTopLevel(focused) is Avalonia.Controls.Primitives.PopupRoot);
    }

    /// <summary>New text being typed takes the look picked for it, and the focus comes back to it.</summary>
    private void RestyleDraft()
    {
        if (_lineEditor is not { } box || !_editingDraft || Document is not { } doc)
        {
            return;
        }

        // What changed in the look for new text reaches the picked words, or all of them; the rest of each look stays.
        var style = doc.PageTextStyle;
        var was = _draftLook ?? style;
        _draftLook = style;
        if (style == was)
        {
            return;
        }

        box.Restyle(s => s with
        {
            Family = style.Family != was.Family ? style.Family : s.Family,
            Size = Math.Abs(style.Size - was.Size) > 0.001 ? style.Size : s.Size,
            Bold = style.Bold != was.Bold ? style.Bold : s.Bold,
            Italic = style.Italic != was.Italic ? style.Italic : s.Italic,
            Color = style.Color != was.Color ? style.Color : s.Color,
            LetterSpacing = style.LetterSpacing != was.LetterSpacing ? style.LetterSpacing : s.LetterSpacing,
            WordSpacing = style.WordSpacing != was.WordSpacing ? style.WordSpacing : s.WordSpacing,
            Underline = style.Underline != was.Underline ? style.Underline : s.Underline,
            Strike = style.Strike != was.Strike ? style.Strike : s.Strike,
            Script = style.Script != was.Script ? style.Script : s.Script,
        }, all: box.Range.From == box.Range.To);
        var color = Color.FromRgb((byte)(style.Color >> 16), (byte)(style.Color >> 8), (byte)style.Color);
        box.CaretBrush = CaretBrushFor(color);
        InvalidateArrange();
        InvalidateVisual();
        BackToTyping(box);
    }

    /// <summary>Back to typing after a look is picked in the panel, unless a size is being typed or a colour dragged there.</summary>
    /// <summary>After a setting is picked in a panel, back to typing the text box (not out of a number box or an open list).</summary>
    private void BackToBox(PlainTypingBox box)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (_boxEditor == box && focused != box && focused?.FindAncestorOfType<NumericUpDown>(includeSelf: true) == null
            && focused?.FindAncestorOfType<TextBox>(includeSelf: true) == null
            && (focused == null || TopLevel.GetTopLevel(focused) is not Avalonia.Controls.Primitives.PopupRoot))
        {
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Input);
        }
    }

    private void BackToTyping(RichTextBox box)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (_lineEditor == box && focused?.FindAncestorOfType<NumericUpDown>(includeSelf: true) == null && (focused == null || TopLevel.GetTopLevel(focused) is not Avalonia.Controls.Primitives.PopupRoot))
        {
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Input);
        }
    }

    /// <summary>The Properties panel's way to the looks of words being typed.</summary>
    private sealed class TypingLooks(RichTextBox box, PageItem? item, Action refocus) : ViewModels.ITypingLooks
    {
        public PageItem? Item => item;

        public TextStyle Look => box.LookHere;

        public void Restyle(Func<TextStyle, TextStyle> change)
        {
            box.Restyle(change, all: box.Range.From == box.Range.To);
            refocus();
        }

        public ParagraphStyle Paragraph => box.ParagraphHere;

        public void SetParagraphs(Func<ParagraphStyle, ParagraphStyle> change)
        {
            box.SetParagraphs(change);
            refocus();
        }

        public void Relayout()
        {
            box.Relayout();
            refocus();
        }
    }

    /// <summary>The place in an editor's words under a point of this canvas.</summary>
    private int? CaretAt(ITypingBox box, Point point)
    {
        var control = (Control)box;
        control.UpdateLayout();
        return this.TranslatePoint(point, control) is { } local ? box.PositionAt(local) : null;
    }

    /// <summary>
    /// Puts the editor where the words are on the page: its words' first baseline on theirs, and
    /// for wrapping text its sides on the box they wrap in. A turned line's editor turns with it.
    /// </summary>
    private void ArrangeTyping(DocumentViewModel doc, PageItem item, RichTextBox editor)
    {
        var s = Scale;
        var page = item.PageIndex;
        var layout = editor.Layout;
        editor.Measure(Size.Infinity);
        var size = editor.DesiredSize;
        var pad = RichTextBox.Pad;
        if (doc.Session.InBox(item))
        {
            var box = TypingBox(doc, item);
            var (x, top) = doc.Session.TypingOrigin(item, box, layout);
            var corner = ViewPoint(page, x, top);
            var left = ViewPoint(page, box.Left, box.Top).X;
            var wide = WrapsNow(doc, item) ? Math.Max(size.Width, (box.Width * s) + (2 * pad) - (corner.X - left)) : size.Width;
            editor.Arrange(new Rect(corner.X - pad, corner.Y - pad, wide, size.Height));
            return;
        }

        // A line of the file's text: its first baseline stays where it is (or where its move grip took it).
        var (lineX, lineTop) = doc.Session.TypingOrigin(item, null, layout);
        var first = layout.Lines.Count > 0 ? layout.Lines[0].Baseline : 0;

        var origin = ViewPoint(page, lineX, lineTop - first);
        var rect = new Rect(origin.X - pad, origin.Y - pad - (first * s), size.Width, size.Height);
        if (item is TextLine { Angle: not 0 } turned)
        {
            editor.RenderTransformOrigin = new RelativePoint(pad, pad + (first * s), RelativeUnit.Absolute);
            editor.RenderTransform = new RotateTransform(-turned.Angle);
        }

        editor.Arrange(rect);
    }

    private void CloseLineEditor(bool commit)
    {
        if (_lineEditor is not { } editor || _editingLine is not { } item || Document is not { } doc)
        {
            return;
        }

        var draft = _editingDraft;
        _lineEditor = null;
        _editingLine = null;
        _editingDraft = false;
        _draftLook = null;
        doc.Typing = null;
        VisualChildren.Remove(editor);
        LogicalChildren.Remove(editor);
        var text = editor.Text ?? "";
        var runs = TrimEnd(editor.Runs);
        var paragraphs = editor.Paragraphs.Take(TextBreaks.Paragraphs(string.Concat(runs.Select(r => r.Text)))).ToList();
        if (commit && draft)
        {
            if (text.Trim().Length > 0)
            {
                var b = item.Bounds;
                var sizing = (item as AddedText)?.Sizing ?? TextSizing.AutoHeight;
                doc.AddPageText(item.PageIndex, b.Left, b.Top, b.Width, runs, paragraphs, sizing, DocumentSession.FitsHeight(sizing) ? null : b.Height);
            }
        }
        else if (commit && doc.Session.InBox(item) && text.Trim().Length == 0)
        {
            doc.Session.DeleteItem(item);
            _selectedItem = null;
        }
        else if (commit)
        {
            using (doc.Session.Undo.Group("Edit text"))
            {
                // Words in one look, the one they had, and paragraphs as they were: just new words, so they keep the file's own font where they can.
                if (runs.Count == 1 && runs[0].Style == doc.Session.StyleOf(item) && !doc.Session.IsMixed(item) && paragraphs.SequenceEqual(doc.Session.ParagraphsOf(item)))
                {
                    doc.Session.EditText(item, text);
                }
                else
                {
                    doc.Session.EditRuns(item, Tidy(editor.Runs), paragraphs: paragraphs);
                }
            }
        }

        doc.ItemSettings?.Refresh();
        InvalidateVisual();
    }

    private static List<StyledRun> Tidy(IReadOnlyList<StyledRun> runs) => DocumentSession.Tidy(runs);

    /// <summary>Runs without the spaces and line breaks after the last word.</summary>
    private static List<StyledRun> TrimEnd(IReadOnlyList<StyledRun> runs)
    {
        var trimmed = Tidy(runs);
        while (trimmed.Count > 0 && trimmed[^1].Text.TrimEnd() is var t && t.Length < trimmed[^1].Text.Length)
        {
            if (t.Length == 0)
            {
                trimmed.RemoveAt(trimmed.Count - 1);
            }
            else
            {
                trimmed[^1] = trimmed[^1] with { Text = t };
                break;
            }
        }

        return trimmed.Count > 0 ? trimmed : [.. runs.Take(1)];
    }

    private IEnumerable<Comment> Images() =>
        Document!.Session.Comments.Where(c => c.IsImage && !c.IsReply && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    private Comment? ImageAt(Point p) => Images().LastOrDefault(c => ToView(c.PageIndex, c.Rect).Contains(p));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageData, Bitmap> Decoded = [];

    /// <summary>A picture ready to draw, decoded once.</summary>
    internal static Bitmap? BitmapOf(ImageData image)
    {
        if (Decoded.TryGetValue(image, out var cached))
        {
            return cached;
        }

        Bitmap? bitmap = null;
        if (image.Jpeg != null)
        {
            try
            {
                bitmap = new Bitmap(new MemoryStream(image.Jpeg));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return null;
            }
        }
        else if (image.Rgba is { } rgba)
        {
            var writeable = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using (var buffer = writeable.Lock())
            {
                for (var y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(rgba, y * image.Width * 4, buffer.Address + y * buffer.RowBytes, image.Width * 4);
                }
            }

            bitmap = writeable;
        }

        if (bitmap != null)
        {
            Decoded.AddOrUpdate(image, bitmap);
        }

        return bitmap;
    }

    /// <summary>All of them, or just <paramref name="only"/>.</summary>
    private static IEnumerable<Comment> Only(Comment? only, IEnumerable<Comment> all) => only != null ? [only] : all;

    /// <summary>Pictures, upright in the page's own space (so they turn with a rotated page, as in the saved file).</summary>
    private void DrawImages(DrawingContext context, DocumentViewModel doc, List<int> visible, Comment? only = null)
    {
        var s = Scale;
        foreach (var c in Only(only, Images()).Where(c => visible.Contains(c.PageIndex)))
        {
            var size = new Size((c.Rect.Right - c.Rect.Left) * s, (c.Rect.Top - c.Rect.Bottom) * s);
            using (context.PushTransform(BoxTransform(c)))
            using (context.PushOpacity(c.Resolved ? 0.5 : 1))
            {
                if (c.Image is { } image && BitmapOf(image) is { } bitmap)
                {
                    context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(size));
                }
                else
                {
                    context.DrawRectangle(Brushes.WhiteSmoke, new Pen(Brushes.Gray, 1), new Rect(size));
                }
            }

            if (ReferenceEquals(doc.SelectedComment, c))
            {
                context.DrawRectangle(null, MarkupSelectedPen, ToView(c.PageIndex, c.Rect).Inflate(1));
                foreach (var h in Handles(c))
                {
                    context.DrawRectangle(Brushes.White, new Pen(MarkupSelectedPen.Brush, 1.2), new Rect(h.X - 4, h.Y - 4, 8, 8));
                }
            }
        }
    }

    private static readonly IBrush LinkFill = new SolidColorBrush(Color.FromArgb(0x22, 0x1E, 0x6F, 0xD9));
    private static readonly Pen LinkPen = new(new SolidColorBrush(Color.FromRgb(0x1E, 0x6F, 0xD9)), 1, new DashStyle([4, 3], 0));

    private IEnumerable<Comment> Links() =>
        Document!.Session.Comments.Where(c => c.IsLink && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    /// <summary>The link under the pointer: on one of its lines, for linked words.</summary>
    private Comment? LinkAt(Point p) => Links().LastOrDefault(c => LinkBoxes(c).Any(r => r.Contains(p)));

    /// <summary>Where a link is live on screen: each line of linked words, or its whole area.</summary>
    private IEnumerable<Rect> LinkBoxes(Comment c) =>
        c.Quads.Count > 0 ? c.Quads.Select(q => ToView(c.PageIndex, q).Inflate(new Thickness(0, 1))) : [ToView(c.PageIndex, c.Rect)];

    /// <summary>Links show as blue boxes while the Link tool is on, or when one is picked; otherwise they are invisible, as on paper.</summary>
    private void DrawLinks(DrawingContext context, DocumentViewModel doc, List<int> visible)
    {
        var showAll = doc.Tool == EditorTool.Link;
        foreach (var c in Links().Where(c => visible.Contains(c.PageIndex)))
        {
            var selected = ReferenceEquals(doc.SelectedComment, c);
            if (!showAll && !selected)
            {
                continue;
            }

            var r = ToView(c.PageIndex, c.Rect);
            foreach (var box in LinkBoxes(c))
            {
                context.DrawRectangle(LinkFill, LinkPen, box);
            }

            if (selected)
            {
                context.DrawRectangle(null, MarkupSelectedPen, r.Inflate(1));
                foreach (var h in Handles(c))
                {
                    context.DrawRectangle(Brushes.White, new Pen(MarkupSelectedPen.Brush, 1.2), new Rect(h.X - 4, h.Y - 4, 8, 8));
                }
            }
        }
    }

    private static readonly IBrush RedactFill = new SolidColorBrush(Color.FromArgb(0x40, 0xD3, 0x2F, 0x2F));
    private static readonly Pen RedactPen = new(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)), 1.2);
    private static readonly Pen RedactSelectedPen = new(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)), 2.5);

    /// <summary>The redaction mark under the pointer.</summary>
    private PDFinium.Core.RedactionMark? RedactionMarkAt(Point p) =>
        Document!.Session.RedactionMarks.LastOrDefault(m => m.PageIndex >= 0 && m.PageIndex < _pageTops.Length && ToView(m.PageIndex, m.Area).Contains(p));

    /// <summary>Areas marked for redaction: red boxes, always shown until they are applied.</summary>
    private void DrawRedactionMarks(DrawingContext context, DocumentViewModel doc, List<int> visible)
    {
        foreach (var m in doc.Session.RedactionMarks.Where(m => visible.Contains(m.PageIndex)))
        {
            var selected = m == doc.SelectedRedaction;
            context.DrawRectangle(RedactFill, selected ? RedactSelectedPen : RedactPen, ToView(m.PageIndex, m.Area));
        }
    }

    /// <summary>Follows a link: to its page here, or to its web address in the browser.</summary>
    private void Follow(DocumentViewModel doc, Comment link)
    {
        doc.SelectComment(null);
        doc.FollowLink(link);
    }

    private IEnumerable<Comment> Shapes() =>
        Document!.Session.Comments.Where(c => c.IsShape && !c.IsReply && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    private Point ViewPoint(int page, double x, double y) => ToView(page, new PdfRect(x, y, x, y)).TopLeft;

    private (double X, double Y) UserPoint(int page, Point p)
    {
        var r = ToUser(page, new Rect(p, new Size(0, 0)));
        return (r.Left, r.Bottom);
    }

    private static IBrush BrushOf(uint rgb) => new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    /// <summary>One shape in view space, its outline inside its box as the saved appearance draws it.</summary>
    private void DrawShape(DrawingContext context, CommentKind kind, int page, PdfRect rect, PdfRect ends, double width, uint color)
    {
        var s = Scale;
        var w = width * s;
        var pen = new Pen(BrushOf(color), Math.Max(0.5, w), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (kind)
        {
            case CommentKind.Whiteout:
                context.FillRectangle(Brushes.White, ToView(page, rect));
                break;
            case CommentKind.Rectangle:
                context.DrawRectangle(null, pen, ToView(page, rect).Deflate(w / 2));
                break;
            case CommentKind.Ellipse:
                var r = ToView(page, rect).Deflate(w / 2);
                context.DrawEllipse(null, pen, r.Center, Math.Max(0.5, r.Width / 2), Math.Max(0.5, r.Height / 2));
                break;
            default:
                var end = ViewPoint(page, ends.Right, ends.Top);
                context.DrawLine(pen, ViewPoint(page, ends.Left, ends.Bottom), end);
                if (kind == CommentKind.Arrow && CommentWriter.ArrowHead(ends, width) is { } head)
                {
                    context.DrawLine(pen, ViewPoint(page, head.A.X, head.A.Y), end);
                    context.DrawLine(pen, ViewPoint(page, head.B.X, head.B.Y), end);
                }

                break;
        }
    }

    /// <summary>
    /// Freehand strokes in view space, smoothed as they are saved, with round ends. See-through
    /// ink is drawn as one layer, so where a stroke crosses itself it doesn't get darker.
    /// </summary>
    private static void DrawInk(DrawingContext context, IReadOnlyList<IReadOnlyList<Point>> strokes, double width, uint color, double opacity)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            foreach (var stroke in strokes)
            {
                var path = Ink.Smooth([.. stroke.Select(pt => (pt.X, pt.Y))]);
                g.BeginFigure(new Point(path.Start.X, path.Start.Y), false);
                foreach (var (c1, c2, end) in path.Curves)
                {
                    g.CubicBezierTo(new Point(c1.X, c1.Y), new Point(c2.X, c2.Y), new Point(end.X, end.Y));
                }

                g.EndFigure(false);
            }
        }

        var pen = new Pen(BrushOf(color), Math.Max(0.5, width), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushOpacity(opacity))
        {
            context.DrawGeometry(null, pen, geometry);
        }
    }

    /// <summary>The colour of the page as drawn at a point, or null off the pages (or before a page is drawn).</summary>
    private uint? ColorAt(Point p)
    {
        var page = PageAt(p);
        if (page < 0 || PageRect(page) is not { } r || !_bitmaps.TryGetValue(page, out var drawn) || drawn.Bitmap is not WriteableBitmap bitmap)
        {
            return null;
        }

        var size = bitmap.PixelSize;
        var x = Math.Clamp((int)((p.X - r.X) / r.Width * size.Width), 0, size.Width - 1);
        var y = Math.Clamp((int)((p.Y - r.Y) / r.Height * size.Height), 0, size.Height - 1);
        using var frame = bitmap.Lock();
        var bgra = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(frame.Address + y * frame.RowBytes + x * 4, bgra, 0, 4);
        return (uint)(bgra[2] << 16 | bgra[1] << 8 | bgra[0]);
    }

    private void DrawShapes(DrawingContext context, DocumentViewModel doc, List<int> visible, Comment? only = null)
    {
        foreach (var c in Only(only, Shapes()).Where(c => visible.Contains(c.PageIndex)))
        {
            using (context.PushOpacity(c.Resolved && c.Kind != CommentKind.Whiteout ? 0.5 : 1))
            {
                if (c.IsInk)
                {
                    DrawInk(context, [.. c.InkPaths().Select(s => (IReadOnlyList<Point>)[.. s.Select(pt => ViewPoint(c.PageIndex, pt.X, pt.Y))])], c.LineWidth * Scale, c.Color, c.Opacity);
                }
                else
                {
                    DrawShape(context, c.Kind, c.PageIndex, c.Rect, c.Ends, c.LineWidth, c.Color);
                }
            }

            if (ReferenceEquals(doc.SelectedComment, c))
            {
                if (!c.IsLine)
                {
                    context.DrawRectangle(null, MarkupSelectedPen, ToView(c.PageIndex, c.Rect).Inflate(1));
                }

                foreach (var h in Handles(c))
                {
                    context.DrawRectangle(Brushes.White, new Pen(MarkupSelectedPen.Brush, 1.2), new Rect(h.X - 4, h.Y - 4, 8, 8));
                }
            }
        }
    }

    /// <summary>The shape being drawn, from where the drag began to the pointer.</summary>
    private void DrawShapePreview(DrawingContext context, DocumentViewModel doc)
    {
        if (doc.Tool == EditorTool.RedactArea && PageRect(_dragPage) is not null)
        {
            context.DrawRectangle(RedactFill, RedactPen, ToView(_dragPage, Upright(DrawnShape(_dragStart, _shapeEnd))));
            return;
        }

        if (ShapeKind(doc.Tool) is not { } kind || PageRect(_dragPage) is null)
        {
            return;
        }

        var drawn = DrawnShape(_dragStart, _shapeEnd);
        var line = kind is CommentKind.Line or CommentKind.Arrow;
        var rect = line ? drawn : new PdfRect(Math.Min(drawn.Left, drawn.Right), Math.Min(drawn.Bottom, drawn.Top), Math.Max(drawn.Left, drawn.Right), Math.Max(drawn.Bottom, drawn.Top));
        if (kind == CommentKind.Link)
        {
            context.DrawRectangle(LinkFill, LinkPen, ToView(_dragPage, rect));
            return;
        }

        if (kind == CommentKind.Whiteout)
        {
            context.FillRectangle(Brushes.White, ToView(_dragPage, rect));
            context.DrawRectangle(null, MarkupSelectedPen, ToView(_dragPage, rect));
            return;
        }

        if (doc.IsPageShapeTool)
        {
            DrawShape(context, kind, _dragPage, rect, drawn, doc.PageShapeWidth, doc.PageShapeColor);
        }
        else
        {
            DrawShape(context, kind, _dragPage, rect, drawn, doc.ShapeWidth, doc.ShapeColor);
        }
    }

    private static CommentKind? ShapeKind(EditorTool tool) => tool switch
    {
        EditorTool.Rectangle => CommentKind.Rectangle,
        EditorTool.Ellipse => CommentKind.Ellipse,
        EditorTool.Line => CommentKind.Line,
        EditorTool.Arrow => CommentKind.Arrow,
        EditorTool.Whiteout => CommentKind.Whiteout,
        EditorTool.PageRectangle => CommentKind.Rectangle,
        EditorTool.PageEllipse => CommentKind.Ellipse,
        EditorTool.PageLine => CommentKind.Line,
        EditorTool.PageArrow => CommentKind.Arrow,
        EditorTool.Link => CommentKind.Link,
        _ => null,
    };

    private static PdfRect Upright(PdfRect r) =>
        new(Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top));

    /// <summary>The drag in page space: start at (Left, Bottom), end at (Right, Top).</summary>
    private PdfRect DrawnShape(Point from, Point to)
    {
        var page = PageRect(_dragPage)!.Value;
        var (x1, y1) = UserPoint(_dragPage, Clamp(from, page));
        var (x2, y2) = UserPoint(_dragPage, Clamp(to, page));
        return new PdfRect(x1, y1, x2, y2);
    }

    /// <summary>Where a selected shape's grips are: its four corners, or a line's two ends.</summary>
    private List<Point> Handles(Comment c)
    {
        if (c.IsLine)
        {
            return [ViewPoint(c.PageIndex, c.Ends.Left, c.Ends.Bottom), ViewPoint(c.PageIndex, c.Ends.Right, c.Ends.Top)];
        }

        var r = ToView(c.PageIndex, c.Rect);
        return [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
    }

    private (Comment Shape, int Handle)? ShapeHandleAt(Point p)
    {
        if (Document?.SelectedComment is not { } c || !(c.IsShape || c.IsImage || (c.IsLink && c.Quads.Count == 0 && Document.Tool == EditorTool.Link)) || c.PageIndex >= _pageTops.Length)
        {
            return null;
        }

        var handles = Handles(c);
        for (var i = 0; i < handles.Count; i++)
        {
            if (Math.Abs(p.X - handles[i].X) <= 6 && Math.Abs(p.Y - handles[i].Y) <= 6)
            {
                return (c, i);
            }
        }

        return null;
    }

    /// <summary>The shape under the pointer: on its outline, or anywhere on a whiteout.</summary>
    private Comment? ShapeAt(Point p) => Shapes().LastOrDefault(c =>
    {
        var reach = Math.Max(5, c.LineWidth * Scale / 2 + 3);
        if (c.IsLine)
        {
            return DistanceToSegment(p, ViewPoint(c.PageIndex, c.Ends.Left, c.Ends.Bottom), ViewPoint(c.PageIndex, c.Ends.Right, c.Ends.Top)) <= reach;
        }

        var r = ToView(c.PageIndex, c.Rect);
        switch (c.Kind)
        {
            case CommentKind.Whiteout:
                return r.Contains(p);
            case CommentKind.Ellipse:
                var (rx, ry) = (Math.Max(1, r.Width / 2), Math.Max(1, r.Height / 2));
                var d = Math.Sqrt(Math.Pow((p.X - r.Center.X) / rx, 2) + Math.Pow((p.Y - r.Center.Y) / ry, 2));
                return Math.Abs(d - 1) * Math.Min(rx, ry) <= reach;
            default:
                return r.Inflate(reach).Contains(p) && !r.Deflate(reach).Contains(p);
        }
    });

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var t = length < 0.001 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        var (x, y) = (a.X + t * dx - p.X, a.Y + t * dy - p.Y);
        return Math.Sqrt(x * x + y * y);
    }

    private IEnumerable<Comment> TextBoxes() =>
        Document!.Session.Comments.Where(c => c.IsTextBox && !c.IsReply && c.PageIndex >= 0 && c.PageIndex < _pageTops.Length);

    /// <summary>
    /// The picked text box's grip under the pointer, as page text has them: a side sets the width,
    /// the top or bottom the height, a corner both. The move handle is <see cref="TextBoxAt"/>'s.
    /// </summary>
    private (Comment Box, int Code)? TextBoxGripAt(Point p)
    {
        if (Document?.SelectedComment is not { IsTextBox: true } c || ReferenceEquals(c, _boxTarget) || c.PageIndex >= _pageTops.Length
            || Pages[c.PageIndex].Geometry.Rotate != 0)
        {
            return null;
        }

        foreach (var (grip, code) in TextGrips(ToView(c.PageIndex, TextBoxLayout.Bounds(c)).Inflate(1)))
        {
            if (code != MoveGrip && OnGrip(p, grip, code))
            {
                return (c, code);
            }
        }

        return null;
    }

    private Comment? TextBoxAt(Point p) =>
        TextBoxes().LastOrDefault(c => !ReferenceEquals(c, _boxTarget) && ToView(c.PageIndex, TextBoxLayout.Bounds(c)).Inflate(2).Contains(p))
        ?? (Document?.SelectedComment is { IsTextBox: true } picked && !ReferenceEquals(picked, _boxTarget) && picked.PageIndex < _pageTops.Length
            && Pages[picked.PageIndex].Geometry.Rotate == 0 && OnGrip(p, TextMoveGripAt(ToView(picked.PageIndex, TextBoxLayout.Bounds(picked)).Inflate(1)), MoveGrip) ? picked : null);

    /// <summary>
    /// Where a text box's first line starts on screen and which way its text runs: the top-left
    /// corner of the box as the page is stored, turned with the page.
    /// </summary>
    private Matrix BoxTransform(Comment c) => BoxTransform(c.PageIndex, c.Rect.Left, c.Rect.Top);

    private Matrix BoxTransform(int page, double left, double top)
    {
        var corner = ToView(page, new PdfRect(left, top, left, top)).TopLeft;
        var angle = Pages[page].Geometry.Rotate * Math.PI / 180;
        return Matrix.CreateRotation(angle) * Matrix.CreateTranslation(corner);
    }

    private static readonly Typeface Helvetica = new(FontFamilyFor(FieldFont.Helvetica));

    /// <summary>Text boxes, line by line as <see cref="TextBoxLayout"/> sets them, so the screen matches the saved file.</summary>
    private void DrawTextBoxes(DrawingContext context, DocumentViewModel doc, List<int> visible, Comment? only = null)
    {
        var s = Scale;
        var (ascent, _) = PDFinium.Core.Forms.FontMetrics.Vertical(FieldFont.Helvetica);
        foreach (var c in Only(only, TextBoxes()).Where(c => visible.Contains(c.PageIndex) && !ReferenceEquals(c, _boxTarget)))
        {
            var bounds = TextBoxLayout.Bounds(c);
            var brush = new SolidColorBrush(Color.FromRgb((byte)(c.Color >> 16), (byte)(c.Color >> 8), (byte)c.Color));
            using (context.PushTransform(BoxTransform(c.PageIndex, bounds.Left, bounds.Top)))
            using (context.PushOpacity(c.Resolved ? 0.5 : 1))
            {
                var y = bounds.Top - TextBoxLayout.WordsTop(c) + TextBoxLayout.Inset + c.FontSize * ascent;
                foreach (var line in TextBoxLayout.Lines(c))
                {
                    var text = Text(line, c.FontSize * s, brush, Helvetica);
                    context.DrawText(text, new Point(TextBoxLayout.Inset * s, y * s - text.Baseline));
                    y += c.FontSize * TextBoxLayout.LineSpacing;
                }

                var frame = new Rect(0, 0, (bounds.Right - bounds.Left) * s, (bounds.Top - bounds.Bottom) * s).Inflate(1);
                if (ReferenceEquals(_hoverBox, c))
                {
                    DrawCommentBubble(context, new Point(frame.Right + 2, frame.Top - 1));
                }

                if (!ReferenceEquals(doc.SelectedComment, c))
                {
                    context.DrawRectangle(null, CommentOutlinePen, frame);
                }
                else
                {
                    var outline = frame;
                    context.DrawRectangle(null, CommentSelectedPen, outline);

                    // The grips page text has: corners, sides, top and bottom, and the move handle.
                    var gripPen = CommentGripPen;
                    foreach (var (grip, code) in Pages[c.PageIndex].Geometry.Rotate == 0 ? TextGrips(outline) : [])
                    {
                        if (code == MoveGrip)
                        {
                            DrawMoveGrip(context, grip, gripPen);
                        }
                        else
                        {
                            DrawGrip(context, grip, gripPen);
                        }
                    }
                }
            }
        }
    }

    // Typing into a text box: the box on the page (null while it is new), and the copy being typed into.
    private Comment? _boxTarget;
    private Comment? _boxDraft;
    private PlainTypingBox? _boxEditor;
    private bool _boxIsNew;
    private Action? _unhookBox;

    /// <summary>
    /// Opens the inline editor on a text box. A new one (<paramref name="isNew"/>) is a draft on the
    /// page (see <see cref="DocumentViewModel.AddTextBoxDraft"/>), kept once it has text.
    /// </summary>
    private void OpenBoxEditor(DocumentViewModel doc, Comment existing, Comment draft, bool isNew = false)
    {
        CloseEditor(commit: true);
        var s = Scale;
        _boxTarget = existing;
        _boxDraft = draft;
        _boxIsNew = isNew;
        var color = Color.FromRgb((byte)(draft.Color >> 16), (byte)(draft.Color >> 8), (byte)draft.Color);
        var box = new PlainTypingBox
        {
            Text = draft.Text,
            FontFamily = FontFamilyFor(FieldFont.Helvetica),
            FontSize = draft.FontSize * s,
            LineHeight = draft.FontSize * TextBoxLayout.LineSpacing * s,
            Foreground = new SolidColorBrush(color),
            CaretBrush = CaretBrushFor(color),
            SelectionBrush = OnPageSelection,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(TextBoxLayout.Inset * s),
            BorderThickness = new Thickness(0),
            MinHeight = 0,
            MinWidth = 0,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
            RenderTransform = new RotateTransform(Pages[draft.PageIndex].Geometry.Rotate),
            Classes = { "ontext" },
        };
        box.TextChanged += (_, _) =>
        {
            draft.Text = box.Text ?? "";
            InvalidateArrange();
        };

        // Settings changed in the Comments panel while typing reach the words being typed; a new
        // box's own words and size reach the panel (a draft's changes make no undo steps).
        void FromPanel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_boxEditor != box)
            {
                return;
            }

            switch (e.PropertyName)
            {
                case nameof(Comment.FontSize) or nameof(Comment.Color):
                    draft.FontSize = existing.FontSize;
                    draft.Color = existing.Color;
                    var look = Color.FromRgb((byte)(draft.Color >> 16), (byte)(draft.Color >> 8), (byte)draft.Color);
                    box.FontSize = draft.FontSize * Scale;
                    box.LineHeight = draft.FontSize * TextBoxLayout.LineSpacing * Scale;
                    box.Foreground = new SolidColorBrush(look);
                    box.CaretBrush = CaretBrushFor(look);
                    BackToBox(box);
                    break;
                case nameof(Comment.Text) when !box.IsFocused && box.Text != existing.Text:
                    box.Text = existing.Text;
                    break;
                case nameof(Comment.Rect) or nameof(Comment.Sizing) or nameof(Comment.VAlign):
                    draft.Rect = existing.Rect;
                    draft.Sizing = existing.Sizing;
                    draft.VAlign = existing.VAlign;
                    break;
                default:
                    return;
            }

            InvalidateArrange();
            InvalidateVisual();
        }

        void ToPanel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_boxEditor == box && isNew && e.PropertyName is nameof(Comment.Text) or nameof(Comment.Rect) or nameof(Comment.Sizing) or nameof(Comment.VAlign))
            {
                existing.Text = draft.Text;
                existing.Rect = draft.Rect;
                existing.Sizing = draft.Sizing;
                existing.VAlign = draft.VAlign;
            }
        }

        // Deleted from the panel while typed: the typing stops.
        void Gone(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (_boxEditor == box && !doc.Session.Comments.Contains(existing))
            {
                Dispatcher.UIThread.Post(() => CloseBoxEditor(commit: false));
            }
        }

        existing.PropertyChanged += FromPanel;
        draft.PropertyChanged += ToPanel;
        doc.Session.Comments.CollectionChanged += Gone;
        _unhookBox = () =>
        {
            existing.PropertyChanged -= FromPanel;
            draft.PropertyChanged -= ToPanel;
            doc.Session.Comments.CollectionChanged -= Gone;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseBoxEditor(commit: false);
                Focus();
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_boxEditor == box && !box.IsFocused && _drag != Drag.TypingWidth && !FocusInPanel())
            {
                var typed = LeftForElsewhere ? EditorPick(box, draft.PageIndex, wholeIfEmpty: false) : null;
                CloseBoxEditor(commit: true);
                KeepTypedPick(typed);
            }
        }, DispatcherPriority.Background);
        AddLinking(box);
        _boxEditor = box;
        doc.SelectComment(existing);

        VisualChildren.Add(box);
        LogicalChildren.Add(box);
        InvalidateArrange();
        InvalidateVisual();
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    /// <summary>Puts what was typed on the page: a new box with text is added, an emptied one is deleted.</summary>
    private void CloseBoxEditor(bool commit)
    {
        if (_boxEditor is not { } editor || _boxDraft is not { } draft || Document is not { } doc)
        {
            return;
        }

        var target = _boxTarget;
        var isNew = _boxIsNew;
        _unhookBox?.Invoke();
        _unhookBox = null;
        _boxEditor = null;
        _boxDraft = null;
        _boxTarget = null;
        _boxIsNew = false;
        VisualChildren.Remove(editor);
        LogicalChildren.Remove(editor);
        if (isNew && target != null)
        {
            // A draft: kept with its words, as one undo step, or taken off again.
            var words = draft.Text.TrimEnd();
            if (commit && words.Length > 0 && doc.Session.Comments.Contains(target))
            {
                target.Text = words;
                target.Rect = draft.Rect;
                target.Sizing = draft.Sizing;
                target.VAlign = draft.VAlign;
                doc.KeepTextBox(target);
            }
            else
            {
                doc.Session.DropDraft(target);
            }
        }
        else if (commit)
        {
            var text = draft.Text.TrimEnd();
            if (target != null && text.Length == 0)
            {
                doc.DeleteComment(target);
            }
            else if (target != null)
            {
                using (doc.Session.Undo.Group("Edit text"))
                {
                    if (!target.Rect.Equals(draft.Rect))
                    {
                        target.Rect = draft.Rect;
                    }

                    target.Sizing = draft.Sizing;
                    target.VAlign = draft.VAlign;

                    if (target.Text != text)
                    {
                        target.Text = text;
                    }
                }
            }
        }

        InvalidateVisual();
    }

    // A link's underline isn't picked on its own: the link is.
    private Comment? MarkupAt(Point p) => Markups().LastOrDefault(c => c.MarkOf == null && c.Quads.Any(q => ToView(c.PageIndex, q).Inflate(1).Contains(p)));

    private readonly Dictionary<uint, WriteableBitmap> _swatches = [];

    /// <summary>A one-pixel bitmap of a colour, drawn stretched to multiply a highlight over the page.</summary>
    private WriteableBitmap Swatch(uint rgb)
    {
        if (!_swatches.TryGetValue(rgb, out var bitmap))
        {
            bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var buffer = bitmap.Lock())
            {
                Marshal.WriteInt32(buffer.Address, unchecked((int)(0xFF000000 | rgb)));
            }

            _swatches[rgb] = bitmap;
        }

        return bitmap;
    }

    /// <summary>Highlights multiplied over the words; underlines and strike-throughs as lines.</summary>
    private void DrawMarkups(DrawingContext context, DocumentViewModel doc, List<int> visible)
    {
        foreach (var c in Markups().Where(c => visible.Contains(c.PageIndex)))
        {
            var color = Color.FromRgb((byte)(c.Color >> 16), (byte)(c.Color >> 8), (byte)c.Color);
            var selected = ReferenceEquals(doc.SelectedComment, c);
            using (context.PushOpacity(c.Resolved ? 0.5 : 1))
            {
                foreach (var q in c.Quads)
                {
                    var r = ToView(c.PageIndex, q);
                    var vertical = Pages[c.PageIndex].Geometry.Rotate is 90 or 270;
                    var thickness = Math.Max(1, (vertical ? r.Width : r.Height) / 14);
                    switch (c.Kind)
                    {
                        case CommentKind.Highlight:
                            // Multiplied, like ink from a highlighter: dark words stay dark.
                            using (context.PushRenderOptions(new RenderOptions { BitmapBlendingMode = BitmapBlendingMode.Multiply }))
                            {
                                context.DrawImage(Swatch(c.Color), new Rect(0, 0, 1, 1), r);
                            }

                            break;
                        default:
                            // Along the bottom of the line for underline, through the middle for strike-through.
                            var pen = new Pen(new SolidColorBrush(color), thickness);
                            var at = c.Kind == CommentKind.Underline ? 0.96 : 0.58;
                            var bottom = ToView(c.PageIndex, new PdfRect(q.Left, q.Bottom + (q.Top - q.Bottom) * (1 - at), q.Right, q.Bottom + (q.Top - q.Bottom) * (1 - at)));
                            context.DrawLine(pen, bottom.TopLeft, bottom.BottomRight);
                            break;
                    }

                    if (selected)
                    {
                        context.DrawRectangle(null, MarkupSelectedPen, r.Inflate(2));
                    }
                }
            }
        }
    }

    private Comment? NoteAt(Point p) => Notes().LastOrDefault(c => NoteViewRect(c).Inflate(2).Contains(p));

    /// <summary>Each note as a speech bubble in its colour; a resolved one fades and shows a tick.</summary>
    private void DrawNotes(DrawingContext context, DocumentViewModel doc, List<int> visible)
    {
        var replyCounts = doc.Session.Comments.Where(c => c.InReplyTo != null).GroupBy(c => c.InReplyTo!).ToDictionary(g => g.Key, g => g.Count());
        foreach (var c in Notes().Where(c => visible.Contains(c.PageIndex)))
        {
            var r = NoteViewRect(c);
            var color = Color.FromRgb((byte)(c.Color >> 16), (byte)(c.Color >> 8), (byte)c.Color);
            var edge = Color.FromRgb((byte)(color.R * 0.55), (byte)(color.G * 0.55), (byte)(color.B * 0.55));
            using (context.PushOpacity(c.Resolved ? 0.5 : 1))
            {
                var bubble = new StreamGeometry();
                using (var g = bubble.Open())
                {
                    var body = new Rect(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 6);
                    g.BeginFigure(new Point(body.Left + 3, body.Top), true);
                    g.LineTo(new Point(body.Right - 3, body.Top));
                    g.ArcTo(new Point(body.Right, body.Top + 3), new Size(3, 3), 0, false, SweepDirection.Clockwise);
                    g.LineTo(new Point(body.Right, body.Bottom - 3));
                    g.ArcTo(new Point(body.Right - 3, body.Bottom), new Size(3, 3), 0, false, SweepDirection.Clockwise);
                    g.LineTo(new Point(body.Left + 9, body.Bottom));
                    g.LineTo(new Point(body.Left + 4, body.Bottom + 4));
                    g.LineTo(new Point(body.Left + 5, body.Bottom));
                    g.LineTo(new Point(body.Left + 3, body.Bottom));
                    g.ArcTo(new Point(body.Left, body.Bottom - 3), new Size(3, 3), 0, false, SweepDirection.Clockwise);
                    g.LineTo(new Point(body.Left, body.Top + 3));
                    g.ArcTo(new Point(body.Left + 3, body.Top), new Size(3, 3), 0, false, SweepDirection.Clockwise);
                    g.EndFigure(true);
                }

                context.DrawGeometry(new SolidColorBrush(color), new Pen(new SolidColorBrush(edge), 1), bubble);
                for (var line = 0; line < 3; line++)
                {
                    context.FillRectangle(NoteLines, new Rect(r.X + 5, r.Y + 5 + line * 3.5, line == 2 ? 7 : 12, 1.3));
                }
            }

            if (c.Resolved)
            {
                context.DrawLine(ResolvedTick, new Point(r.Right - 9, r.Bottom - 6), new Point(r.Right - 5, r.Bottom - 2));
                context.DrawLine(ResolvedTick, new Point(r.Right - 5, r.Bottom - 2), new Point(r.Right + 2, r.Bottom - 11));
            }

            if (replyCounts.TryGetValue(c, out var count))
            {
                var label = Text(count.ToString(CultureInfo.CurrentCulture), 9, Brushes.White, new Typeface(FontFamily.Default, weight: FontWeight.Bold));
                var badge = new Rect(r.Right - 5, r.Y - 5, Math.Max(12, label.Width + 6), 12);
                context.DrawRectangle(NoteBadge, null, badge, 6, 6);
                context.DrawText(label, new Point(badge.X + (badge.Width - label.Width) / 2, badge.Y + (badge.Height - label.Height) / 2));
            }

            if (ReferenceEquals(doc.SelectedComment, c) || ReferenceEquals(doc.SelectedComment?.InReplyTo, c))
            {
                context.DrawRectangle(null, NoteSelectedPen, r.Inflate(3), 4, 4);
            }
        }
    }

    private void DrawEditing(DrawingContext context, FormField f, Rect r, bool selected)
    {
        var proposed = !selected && Document?.IsProposed(f) == true;
        var fill = selected ? FieldFillSelected : FieldFill;
        var pen = selected ? SelectedPen : proposed ? ProposedPen : FieldPen;

        // The shape says the type at any size: radio buttons are round, check boxes square.
        if (f.Kind == FieldKind.Radio)
        {
            var radius = Math.Min(r.Width, r.Height) / 2;
            context.DrawEllipse(fill, pen, r.Center, radius, radius);
        }
        else
        {
            context.DrawRectangle(fill, pen, r);
        }

        if (f.SignatureImage != null)
        {
            // Signed: the signature shows, faded, so it's clear it goes where the field goes.
            using (context.PushOpacity(0.45))
            {
                DrawSignature(context, f, r);
            }
        }

        var label = f.Kind == FieldKind.Radio ? f.ExportValue : f.Name;
        if (r.Width > 36 && r.Height > 9 && f.Kind != FieldKind.Radio)
        {
            using (context.PushClip(r.Deflate(1)))
            {
                var size = Math.Clamp(r.Height * 0.6, 7, 12);
                var text = Text(label, size, FieldPen.Brush!, Typeface.Default);
                context.DrawText(text, new Point(r.X + 3, r.Y + Math.Max(0, (r.Height - text.Height) / 2)));

                // Types that look like a plain text box get their name at the right end.
                if (KindTag(f) is { } tag)
                {
                    var tagText = Text(tag, Math.Min(size, 10), KindTagBrush, new Typeface(FontFamily.Default, FontStyle.Italic));
                    var arrow = f.Kind == FieldKind.Dropdown ? 14 : 0;
                    if (tagText.Width + text.Width + 14 + arrow < r.Width)
                    {
                        var right = r.Right - 4 - arrow;
                        context.DrawText(tagText, new Point(right - tagText.Width, r.Y + Math.Max(0, (r.Height - tagText.Height) / 2)));
                    }
                }
            }
        }

        if (f.Kind is FieldKind.CheckBox && f.IsOn)
        {
            DrawMark(context, f.OnMark, r);
        }
    }

    private static string? KindTag(FormField f) => f.Kind switch
    {
        FieldKind.Date => "Date",
        FieldKind.Signature => "Signature",
        FieldKind.Dropdown => "Dropdown",
        FieldKind.ListBox => "List box",
        FieldKind.Text when f.Multiline => "Multi-line",
        _ => null,
    };

    /// <summary>
    /// Outlines each radio group that is selected or waiting for review, with its name above, so
    /// it's clear which buttons belong together.
    /// </summary>
    private void DrawRadioGroups(DrawingContext context, DocumentViewModel doc, ICollection<int> visible)
    {
        foreach (var group in doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && visible.Contains(f.PageIndex))
                     .GroupBy(f => (f.Name, f.PageIndex)))
        {
            var members = group.ToList();
            if (!members.Any(f => doc.Selected.Contains(f) || doc.IsProposed(f)))
            {
                continue;
            }

            var (box, tag, name) = GroupTag(members, group.Key.Name);
            context.DrawRectangle(null, GroupPen, box, 3, 3);
            context.DrawRectangle(Brushes.White, GroupPen, tag, 2, 2);
            context.DrawText(name, new Point(tag.X + 4, tag.Y + 1));
            // Picked with other fields, the selection's own grip moves them: one grip, not two.
            if (!doc.IsProposed(members[0]) && SelectionFrame(doc) == null)
            {
                DrawMoveGrip(context, MoveGripAt(box), new Pen(GroupLabelBrush, 1.2));
                var handlePen = new Pen(GroupLabelBrush, 1);
                foreach (var corner in BoxCorners(box))
                {
                    DrawGrip(context, corner, handlePen);
                }

                DrawAddGrip(context, AddGripAt(box), GroupLabelBrush);
            }
        }
    }

    /// <summary>A radio group's outline, and the name tag above it that selects the whole group.</summary>
    private (Rect Box, Rect Tag, FormattedText Name) GroupTag(IReadOnlyList<FormField> members, string group)
    {
        var box = GroupBoxView(members);
        var name = Text($"Radio group: {group} ({members.Count})", 10, GroupLabelBrush, Typeface.Default);
        var tag = new Rect(box.X, box.Y - name.Height - 4, name.Width + 8, name.Height + 2);
        return (box, tag, name);
    }

    /// <summary>The buttons of a radio group on one page.</summary>
    private static List<FormField> GroupMembers(DocumentViewModel doc, FormField radio) =>
        [.. doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == radio.Name && f.PageIndex == radio.PageIndex)];

    /// <summary>The least a group's box can be: round its buttons, with room for their handles.</summary>
    private Rect ButtonsBox(IReadOnlyList<FormField> members) => members.Select(FieldViewRect).Aggregate((a, b) => a.Union(b)).Inflate(12);

    /// <summary>
    /// A radio group's box on screen: the size the user gave it, grown to hold every button; just
    /// round the buttons until it is given a size.
    /// </summary>
    private Rect GroupBoxView(IReadOnlyList<FormField> members) =>
        members.Select(f => f.GroupBox).FirstOrDefault(b => b != null) is { } stored
            ? ButtonsBox(members).Union(ToView(members[0].PageIndex, stored))
            : ButtonsBox(members);

    // Order: 0 TL, 1 TR, 2 BR, 3 BL.
    private static Point[] BoxCorners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    private const double AddGripSize = 16;

    /// <summary>Where a group box's + sits: the middle of its bottom edge.</summary>
    private static Point AddGripAt(Rect box) => new(box.Center.X, box.Bottom);

    /// <summary>A filled circle with a white +: click it to add a button to the group.</summary>
    private static void DrawAddGrip(DrawingContext context, Point at, IBrush brush)
    {
        var half = AddGripSize / 2;
        context.DrawEllipse(brush, new Pen(Brushes.White, 1.5), at, half, half);
        var plus = new Pen(Brushes.White, 2);
        context.DrawLine(plus, new Point(at.X - 4, at.Y), new Point(at.X + 4, at.Y));
        context.DrawLine(plus, new Point(at.X, at.Y - 4), new Point(at.X, at.Y + 4));
    }

    /// <summary>The shown group whose + is under the point.</summary>
    private FormField? GroupAddAt(DocumentViewModel doc, Point p)
    {
        if (SelectionFrame(doc) != null)
        {
            return null;
        }

        var reach = AddGripSize / 2 + 1;
        return ShownGroups(doc).Where(f => f.PageIndex < _pageTops.Length).FirstOrDefault(f =>
        {
            var at = AddGripAt(GroupBoxView(GroupMembers(doc, f)));
            return Math.Abs(p.X - at.X) <= reach && Math.Abs(p.Y - at.Y) <= reach;
        });
    }

    /// <summary>For the UI check: where a radio group's + is drawn.</summary>
    internal Point RadioGroupAddForCheck(FormField radio) => AddGripAt(GroupBoxView(GroupMembers(Document!, radio)));

    /// <summary>The groups whose box shows: a button picked, and not just found by Find Fields.</summary>
    private static IEnumerable<FormField> ShownGroups(DocumentViewModel doc) =>
        doc.Selected.Where(f => f.Kind == FieldKind.Radio && !doc.IsProposed(f)).DistinctBy(f => (f.Name, f.PageIndex));

    /// <summary>The corner handle of a shown group box under the point.</summary>
    private (List<FormField> Members, int Corner)? GroupBoxCornerAt(DocumentViewModel doc, Point p)
    {
        if (SelectionFrame(doc) != null)
        {
            return null;
        }

        foreach (var picked in ShownGroups(doc).Where(f => f.PageIndex < _pageTops.Length))
        {
            var members = GroupMembers(doc, picked);
            var corners = BoxCorners(GroupBoxView(members));
            for (var i = 0; i < corners.Length; i++)
            {
                if (OnGrip(p, corners[i], -1))
                {
                    return (members, i);
                }
            }
        }

        return null;
    }

    /// <summary>A shown group whose box holds the point.</summary>
    private FormField? GroupBoxAt(DocumentViewModel doc, Point p) =>
        SelectionFrame(doc) == null
            ? ShownGroups(doc).FirstOrDefault(f => f.PageIndex < _pageTops.Length && GroupBoxView(GroupMembers(doc, f)).Contains(p))
            : null;

    /// <summary>
    /// Sizes a group's box from the dragged corner. Only the box changes; it never gets smaller
    /// than its buttons need.
    /// </summary>
    private void ResizeGroupBox(Point p)
    {
        var page = _boxMembers[0].PageIndex;
        p = Clamp(p, PageRect(page)!.Value);
        var s = _boxStart;
        double left = s.Left, top = s.Top, right = s.Right, bottom = s.Bottom;
        if (_boxCorner is 0 or 3) left = p.X; else right = p.X;
        if (_boxCorner is 0 or 1) top = p.Y; else bottom = p.Y;
        var r = new Rect(new Point(Math.Min(left, right), Math.Min(top, bottom)), new Point(Math.Max(left, right), Math.Max(top, bottom)))
            .Union(ButtonsBox(_boxMembers));
        var box = ToUser(page, r);
        foreach (var f in _boxMembers)
        {
            f.GroupBox = box;
        }
    }

    /// <summary>Boxes that move with this drag: every button of their group on the page is moving.</summary>
    private Dictionary<FormField, PdfRect> MovingBoxes(DocumentViewModel doc)
    {
        var moving = new Dictionary<FormField, PdfRect>();
        foreach (var radio in _dragOriginals.Keys.Where(f => f.Kind == FieldKind.Radio).DistinctBy(f => (f.Name, f.PageIndex)).ToList())
        {
            var members = GroupMembers(doc, radio);
            if (members.All(_dragOriginals.ContainsKey) && members.Select(f => f.GroupBox).FirstOrDefault(b => b != null) is { } stored)
            {
                foreach (var f in members)
                {
                    moving[f] = stored;
                }
            }
        }

        return moving;
    }

    /// <summary>A group box a button was moved or grown out of grows to hold it again.</summary>
    private void FitGroupBoxes(DocumentViewModel doc, IEnumerable<FormField> touched)
    {
        foreach (var radio in touched.Where(f => f.Kind == FieldKind.Radio && f.PageIndex < _pageTops.Length).DistinctBy(f => (f.Name, f.PageIndex)).ToList())
        {
            var members = GroupMembers(doc, radio);
            if (members.Select(f => f.GroupBox).FirstOrDefault(b => b != null) is not { } stored)
            {
                continue;
            }

            var view = ToView(radio.PageIndex, stored);
            var need = view.Union(ButtonsBox(members));
            var box = need == view ? stored : ToUser(radio.PageIndex, need);
            foreach (var f in members.Where(f => f.GroupBox != box))
            {
                f.GroupBox = box;
            }
        }
    }

    /// <summary>For the UI check: where a field and a radio group's name tag are drawn.</summary>
    internal Rect FieldViewRectForCheck(FormField f) => FieldViewRect(f);

    /// <summary>For the UI check: a radio group's box on screen.</summary>
    internal Rect RadioGroupBoxForCheck(FormField radio) => GroupBoxView(GroupMembers(Document!, radio));

    internal Rect RadioGroupTagForCheck(FormField radio) =>
        GroupTag([.. Document!.Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == radio.Name && f.PageIndex == radio.PageIndex)], radio.Name).Tag;

    /// <summary>
    /// The outline round several fields picked together on one page, with a move grip at its
    /// corner as text and radio groups have; null for one field, or one radio group (its own
    /// outline shows).
    /// </summary>
    private Rect? SelectionFrame(DocumentViewModel doc)
    {
        var picked = doc.Selected;
        if (picked.Count < 2 || picked.Any(f => f.PageIndex != picked[0].PageIndex || f.PageIndex >= _pageTops.Length || doc.IsProposed(f))
            || picked.All(f => f.Kind == FieldKind.Radio && f.Name == picked[0].Name))
        {
            return null;
        }

        return picked.Select(FieldViewRect).Aggregate((a, b) => a.Union(b)).Inflate(6);
    }

    /// <summary>For the UI check: where the move grip of the fields picked together is drawn.</summary>
    /// <summary>The move grip of the text being typed in, in this control's coordinates.</summary>
    internal Point? TypingMoveGripForCheck() => TypingGrips().Where(g => g.Code == MoveGrip).Select(g => (Point?)g.P).FirstOrDefault();

    internal Point? TypingSideGripForCheck() => TypingGrips().Where(g => g.Code == 5).Select(g => (Point?)g.P).FirstOrDefault();

    internal List<(Point P, int Code)> TypingGripsForCheck() => TypingGrips();

    internal Comment? HoverBoxForCheck => _hoverBox;

    /// <summary>The picked item's grips: 0 to 3 its corners from the top left, 4 and 5 its sides, 10 the move handle.</summary>
    internal List<(Point P, int Code)> ItemGripsForCheck() => Document is { } doc && _selectedItem is { } item ? Grips(doc, item) : [];

    internal Point? SelectionGripForCheck() => Document is { } doc && SelectionFrame(doc) is { } frame ? MoveGripAt(frame) : null;

    private bool OnSelectionGrip(DocumentViewModel doc, Point p) => SelectionFrame(doc) is { } frame && OnGrip(p, MoveGripAt(frame), MoveGrip);

    /// <summary>
    /// The radio group whose name tag, or move grip beside it, is at <paramref name="p"/> (they
    /// show while a group member is selected).
    /// </summary>
    private FormField? RadioGroupTagAt(DocumentViewModel doc, Point p)
    {
        foreach (var picked in doc.Selected.Where(f => f.Kind == FieldKind.Radio).DistinctBy(f => (f.Name, f.PageIndex)))
        {
            var members = doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == picked.Name && f.PageIndex == picked.PageIndex).ToList();
            var (box, tag, _) = GroupTag(members, picked.Name);
            if (tag.Inflate(2).Contains(p) || (SelectionFrame(doc) == null && OnGrip(p, MoveGripAt(box), MoveGrip)))
            {
                return picked;
            }
        }

        return null;
    }

    /// <summary>A signed signature field's signature, in its field as its appearance draws it; false when not signed.</summary>
    private bool DrawSignature(DrawingContext context, FormField f, Rect r)
    {
        if (f.SignatureImage is not { } signature || BitmapOf(signature) is not { } bitmap)
        {
            return false;
        }

        var s = Scale;
        var (w, h) = Pages[f.PageIndex].Geometry.Rotate is 90 or 270 ? (f.Rect.Top - f.Rect.Bottom, f.Rect.Right - f.Rect.Left) : (f.Rect.Right - f.Rect.Left, f.Rect.Top - f.Rect.Bottom);
        var (_, _, dw, dh) = AppearanceBuilder.SignatureBox(signature, w, h);
        var (vw, vh) = (dw * s, dh * s);
        context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(r.Center.X - vw / 2, r.Center.Y - vh / 2, vw, vh));
        return true;
    }

    /// <summary>
    /// How the field looks to someone filling it in (matching its appearance stream). With
    /// <paramref name="highlight"/>, fillable areas are tinted so empty ones are easy to find.
    /// </summary>
    private void DrawFilled(DrawingContext context, FormField f, Rect r, bool highlight)
    {
        var s = Scale;
        var typeface = new Typeface(FontFamilyFor(f.Font));
        var border = f.Required ? RequiredBorder : f.ShowBorder ? FillBorder : null;
        var background = highlight && !f.ReadOnly ? FillBackground : f.ShowBorder ? Brushes.White : null;
        switch (f.Kind)
        {
            case FieldKind.Radio:
                var radius = Math.Min(r.Width, r.Height) / 2;
                context.DrawEllipse(background, border, r.Center, radius - 0.5, radius - 0.5);
                if (f.IsOn && f.OnMark == 'l')
                {
                    context.DrawEllipse(Brushes.Black, null, r.Center, radius * 0.45, radius * 0.45);
                }
                else if (f.IsOn)
                {
                    DrawMark(context, f.OnMark, r);
                }

                return;
            case FieldKind.CheckBox:
                context.DrawRectangle(background, border, r);
                if (f.IsOn)
                {
                    DrawMark(context, f.OnMark, r);
                }

                return;
        }

        context.DrawRectangle(background, border, r);
        using var clip = context.PushClip(r.Deflate(1));
        var view = Pages[f.PageIndex].Geometry.Rotate is 90 or 270 ? (W: f.Rect.Top - f.Rect.Bottom, H: f.Rect.Right - f.Rect.Left) : (W: f.Rect.Right - f.Rect.Left, H: f.Rect.Top - f.Rect.Bottom);
        if (f.Kind == FieldKind.ListBox)
        {
            var size = AppearanceBuilder.ListSize(f) * s;
            var y = r.Y + AppearanceBuilder.Padding * s;
            foreach (var option in f.Options.Skip(AppearanceBuilder.ListTop(f, f.Value, view.H)))
            {
                if (option == f.Value)
                {
                    context.FillRectangle(ListSelection, new Rect(r.X + 1, y, r.Width - 2, size * 1.15));
                }

                context.DrawText(Text(option, size, Brushes.Black, typeface), new Point(r.X + AppearanceBuilder.Padding * s, y));
                y += size * 1.15;
            }

            return;
        }

        if (f.Kind == FieldKind.Dropdown && r.Width > 30)
        {
            var c = new Point(r.Right - 8, r.Center.Y);
            var arrow = new PolylineGeometry([new Point(c.X - 4, c.Y - 2), new Point(c.X, c.Y + 2), new Point(c.X + 4, c.Y - 2)], false);
            context.DrawGeometry(null, new Pen(Brushes.DimGray, 1.2), arrow);
        }

        var value = f.Value;
        if (f.Kind == FieldKind.Signature)
        {
            if (DrawSignature(context, f, r))
            {
                return;
            }

            value = "Sign here";
        }

        if (value.Length == 0)
        {
            return;
        }

        var pt = (f.Kind == FieldKind.Dropdown ? AppearanceBuilder.DropdownTextSize(f, value, view.W, view.H) : AppearanceBuilder.TextSize(f, value, view.W, view.H)) * s;
        var brush = f.Kind == FieldKind.Signature ? Brushes.Gray : Brushes.Black;
        var formatted = Text(value, pt, brush, typeface);
        if (f.Multiline)
        {
            formatted.MaxTextWidth = Math.Max(1, r.Width - 2 * AppearanceBuilder.Padding * s);
            formatted.TextAlignment = f.Align switch { TextAlign.Center => Avalonia.Media.TextAlignment.Center, TextAlign.Right => Avalonia.Media.TextAlignment.Right, _ => Avalonia.Media.TextAlignment.Left };
            context.DrawText(formatted, new Point(r.X + AppearanceBuilder.Padding * s, r.Y + AppearanceBuilder.Padding * s));
            return;
        }

        var x = f.Align switch
        {
            TextAlign.Center => r.X + (r.Width - formatted.Width) / 2,
            TextAlign.Right => r.Right - ((f.Kind == FieldKind.Dropdown ? AppearanceBuilder.ArrowRoom : 0) + AppearanceBuilder.Padding) * s - formatted.Width,
            _ => r.X + AppearanceBuilder.Padding * s,
        };
        context.DrawText(formatted, new Point(x, r.Y + (r.Height - formatted.Height) / 2));
    }

    /// <summary>A check box's or radio button's mark as its saved appearance draws it: a check, circle, cross, diamond, square or star.</summary>
    private static void DrawMark(DrawingContext context, char mark, Rect r)
    {
        var side = AppearanceBuilder.MarkSide(r.Width, r.Height);
        var c = r.Center;
        switch (mark)
        {
            case 'l':
                context.DrawEllipse(Brushes.Black, null, c, side / 2, side / 2);
                return;
            case '8':
                var d = side / 2;
                var pen = new Pen(Brushes.Black, side * 0.15, lineCap: PenLineCap.Round);
                context.DrawLine(pen, new Point(c.X - d, c.Y - d), new Point(c.X + d, c.Y + d));
                context.DrawLine(pen, new Point(c.X - d, c.Y + d), new Point(c.X + d, c.Y - d));
                return;
            case 'n' or 'u' or 'H':
                // The page's y runs up; the screen's down.
                var points = AppearanceBuilder.MarkPoints(mark, 0, 0, side).Select(p => new Point(c.X + p.X, c.Y - p.Y)).ToList();
                context.DrawGeometry(Brushes.Black, null, new PolylineGeometry(points, true));
                return;
            default:
                DrawCheck(context, r);
                return;
        }
    }

    private static void DrawCheck(DrawingContext context, Rect r)
    {
        var size = Math.Min(r.Width, r.Height);
        var c = r.Center;
        var g = new PolylineGeometry(
            [new Point(c.X - size * 0.3, c.Y), new Point(c.X - size * 0.08, c.Y + size * 0.25), new Point(c.X + size * 0.32, c.Y - size * 0.28)],
            false);
        context.DrawGeometry(null, new Pen(Brushes.Black, Math.Max(1.2, size * 0.12), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }

    internal static FontFamily FontFamilyFor(FieldFont font) => font switch
    {
        FieldFont.Times => new FontFamily("Times New Roman, Liberation Serif, Nimbus Roman, serif"),
        FieldFont.Courier => new FontFamily("Courier New, Liberation Mono, Nimbus Mono PS, monospace"),
        _ => new FontFamily("Arial, Helvetica, Liberation Sans, Nimbus Sans, sans-serif"),
    };

    private static FormattedText Text(string text, double size, IBrush brush, Typeface typeface) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, Math.Max(1, size), brush);

    private void RequestRender(int page)
    {
        if (!_rendering.Add(page) || Document is not { } doc)
        {
            return;
        }

        var cancel = _renderCancel.Token;
        var scale = Scale;
        var rect = PageRect(page)!.Value;
        var dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = (int)Math.Ceiling(rect.Width * dpi);
        var height = (int)Math.Ceiling(rect.Height * dpi);
        var shrink = Math.Min(1, (double)MaxBitmapPixels / Math.Max(width, height));
        width = Math.Max(1, (int)(width * shrink));
        height = Math.Max(1, (int)(height * shrink));
        _ = RenderPageAsync(doc, page, width, height, scale, cancel);
    }

    private async Task RenderPageAsync(DocumentViewModel doc, int page, int width, int height, double scale, CancellationToken cancel)
    {
        try
        {
            var version = doc.Session.ShownVersion;
            var stride = width * 4;
            var pixels = new byte[stride * height];
            await doc.Session.Pdfium.RenderAsync(page, width, height, pixels, stride, cancel);
            if (cancel.IsCancellationRequested || Document != doc)
            {
                return;
            }

            var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var buffer = bitmap.Lock())
            {
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(pixels, y * stride, buffer.Address + y * buffer.RowBytes, stride);
                }
            }

            if (_bitmaps.Remove(page, out var old))
            {
                old.Bitmap.Dispose();
            }

            _bitmaps[page] = (bitmap, scale);
            _bitmapVersions[page] = version;
        }
        catch (OperationCanceledException)
        {
        }
        catch (PdfiumException)
        {
            // A page PDFium can't draw stays blank; the rest of the file still works.
        }
        finally
        {
            _rendering.Remove(page);
        }

        // If the zoom moved on while this rendered, the next paint asks again at the new scale.
        InvalidateVisual();
    }

    /// <summary>Keeps bitmaps for pages in view and a few either side; drops the rest.</summary>
    private void Evict(List<int> visible)
    {
        if (visible.Count == 0)
        {
            return;
        }

        var lo = visible.Min() - 3;
        var hi = visible.Max() + 3;
        foreach (var page in _bitmaps.Keys.Where(p => p < lo || p > hi).ToList())
        {
            _bitmaps[page].Bitmap.Dispose();
            _bitmaps.Remove(page);
        }
    }

    // ---- Pointer: edit mode --------------------------------------------------------------

    private static IEnumerable<Rect> Handles(Rect r)
    {
        var h = HandleSize;
        foreach (var (x, y) in HandlePoints(r))
        {
            yield return new Rect(x - h / 2, y - h / 2, h, h);
        }
    }

    /// <summary>Too small for eight handles on its edges, such as a radio button or check box.</summary>
    private static bool IsSmall(Rect r) => r.Width < HandleSize * 4 || r.Height < HandleSize * 4;

    /// <summary>
    /// A field's handles with their numbers (see <see cref="HandlePoints"/>). A small field gets only
    /// its four corners, just outside it, so the field itself stays in view and can be dragged.
    /// </summary>
    private static IEnumerable<(int Index, Rect Handle)> FieldHandles(Rect r)
    {
        if (!IsSmall(r))
        {
            return Handles(r).Select((h, i) => (i, h));
        }

        var h = HandleSize;
        var outside = r.Inflate(h / 2 + 1);
        return HandlePoints(outside).Select((pt, i) => (i, new Rect(pt.X - h / 2, pt.Y - h / 2, h, h))).Where(x => x.i % 2 == 0);
    }

    // Order: 0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L.
    private static (double X, double Y)[] HandlePoints(Rect r) =>
    [
        (r.Left, r.Top), (r.Center.X, r.Top), (r.Right, r.Top), (r.Right, r.Center.Y),
        (r.Right, r.Bottom), (r.Center.X, r.Bottom), (r.Left, r.Bottom), (r.Left, r.Center.Y),
    ];

    private static readonly StandardCursorType[] HandleCursors =
    [
        StandardCursorType.TopLeftCorner, StandardCursorType.TopSide, StandardCursorType.TopRightCorner, StandardCursorType.RightSide,
        StandardCursorType.BottomRightCorner, StandardCursorType.BottomSide, StandardCursorType.BottomLeftCorner, StandardCursorType.LeftSide,
    ];

    private FormField? FieldAt(Point p)
    {
        var doc = Document!;
        for (var i = doc.Session.Fields.Count - 1; i >= 0; i--)
        {
            var f = doc.Session.Fields[i];
            if (f.PageIndex < _pageTops.Length && FieldViewRect(f).Inflate(2).Contains(p))
            {
                return f;
            }
        }

        return null;
    }

    private (FormField Field, int Handle)? HandleAt(Point p)
    {
        foreach (var f in Document!.Selected.Reverse())
        {
            // On a small field, such as a radio button, the handles would cover it all: its middle moves it.
            var body = FieldViewRect(f);
            if (IsSmall(body) && body.Deflate(1).Contains(p))
            {
                continue;
            }

            foreach (var (i, h) in FieldHandles(body))
            {
                if (h.Inflate(2).Contains(p))
                {
                    return (f, i);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// With the Link tool: a picked link's corner resizes it, a link moves (a double-click asks
    /// again where it goes), and a drag anywhere else draws a new one.
    /// </summary>
    private void PressLinkTool(DocumentViewModel doc, Point p, PointerPressedEventArgs e)
    {
        if (ShapeHandleAt(p) is { } grip)
        {
            _drag = Drag.ShapeHandle;
            _dragPage = grip.Shape.PageIndex;
            _movingNote = grip.Shape;
            _shapeHandle = grip.Handle;
            _noteStart = grip.Shape.Rect;
            _dragGroup = doc.Session.Undo.Group("Resize link");
            e.Pointer.Capture(this);
            return;
        }

        if (LinkAt(p) is { } link)
        {
            doc.SelectComment(link);
            if (e.ClickCount == 2)
            {
                _ = doc.EditLinkAsync(link);
                InvalidateVisual();
                return;
            }

            _drag = Drag.MoveNote;
            _dragPage = link.PageIndex;
            _movingNote = link;
            _noteStart = link.Rect;
            _dragGroup = doc.Session.Undo.Group("Move link");
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        doc.SelectComment(null);
        _dragPage = PageAt(p);
        if (_dragPage >= 0)
        {
            _drag = Drag.DrawShape;
            _shapeEnd = p;
            _shapeKeepTool = true;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var doc = Document;
        var point = e.GetCurrentPoint(this).Properties;
        if (doc != null && _scroller != null && (point.IsMiddleButtonPressed
            || (point.IsLeftButtonPressed && doc.Tool == EditorTool.Hand && !doc.IsFillMode && !FillsHere(doc, e.GetPosition(this)))))
        {
            _drag = Drag.Pan;
            _dragStart = e.GetPosition(this);
            _panStart = e.GetPosition(_scroller);
            _panOffset = _scroller.Offset;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (doc == null || !point.IsLeftButtonPressed)
        {
            return;
        }

        var p = e.GetPosition(this);

        // Any press lets go of picked words; a press on the text picks new ones below.
        _lastPagePress = Environment.TickCount64;
        doc.PickedText = null;

        // While editing, a click edits what is under it, as in Word; Ctrl+click opens a link.
        if (doc.Tool is EditorTool.EditContent or EditorTool.Link or EditorTool.Select && e.KeyModifiers.HasFlag(PlatformKeys.Command) && FieldAt(p) == null && LinkAt(p) is { } opened)
        {
            CloseEditor(commit: true);
            doc.FollowLink(opened);
            e.Handled = true;
            return;
        }
        if (doc.ColorPickTarget != null)
        {
            // The eyedropper: the colour under the pointer goes where it was asked for.
            if (ColorAt(p) is { } picked)
            {
                doc.TakePickedColor(picked);
            }

            _pickHint = null;
            UpdateCursor(p);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (TypingGripAt(p) is { } typingGrip && StartTypingGrip(doc, p, typingGrip, e))
        {
            return;
        }

        if (_lineEditor is { } typingIn && TypingFrame() is { } typingFrame && typingFrame.Contains(p))
        {
            // Room to spare in the box being typed in: the caret goes to the nearest words.
            if (CaretAt(typingIn, p) is { } caret)
            {
                typingIn.SelectionStart = typingIn.SelectionEnd = caret;
            }

            typingIn.Focus();
            e.Handled = true;
            return;
        }

        if (_lineEditor != null && _editingLine is { } finishing && doc.Session.InBox(finishing))
        {
            // A click away from added text being typed finishes it, and nothing else: the
            // click mustn't also pick or start something with the tool the text switched to.
            CloseEditor(commit: true);
            Focus();
            e.Handled = true;
            return;
        }

        if (_boxEditor != null)
        {
            CloseBoxEditor(commit: true);
        }

        Focus();
        if (FillsHere(doc, p))
        {
            FillAt(p);
            e.Handled = true;
            return;
        }

        if (doc.IsFillMode)
        {
            if (FieldAt(p) == null && LinkAt(p) is { } fillLink)
            {
                Follow(doc, fillLink);
            }
            else
            {
                FillAt(p);
            }

            e.Handled = true;
            return;
        }

        var additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(PlatformKeys.Command);
        _dragStart = p;
        _dragMoved = false;
        _guides.Clear();

        if (doc.IsInkTool)
        {
            // Draw: every point the pointer passes, until it lets go.
            _dragPage = PageAt(p);
            if (_dragPage >= 0)
            {
                _drag = Drag.Ink;
                _inkPoints.Clear();
                _inkPoints.Add(p);
                e.Pointer.Capture(this);
                InvalidateVisual();
            }

            e.Handled = true;
            return;
        }

        if (doc.Tool == EditorTool.EditContent)
        {
            PressEditContent(doc, p, e);
            e.Handled = true;
            return;
        }

        if (doc.Tool == EditorTool.PageText)
        {
            // Drag out the box the text wraps in, or click for one of a usual width.
            _dragPage = PageAt(p);
            if (_dragPage >= 0 && Pages[_dragPage].Geometry.Rotate == 0)
            {
                _drag = Drag.Place;
                _placing = new Rect(p, p);
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (doc.Tool == EditorTool.AddText && TextBoxAt(p) is { } typed)
        {
            OpenBoxEditor(doc, typed, CopyForEditing(typed));
            e.Handled = true;
            return;
        }

        if (doc.Tool == EditorTool.Link)
        {
            PressLinkTool(doc, p, e);
            e.Handled = true;
            return;
        }

        // Redaction tools: a mark is picked (for Delete); elsewhere a drag marks more.
        if (doc.IsRedactTool && RedactionMarkAt(p) is { } mark)
        {
            doc.SelectedRedaction = mark;
            Focus();
            e.Handled = true;
            return;
        }

        if (doc.IsRedactTool)
        {
            doc.SelectedRedaction = null;
        }

        if (doc.Tool == EditorTool.RedactArea)
        {
            _dragPage = PageAt(p);
            if (_dragPage >= 0)
            {
                _drag = Drag.DrawShape;
                _shapeEnd = p;
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (doc.IsShapeTool)
        {
            _dragPage = PageAt(p);
            if (_dragPage >= 0)
            {
                _drag = Drag.DrawShape;
                _shapeEnd = p;
                _shapeKeepTool = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (doc.IsMarkupTool)
        {
            _dragPage = PageAt(p);
            if (_dragPage >= 0)
            {
                _drag = Drag.SelectText;
                _textFrom = -1;
                _textLines = [];
                _ = doc.PageTextAsync(_dragPage); // Usually ready long before the pointer moves.
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (doc.IsPlacing)
        {
            _dragPage = PageAt(p);
            if (_dragPage >= 0)
            {
                _drag = Drag.Place;
                _placing = new Rect(p, p);
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (NoteAt(p) is { } note)
        {
            doc.SelectComment(note);
            if (e.ClickCount == 2)
            {
                doc.RequestEditComment(note);
            }

            _drag = Drag.MoveNote;
            _dragPage = note.PageIndex;
            _movingNote = note;
            _noteStart = note.Rect;
            _dragGroup = doc.Session.Undo.Group("Move comment");
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (ShapeHandleAt(p) is { } grip)
        {
            _drag = Drag.ShapeHandle;
            _dragPage = grip.Shape.PageIndex;
            _movingNote = grip.Shape;
            _shapeHandle = grip.Handle;
            _noteStart = grip.Shape.Rect;
            _endsStart = grip.Shape.Ends;
            _dragGroup = doc.Session.Undo.Group("Resize shape");
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Of the pictures, shapes and text boxes under the pointer, the one in front.
        var topComment = new[] { ShapeAt(p), ImageAt(p), TextBoxAt(p) }.OfType<Comment>().MaxBy(c => doc.Session.Comments.IndexOf(c));
        if (topComment is { IsTextBox: false } shape && !additive)
        {
            doc.SelectComment(shape);
            if (e.ClickCount == 2)
            {
                doc.RequestEditComment(shape);
            }

            _drag = Drag.MoveNote;
            _dragPage = shape.PageIndex;
            _movingNote = shape;
            _noteStart = shape.Rect;
            _endsStart = shape.Ends;
            _dragGroup = doc.Session.Undo.Group("Move shape");
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (TextBoxGripAt(p) is { } boxGrip)
        {
            var resizing = boxGrip.Box;
            _typingSide = boxGrip.Code;
            _typingSizing = resizing.Sizing;
            _drag = Drag.WidenText;
            _dragPage = resizing.PageIndex;
            _movingNote = resizing;
            _noteStart = TextBoxLayout.Bounds(resizing);
            _dragGroup = doc.Session.Undo.Group("Resize text");
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (topComment is { IsTextBox: true } textBox && !additive)
        {
            doc.SelectComment(textBox);
            if (e.ClickCount == 2)
            {
                OpenBoxEditor(doc, textBox, CopyForEditing(textBox));
                e.Handled = true;
                return;
            }

            _drag = Drag.MoveNote;
            _dragPage = textBox.PageIndex;
            _movingNote = textBox;
            _noteStart = textBox.Rect;
            _dragGroup = doc.Session.Undo.Group("Move text");
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (MarkupAt(p) is { } markup && !additive)
        {
            doc.SelectComment(markup);
            if (e.ClickCount == 2)
            {
                doc.RequestEditComment(markup);
            }

            e.Handled = true;
            InvalidateVisual();
            return;
        }

        // Not with Ctrl/Cmd: two quick Ctrl+clicks add and remove a field, they don't open it.
        if (e.ClickCount == 2 && !e.KeyModifiers.HasFlag(PlatformKeys.Command) && !doc.FieldsFill && FieldAt(p) is { } dbl)
        {
            doc.Select(dbl);
            EditPropertiesRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (!doc.FieldsFill && OnSelectionGrip(doc, p))
        {
            // The grip of several fields picked together: they move as one.
            _drag = Drag.Move;
            _dragPage = doc.Primary!.PageIndex;
            _dragOriginals = doc.Selected.ToDictionary(f => f, f => f.Rect);
            _dragGroup = doc.Session.Undo.Group("Move fields");
        }
        else if (!doc.FieldsFill && RadioGroupTagAt(doc, p) is { } tagged)
        {
            // The group's name tag: the whole group, picked and ready to drag.
            doc.SelectRadioGroup(tagged);
            _drag = Drag.Move;
            _dragPage = tagged.PageIndex;
            _dragOriginals = doc.Selected.ToDictionary(f => f, f => f.Rect);
            _dragGroup = doc.Session.Undo.Group("Move fields");
        }
        else if (!doc.FieldsFill && GroupAddAt(doc, p) is { } adding)
        {
            // The group box's +: one more button, placed after the last, and the box grows to hold it.
            using (doc.Session.Undo.Group("Add radio button"))
            {
                FitGroupBoxes(doc, [doc.AddRadioButton(adding)]);
            }

            InvalidateVisual();
            e.Handled = true;
            return;
        }
        else if (!doc.FieldsFill && HandleAt(p) is { } handle)
        {
            _drag = Drag.Resize;
            _handle = handle.Handle;
            _dragPage = handle.Field.PageIndex;
            doc.Select(handle.Field);
            _dragOriginals = new() { [handle.Field] = handle.Field.Rect };
            if (handle.Field.Kind == FieldKind.Radio)
            {
                // A radio group's buttons are all one size: resizing one resizes the rest.
                foreach (var other in doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == handle.Field.Name && f != handle.Field))
                {
                    _dragOriginals[other] = other.Rect;
                }
            }

            _dragGroup = doc.Session.Undo.Group(handle.Field.Kind == FieldKind.Radio ? "Resize radio buttons" : "Resize field");
        }
        else if (!doc.FieldsFill && GroupBoxCornerAt(doc, p) is { } boxCorner)
        {
            // A corner of a radio group's box: sizes the box only; the buttons stay as they are.
            _drag = Drag.GroupBox;
            _boxMembers = boxCorner.Members;
            _boxCorner = boxCorner.Corner;
            _boxStart = GroupBoxView(boxCorner.Members);
            _dragPage = boxCorner.Members[0].PageIndex;
            _dragGroup = doc.Session.Undo.Group("Resize group box");
        }
        else if (!doc.FieldsFill && FieldAt(p) is { } field)
        {
            if (e.KeyModifiers.HasFlag(PlatformKeys.Command) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                // Decided on the first move (copy) or on release (toggle).
                _copyFrom = field;
                _drag = Drag.Move;
                _dragPage = field.PageIndex;
                _dragGroup = doc.Session.Undo.Group("Copy fields");
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }

            if (additive)
            {
                doc.Select(field, add: true);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // With a whole radio group picked, a click on one of its buttons picks just that button.
            if (!doc.Selected.Contains(field)
                || (field.Kind == FieldKind.Radio && doc.Selected.Count > 1 && doc.Selected.All(f => f.Kind == FieldKind.Radio && f.Name == field.Name)))
            {
                doc.Select(field);
            }
            else
            {
                // Clicking a selected field makes it the primary one (what the panel shows, what aligns to).
                doc.Selected.Remove(field);
                doc.Selected.Add(field);
            }

            _drag = Drag.Move;
            _dragPage = field.PageIndex;
            _dragOriginals = doc.Selected.ToDictionary(f => f, f => f.Rect);
            _dragGroup = doc.Session.Undo.Group(doc.Selected.Count == 1 ? "Move field" : "Move fields");
        }
        else if (!doc.FieldsFill && !additive && GroupBoxAt(doc, p) is { } inBox)
        {
            // Inside a radio group's box, between its buttons: the whole group, ready to drag.
            doc.SelectRadioGroup(inBox);
            _drag = Drag.Move;
            _dragPage = inBox.PageIndex;
            _dragOriginals = doc.Selected.ToDictionary(f => f, f => f.Rect);
            _dragGroup = doc.Session.Undo.Group("Move fields");
        }
        else if (!additive && LinkAt(p) is { } clicked && !(doc.FieldsFill && StartPickingText(doc, p, e.ClickCount, clicked)))
        {
            Follow(doc, clicked);
            e.Handled = true;
            return;
        }
        else if (!additive && doc.FieldsFill && _drag == Drag.SelectText)
        {
            // Started on the page's own text, under a link: picking words; a plain click still follows it.
        }
        else
        {
            if (!additive)
            {
                doc.Select(null);
                doc.SelectComment(null);
                doc.PickedText = null;
            }

            if (!additive && doc.FieldsFill && StartPickingText(doc, p, e.ClickCount, null))
            {
                // Started on the page's own text: drag across words to pick them (to copy or link).
            }
            else
            {
                _drag = Drag.Marquee;
                _marquee = new Rect(p, p);
            }
        }

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var doc = Document;
        if (doc == null)
        {
            return;
        }

        var p = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            UpdateCursor(p);
            if (doc.ColorPickTarget != null)
            {
                _pickHint = p;
                InvalidateVisual();
            }

            return;
        }

        if (_drag == Drag.Ink)
        {
            if (PageRect(_dragPage) is { } inkPage && Point.Distance(_inkPoints[^1], p) >= 1)
            {
                _inkPoints.Add(Clamp(p, inkPage));
                InvalidateVisual();
            }

            e.Handled = true;
            return;
        }

        if (!_dragMoved && Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) < 3)
        {
            return;
        }

        if (_drag == Drag.Pan)
        {
            if (_scroller != null)
            {
                var now = e.GetPosition(_scroller);
                _scroller.Offset = _panOffset + (_panStart - now);
            }

            return;
        }

        if (!_dragMoved && _copyFrom is { } source)
        {
            // Ctrl/Cmd+drag: copy the selection (with this field in it) and move the copies.
            if (!doc.Selected.Contains(source))
            {
                doc.Select(source, add: true);
            }

            doc.CopySelectionInPlace();
            _dragOriginals = doc.Selected.ToDictionary(f => f, f => f.Rect);
            _copyFrom = null;
        }

        _dragMoved = true;
        var snap = !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (_drag)
        {
            case Drag.Place:
                var page = PageRect(_dragPage)!.Value;
                _placing = new Rect(Clamp(_dragStart, page), Clamp(p, page)).Normalize();
                break;
            case Drag.Marquee:
                _marquee = new Rect(_dragStart, p).Normalize();
                break;
            case Drag.Move:
                MoveSelection(p - _dragStart, snap);
                break;
            case Drag.Resize:
                ResizeField(p, snap, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Drag.GroupBox:
                ResizeGroupBox(p);
                break;
            case Drag.SelectText:
                SelectText(doc, p);
                break;
            case Drag.DrawShape:
                _shapeEnd = Clamp(p, PageRect(_dragPage)!.Value);
                break;
            case Drag.Item when _itemHandle is StartGrip or EndGrip && _selectedItem is AddedShape draggedLine:
                _endsPreview = DraggedEnds(p, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                _itemPreview = Comment.LineBounds(_endsPreview.Value, doc.Session.EditOf(draggedLine).StrokeWidth ?? draggedLine.StrokeWidth, draggedLine.Kind == CommentKind.Arrow);
                break;
            case Drag.Item:
                _itemPreview = DraggedBounds(p, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                if (_selectedItem is { IsText: true } typed && _itemHandle >= 0)
                {
                    _itemPreview = doc.Session.TextBoundsAt(typed, _itemPreview.Value, SizingAfter(doc, typed, _itemHandle));
                }
                else if (_selectedItem is { IsText: true } moved && doc.Session.Wraps(moved))
                {
                    _itemPreview = doc.Session.TextBoundsAt(moved, _itemPreview.Value);
                }

                break;
            case Drag.TypingWidth:
                DragTypingGrip(p);
                break;
            case Drag.ShapeHandle when _movingNote is { } gripped:
                ResizeShape(gripped, Clamp(p, PageRect(_dragPage)!.Value));
                break;
            case Drag.WidenText when _movingNote is { } resized:
                resized.Rect = GripDragged(_noteStart, _typingSide, (p.X - _dragStart.X) / Scale, -(p.Y - _dragStart.Y) / Scale, ToUser(_dragPage, PageRect(_dragPage)!.Value));
                resized.Sizing = SizingAfter(_typingSizing, _typingSide);
                break;
            case Drag.MoveNote when _movingNote is { } moving:
                var bounds = PageRect(_dragPage)!.Value;
                var start = ToView(_dragPage, _noteStart);
                var extent = moving.IsTextBox ? ToView(_dragPage, TextBoxLayout.Bounds(moving)).Size
                    : moving.IsShape || moving.IsImage || moving.IsLink ? start.Size
                    : new Size(NoteIcon, NoteIcon);
                var x = Math.Clamp(start.X + p.X - _dragStart.X, bounds.Left, Math.Max(bounds.Left, bounds.Right - extent.Width));
                var y = Math.Clamp(start.Y + p.Y - _dragStart.Y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - extent.Height));
                moving.Rect = ToUser(_dragPage, new Rect(x, y, start.Width, start.Height));
                if (moving.IsLine)
                {
                    var (dx, dy) = (moving.Rect.Left - _noteStart.Left, moving.Rect.Bottom - _noteStart.Bottom);
                    moving.Ends = new PdfRect(_endsStart.Left + dx, _endsStart.Bottom + dy, _endsStart.Right + dx, _endsStart.Top + dy);
                }
                break;
        }

        InvalidateVisual();
    }

    /// <summary>Drags one corner of a box (the opposite corner stays put) or one end of a line.</summary>
    private void ResizeShape(Comment c, Point p)
    {
        if (c.IsLine)
        {
            var (x, y) = UserPoint(c.PageIndex, p);
            var ends = _shapeHandle == 0 ? _endsStart with { Left = x, Bottom = y } : _endsStart with { Right = x, Top = y };
            c.Ends = ends;
            c.Rect = Comment.LineBounds(ends, c.LineWidth, c.Kind == CommentKind.Arrow);
            return;
        }

        var start = ToView(c.PageIndex, _noteStart);
        Point[] corners = [start.TopLeft, start.TopRight, start.BottomRight, start.BottomLeft];
        var anchor = corners[(_shapeHandle + 2) % 4];
        var box = new Rect(new Point(Math.Min(anchor.X, p.X), Math.Min(anchor.Y, p.Y)), new Point(Math.Max(anchor.X, p.X), Math.Max(anchor.Y, p.Y)));
        if (c.IsImage && start.Width > 0 && start.Height > 0)
        {
            // Pictures keep their proportions: the larger of the two stretches wins.
            var scale = Math.Max(box.Width / start.Width, box.Height / start.Height);
            var size = new Size(start.Width * scale, start.Height * scale);
            box = new Rect(new Point(p.X < anchor.X ? anchor.X - size.Width : anchor.X, p.Y < anchor.Y ? anchor.Y - size.Height : anchor.Y), size);
        }
        if (box.Width >= 4 && box.Height >= 4)
        {
            c.Rect = ToUser(c.PageIndex, box);
        }
    }

    private static Comment CopyForEditing(Comment c) => new()
    {
        Kind = CommentKind.TextBox,
        PageIndex = c.PageIndex,
        Rect = c.Rect,
        FontSize = c.FontSize,
        Color = c.Color,
        Text = c.Text,
        Sizing = c.Sizing,
        VAlign = c.VAlign,
    };

    /// <summary>A plain click on linked text, picking words: follows the link if the pointer doesn't move.</summary>
    private Comment? _followOnClick;

    /// <summary>
    /// With the Select tool off the Forms tab: a press on the page's own text starts picking
    /// words (a double-click picks the word). False off the text, or before the page's text is read.
    /// </summary>
    private bool StartPickingText(DocumentViewModel doc, Point p, int clicks, Comment? link)
    {
        var page = PageAt(p);
        if (page < 0 || doc.Tool != EditorTool.Select || doc.PageTextIfReady(page) is not { } content)
        {
            return false;
        }

        var at = ToUser(page, new Rect(p, new Size(0, 0)));
        var hit = TextSelection.CharUnder(content.Chars, at.Left, at.Bottom);
        if (hit < 0)
        {
            return false;
        }

        doc.Select(null);
        doc.SelectComment(null);
        doc.PickedText = null;
        _dragPage = page;
        _followOnClick = link;
        if (clicks == 2)
        {
            var (from, to) = TextSelection.WordAt(content.Chars, hit);
            doc.PickedText = new PickedText(page, TextSelection.Lines(content.Chars, from, to), TextSelection.Text(content.Chars, from, to));
            _followOnClick = null;
            _drag = Drag.None;
            return true;
        }

        _drag = Drag.SelectText;
        _textFrom = -1;
        _textLines = [];
        return true;
    }

    private void SelectText(DocumentViewModel doc, Point p)
    {
        if (doc.PageTextIfReady(_dragPage) is not { } content)
        {
            return;
        }

        var page = PageRect(_dragPage)!.Value;
        var start = ToUser(_dragPage, new Rect(Clamp(_dragStart, page), new Size(0, 0)));
        var now = ToUser(_dragPage, new Rect(Clamp(p, page), new Size(0, 0)));
        if (_textFrom < 0)
        {
            _textFrom = TextSelection.CharAt(content.Chars, start.Left, start.Bottom);
        }

        var to = TextSelection.CharAt(content.Chars, now.Left, now.Bottom);
        if (_textFrom < 0 || to < 0)
        {
            _textLines = [];
            return;
        }

        _textLines = TextSelection.Lines(content.Chars, _textFrom, to);
        _textQuote = TextSelection.Text(content.Chars, _textFrom, to);
    }

    private static Point Clamp(Point p, Rect r) => new(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));

    /// <summary>The link under the pointer: outlined, with where it goes beside it.</summary>
    private Comment? _hoverLink;

    /// <summary>For the UI check: the link the pointer is on, if any.</summary>
    internal Comment? HoverLinkForCheck => _hoverLink;

    private void HoverLink(Comment? link)
    {
        if (!ReferenceEquals(link, _hoverLink))
        {
            _hoverLink = link;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (Document != null)
        {
            HoverLink(null);
            HoverBox(null);
        }
    }

    /// <summary>Where a link goes, in words: its address, or the page.</summary>
    /// <summary>How to open a link while editing: Ctrl+click (Cmd+click on a Mac), as in Word.</summary>
    private static readonly string OpenWithKey = OperatingSystem.IsMacOS() ? "   ·   Cmd+click to open" : "   ·   Ctrl+click to open";

    private static string LinkWords(Comment link) => link.Link switch
    {
        { Uri: { } uri } when uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) => "Email " + Uri.UnescapeDataString(uri[7..]),
        { Uri: { } uri } when uri.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) => "Call " + Uri.UnescapeDataString(uri[4..]),
        { Uri: { } uri } => uri,
        { Page: >= 0 } target => $"Go to page {target.Page + 1}",
        _ => "Link",
    };

    private void DrawHoverLink(DrawingContext context, DocumentViewModel doc)
    {
        // Not while the bar is up: it offers what the tag would say, and the tag would show behind it.
        if (_hoverLink is not { } link || doc.Tool == EditorTool.Link || ReferenceEquals(doc.SelectedComment, link) || link.PageIndex >= _pageTops.Length || _bar is { IsVisible: true })
        {
            return;
        }

        foreach (var line in LinkBoxes(link))
        {
            context.DrawRectangle(LinkFill, LinkPen, line);
        }

        var box = LinkBoxes(link).Last();
        var words = Text(LinkWords(link) + (doc.Tool == EditorTool.EditContent ? OpenWithKey : "") + "   ·   Right-click to edit or remove", 11, Brushes.White, Typeface.Default);
        var width = Math.Min(words.Width, 420);
        var tag = new Rect(box.X, box.Bottom + 4, width + 12, words.Height + 6);
        if (tag.Bottom > Bounds.Height - 4)
        {
            tag = tag.WithY(box.Y - tag.Height - 4);
        }

        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(225, 40, 40, 40)), null, tag, 4, 4);
        using (context.PushClip(tag.Deflate(new Thickness(6, 0))))
        {
            context.DrawText(words, new Point(tag.X + 6, tag.Y + 3));
        }
    }

    /// <summary>The pointer is on the page's own text (read on the way, so a press can pick it).</summary>
    private bool OverPageText(DocumentViewModel doc, Point p)
    {
        var page = PageAt(p);
        if (page < 0 || doc.PageTextIfReady(page) is not { } content)
        {
            return false;
        }

        var at = ToUser(page, new Rect(p, new Size(0, 0)));
        return TextSelection.CharUnder(content.Chars, at.Left, at.Bottom) >= 0;
    }

    private void HoverBox(Comment? box)
    {
        if (!ReferenceEquals(box, _hoverBox))
        {
            _hoverBox = box;
            InvalidateVisual();
        }
    }

    private void UpdateCursor(Point p)
    {
        var doc = Document!;
        HoverLink(doc.Tool != EditorTool.Link && FieldAt(p) == null ? LinkAt(p) : null);
        HoverBox(TextBoxes().LastOrDefault(c => !ReferenceEquals(c, _boxTarget) && ToView(c.PageIndex, TextBoxLayout.Bounds(c)).Inflate(2).Contains(p)));
        if (doc.ColorPickTarget != null || doc.IsInkTool)
        {
            Cursor = ToolCursor();
            return;
        }

        if (TypingGripAt(p) is { } typingGrip)
        {
            Cursor = new Cursor(GripCursor(typingGrip));
            return;
        }

        if (FillsHere(doc, p) || doc.IsFillMode)
        {
            Cursor = FillsHere(doc, p) && FieldAt(p) is { } f
                ? new Cursor(f.IsTextLike ? StandardCursorType.Ibeam : StandardCursorType.Hand)
                : doc.IsFillMode ? (LinkAt(p) != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default) : ToolCursor();
            return;
        }

        if (doc.Tool == EditorTool.EditContent)
        {
            var grip = ItemHandleAt(doc, p);
            var hover = grip != null ? _selectedItem : ItemAt(doc, p);
            if (!ReferenceEquals(hover, _hoverItem))
            {
                _hoverItem = hover;
                InvalidateVisual();
            }

            Cursor = grip is { } code ? new Cursor(GripCursor(code))
                : hover is { IsText: true } && !OnTextBorder(doc, hover, p) ? new Cursor(StandardCursorType.Ibeam)
                : hover != null ? new Cursor(StandardCursorType.SizeAll)
                : Cursor.Default;
        }
        else if (doc.Tool != EditorTool.Select)
        {
            Cursor = ToolCursor();
        }
        else if (doc.FieldsFill && LinkAt(p) == null && FieldAt(p) == null && OverPageText(doc, p))
        {
            Cursor = new Cursor(StandardCursorType.Ibeam);
        }
        else if (RadioGroupTagAt(doc, p) != null || OnSelectionGrip(doc, p))
        {
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        else if (GroupAddAt(doc, p) != null)
        {
            Cursor = new Cursor(StandardCursorType.Hand);
        }
        else if (HandleAt(p) is { } h)
        {
            Cursor = new Cursor(HandleCursors[h.Handle]);
        }
        else if (GroupBoxCornerAt(doc, p) is { } overCorner)
        {
            Cursor = new Cursor(overCorner.Corner is 0 or 2 ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner);
        }
        else if (FieldAt(p) == null && GroupBoxAt(doc, p) != null)
        {
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        else
        {
            Cursor = ShapeHandleAt(p) is { } overGrip ? new Cursor(overGrip.Shape.IsLine ? StandardCursorType.Cross
                    : overGrip.Handle is 0 or 2 ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner)
                : TextBoxGripAt(p) is { } textBoxGrip ? new Cursor(GripCursor(textBoxGrip.Code))
                : ShapeAt(p) != null || ImageAt(p) != null ? new Cursor(StandardCursorType.SizeAll)
                : NoteAt(p) != null || TextBoxAt(p) != null || (!doc.FieldsFill && FieldAt(p) != null) ? new Cursor(StandardCursorType.SizeAll)
                : LinkAt(p) != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var doc = Document;
        if (doc == null || _drag == Drag.None)
        {
            return;
        }

        // Finish the gesture before letting go of the pointer: losing capture resets the drag state.
        var drag = _drag;
        _drag = Drag.None;
        if (drag == Drag.Ink)
        {
            // In page space, thinned to about one point in two pixels: smooth curves join them.
            var points = Ink.Thin([.. _inkPoints.Select(v => UserPoint(_dragPage, v))], 1.5 / Scale);
            _inkPoints.Clear();
            e.Pointer.Capture(null);
            doc.AddInk(_dragPage, points);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (_copyFrom is { } toggled)
        {
            // Ctrl/Cmd+click without a drag adds the field to the selection or takes it out.
            doc.Select(toggled, add: true);
            _copyFrom = null;
        }

        switch (drag)
        {
            case Drag.Item:
                ReleaseEditContent(doc);
                break;
            case Drag.Place:
                // Shift keeps the tool for placing several fields in a row.
                PlaceField(doc, keepTool: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Drag.TypingWidth:
                if (_typingSide == MoveGrip && _lineEditor != null && _editingLine is { } movedText && !_editingDraft)
                {
                    doc.CarryLinks(movedText.PageIndex, _typingStart, doc.Session.BoundsOf(movedText));
                }

                ((Control?)_lineEditor ?? _boxEditor)?.Focus();
                break;
            case Drag.Pan:
                Cursor = ToolCursor();
                if (doc.Tool == EditorTool.Hand && Point.Distance(e.GetPosition(this), _dragStart) < 4 && LinkAt(_dragStart) is { } handLink)
                {
                    Follow(doc, handLink);
                }

                break;
            case Drag.DrawShape when doc.Tool == EditorTool.RedactArea:
                if (Math.Abs(_shapeEnd.X - _dragStart.X) >= 4 || Math.Abs(_shapeEnd.Y - _dragStart.Y) >= 4)
                {
                    doc.AddRedactionMarks(_dragPage, [Upright(DrawnShape(_dragStart, _shapeEnd))]);
                }

                break;
            case Drag.DrawShape when ShapeKind(doc.Tool) is { } shapeKind:
                var end = _shapeEnd;
                if (Math.Abs(end.X - _dragStart.X) < 4 && Math.Abs(end.Y - _dragStart.Y) < 4)
                {
                    // A click, not a drag: a shape of a usual size.
                    var line = shapeKind is CommentKind.Line or CommentKind.Arrow;
                    end = _dragStart + new Point(120 * Scale, line ? 0 : 70 * Scale);
                }

                if (shapeKind == CommentKind.Link)
                {
                    _ = doc.AddLinkAsync(_dragPage, DrawnShape(_dragStart, end));
                    break;
                }

                if (doc.IsPageShapeTool)
                {
                    doc.AddPageShape(shapeKind, _dragPage, DrawnShape(_dragStart, end));
                    break;
                }

                doc.AddShape(shapeKind, _dragPage, DrawnShape(_dragStart, end));
                if (!_shapeKeepTool)
                {
                    doc.Tool = EditorTool.Select;
                }

                break;
            case Drag.SelectText when !doc.IsMarkupTool:
                if (_textLines.Count > 0 && _dragMoved)
                {
                    doc.PickedText = new PickedText(_dragPage, [.. _textLines], _textQuote);
                }
                else if (_followOnClick is { } followed && !_dragMoved)
                {
                    Follow(doc, followed);
                }

                _followOnClick = null;
                break;
            case Drag.SelectText when _textLines.Count > 0 && doc.Tool == EditorTool.RedactText:
                doc.AddRedactionMarks(_dragPage, _textLines.Select(r => new PdfRect(r.Left - 1, r.Bottom - 1, r.Right + 1, r.Top + 1)));
                break;
            case Drag.SelectText when _textLines.Count > 0:
                var kind = doc.Tool switch
                {
                    EditorTool.Underline => CommentKind.Underline,
                    EditorTool.StrikeOut => CommentKind.StrikeOut,
                    _ => CommentKind.Highlight,
                };
                doc.AddMarkup(kind, _dragPage, _textLines, _textQuote);
                break;
            case Drag.Marquee when _marquee is { } m:
                doc.SelectMany(doc.Session.Fields.Where(f => f.PageIndex < _pageTops.Length && m.Intersects(FieldViewRect(f))), add: true);
                break;
        }

        if (drag is Drag.Move or Drag.Resize)
        {
            FitGroupBoxes(doc, _dragOriginals.Keys.Concat(doc.Selected));
        }

        _boxOriginals = null;
        _dragGroup?.Dispose();
        _dragGroup = null;
        _movingNote = null;
        _textLines = [];
        _marquee = null;
        _placing = null;
        _guides.Clear();
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragGroup?.Dispose();
        _dragGroup = null;
        _boxOriginals = null;
        _drag = Drag.None;
        _textLines = [];
        _copyFrom = null;
        _marquee = null;
        _placing = null;
        _guides.Clear();
        InvalidateVisual();
    }

    /// <summary>The box dragged out for text, if the drag was wide enough to mean one (a click otherwise).</summary>
    private Rect? DrawnTextBox() => _dragMoved && _placing is { Width: >= 12 } drawn ? drawn : null;

    private void PlaceField(DocumentViewModel doc, bool keepTool)
    {
        var page = PageRect(_dragPage)!.Value;
        if (doc.Tool == EditorTool.PageText)
        {
            AddedText text;
            if (DrawnTextBox() is { } textArea)
            {
                // The drawn width is the wrap width; the text grows down from the drawn top.
                var box = ToUser(_dragPage, textArea);
                text = new AddedText(_dragPage, box with { Bottom = box.Top - doc.PageTextStyle.Size * DocumentSession.AddedLineSpacing });
            }
            else
            {
                var (x, y) = UserPoint(_dragPage, _dragStart);
                var right = ToUser(_dragPage, page).Right - 36;
                var width = Math.Max(72, Math.Min(300, right - x));
                var size = doc.PageTextStyle.Size;
                text = new AddedText(_dragPage, new PdfRect(x, y + size * 0.6 - size, x + width, y + size * 0.6)) { Sizing = TextSizing.AutoWidth };
            }

            OpenTextEditor(doc, text, draft: true);
            return;
        }

        if (doc.Tool == EditorTool.AddText)
        {
            var corner = ToUser(_dragPage, new Rect(Clamp(_dragStart, page), new Size(0, 0)));
            var draft = doc.NewTextBox(_dragPage, corner.Left, corner.Top, ToUser(_dragPage, page).Right);
            if (DrawnTextBox() is { } boxArea)
            {
                // The drawn box: its width to wrap in, the height fitting the words, as drawn page text is.
                draft.Rect = ToUser(_dragPage, boxArea);
                draft.Sizing = TextSizing.AutoHeight;
            }

            if (!keepTool)
            {
                doc.Tool = EditorTool.Select;
            }

            // On the page and picked straight away, so its settings show while it is typed.
            doc.AddTextBoxDraft(draft);
            OpenBoxEditor(doc, draft, CopyForEditing(draft), isNew: true);
            return;
        }

        if (doc.Tool == EditorTool.Note)
        {
            var size = DocumentViewModel.NoteSize * Scale;
            var at = new Rect(Math.Clamp(_dragStart.X, page.Left, page.Right - size), Math.Clamp(_dragStart.Y, page.Top, page.Bottom - size), size, size);
            var user = ToUser(_dragPage, at);
            doc.AddComment(_dragPage, user.Left, user.Top);
            if (!keepTool)
            {
                doc.Tool = EditorTool.Select;
            }

            return;
        }

        var kind = DocumentViewModel.KindOf(doc.Tool);
        Rect view;
        if (_dragMoved && _placing is { Width: > 4, Height: > 4 } drawn)
        {
            view = drawn;
        }
        else
        {
            // A click: the default size, its top-left corner at the click, kept on the page.
            var (w, h) = DocumentViewModel.DefaultSize(doc.Tool);
            var s = Scale;
            var rotated = Pages[_dragPage].Geometry.Rotate is 90 or 270;
            var (vw, vh) = rotated ? (h * s, w * s) : (w * s, h * s);
            var x = Math.Clamp(_dragStart.X, page.Left, Math.Max(page.Left, page.Right - vw));
            var y = Math.Clamp(_dragStart.Y, page.Top, Math.Max(page.Top, page.Bottom - vh));
            view = new Rect(x, y, Math.Min(vw, page.Width), Math.Min(vh, page.Height));
        }

        doc.AddField(kind, _dragPage, ToUser(_dragPage, view), multiline: doc.Tool == EditorTool.MultilineText);
        if (!keepTool)
        {
            doc.Tool = EditorTool.Select;
        }
    }

    /// <summary>Moves every selected field by the drag, snapping the primary field's edges to neighbours.</summary>
    private void MoveSelection(Vector delta, bool snap)
    {
        var doc = Document!;
        var primary = doc.Primary!;
        var start = ToView(primary.PageIndex, _dragOriginals[primary]);
        var moved = start.Translate(delta);
        _guides.Clear();
        if (snap && doc.Selected.All(f => f.PageIndex == primary.PageIndex))
        {
            var (dx, dy) = Snap(primary.PageIndex, x: [moved.Left, moved.Center.X, moved.Right], y: [moved.Top, moved.Center.Y, moved.Bottom]);
            delta += new Vector(dx, dy);
        }

        foreach (var (f, original) in _dragOriginals)
        {
            if (f.PageIndex >= _pageTops.Length)
            {
                continue;
            }

            var v = ToView(f.PageIndex, original).Translate(delta);
            var fp = PageRect(f.PageIndex)!.Value;
            // Fields stay on their page.
            v = new Rect(Math.Clamp(v.X, fp.Left, Math.Max(fp.Left, fp.Right - v.Width)), Math.Clamp(v.Y, fp.Top, Math.Max(fp.Top, fp.Bottom - v.Height)), v.Width, v.Height);
            f.Rect = ToUser(f.PageIndex, v);
        }

        // A group moved whole takes its box along.
        _boxOriginals ??= MovingBoxes(doc);
        foreach (var (f, box) in _boxOriginals)
        {
            f.GroupBox = ToUser(f.PageIndex, ToView(f.PageIndex, box).Translate(delta));
        }
    }

    private void ResizeField(Point p, bool snap, bool keepRatio)
    {
        var (field, original) = _dragOriginals.First();
        var o = ToView(field.PageIndex, original);
        double left = o.Left, top = o.Top, right = o.Right, bottom = o.Bottom;
        _guides.Clear();
        if (snap)
        {
            var (dx, dy) = Snap(field.PageIndex, x: [p.X], y: [p.Y]);
            p += new Vector(dx, dy);
        }

        if (_handle is 0 or 6 or 7) left = p.X;
        if (_handle is 2 or 3 or 4) right = p.X;
        if (_handle is 0 or 1 or 2) top = p.Y;
        if (_handle is 4 or 5 or 6) bottom = p.Y;

        if (keepRatio && _handle is 0 or 2 or 4 or 6 && o.Height > 0)
        {
            var ratio = o.Width / o.Height;
            var w = Math.Abs(right - left);
            var hNew = w / ratio;
            if (_handle is 0 or 2) top = bottom - hNew; else bottom = top + hNew;
        }

        var min = 6.0;
        var r = new Rect(new Point(Math.Min(left, right), Math.Min(top, bottom)), new Point(Math.Max(left, right), Math.Max(top, bottom)));
        if (r.Width < min) r = r.WithWidth(min);
        if (r.Height < min) r = r.WithHeight(min);
        var page = PageRect(field.PageIndex)!.Value;
        if (field.Kind == FieldKind.Radio)
        {
            ResizeRadioGroup(field, o, r, page);
            return;
        }

        r = r.Intersect(page);
        if (r.Width > 1 && r.Height > 1)
        {
            field.Rect = ToUser(field.PageIndex, r);
        }
    }

    /// <summary>
    /// A radio button stays square, the side opposite the handle in place, and the rest of its
    /// group take the same size around their own centres, so the group stays lined up.
    /// </summary>
    private void ResizeRadioGroup(FormField field, Rect o, Rect r, Rect page)
    {
        var side = Math.Min(_handle is 1 or 5 ? r.Height : _handle is 3 or 7 ? r.Width : Math.Max(r.Width, r.Height), Math.Min(page.Width, page.Height));
        var x = _handle is 0 or 6 or 7 ? o.Right - side : o.Left;
        var y = _handle is 0 or 1 or 2 ? o.Bottom - side : o.Top;
        field.Rect = ToUser(field.PageIndex, KeepOn(new Rect(x, y, side, side), page));
        foreach (var (other, original) in _dragOriginals.Where(kv => kv.Key != field && kv.Key.PageIndex < _pageTops.Length))
        {
            var centre = ToView(other.PageIndex, original).Center;
            other.Rect = ToUser(other.PageIndex, KeepOn(new Rect(centre.X - side / 2, centre.Y - side / 2, side, side), PageRect(other.PageIndex)!.Value));
        }
    }

    private static Rect KeepOn(Rect r, Rect page) =>
        new(Math.Clamp(r.X, page.Left, Math.Max(page.Left, page.Right - r.Width)), Math.Clamp(r.Y, page.Top, Math.Max(page.Top, page.Bottom - r.Height)), r.Width, r.Height);

    /// <summary>
    /// The smallest shift (in view pixels) that lines one of the given x / y positions up with an
    /// edge or centre of another field on the page, or the page's centre. Draws a guide for each.
    /// </summary>
    private (double Dx, double Dy) Snap(int page, double[] x, double[] y)
    {
        var doc = Document!;
        var others = doc.Session.Fields.Where(f => f.PageIndex == page && !doc.Selected.Contains(f)).Select(FieldViewRect).ToList();
        var pageRect = PageRect(page)!.Value;
        var xs = others.SelectMany(r => new[] { r.Left, r.Center.X, r.Right }).Append(pageRect.Center.X).ToList();
        var ys = others.SelectMany(r => new[] { r.Top, r.Center.Y, r.Bottom }).Append(pageRect.Center.Y).ToList();

        double? bestX = null, bestY = null;
        double targetX = 0, targetY = 0;
        foreach (var candidate in x)
        {
            foreach (var t in xs)
            {
                var d = t - candidate;
                if (Math.Abs(d) <= SnapPixels && (bestX == null || Math.Abs(d) < Math.Abs(bestX.Value)))
                {
                    bestX = d;
                    targetX = t;
                }
            }
        }

        foreach (var candidate in y)
        {
            foreach (var t in ys)
            {
                var d = t - candidate;
                if (Math.Abs(d) <= SnapPixels && (bestY == null || Math.Abs(d) < Math.Abs(bestY.Value)))
                {
                    bestY = d;
                    targetY = t;
                }
            }
        }

        if (bestX != null)
        {
            _guides.Add((new Point(targetX, pageRect.Top), new Point(targetX, pageRect.Bottom)));
        }

        if (bestY != null)
        {
            _guides.Add((new Point(pageRect.Left, targetY), new Point(pageRect.Right, targetY)));
        }

        return (bestX ?? 0, bestY ?? 0);
    }

    // ---- Right-click menus ---------------------------------------------------------------

    private static readonly (EditorTool Tool, string Label)[] AddableFields =
    [
        (EditorTool.Text, "Text field"),
        (EditorTool.MultilineText, "Multi-line text"),
        (EditorTool.CheckBox, "Check box"),
        (EditorTool.Radio, "Radio button"),
        (EditorTool.Dropdown, "Dropdown"),
        (EditorTool.ListBox, "List box"),
        (EditorTool.Date, "Date"),
        (EditorTool.Signature, "Signature"),
    ];

    /// <summary>
    /// Right-click (or the menu key): on a field, what can be done to the selection; on the page,
    /// paste and adding a field right there.
    /// </summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var doc = Document;
        if (doc == null || doc.IsFillMode || _drag != Drag.None)
        {
            return;
        }

        var p = e.TryGetPosition(this, out var at) ? at : doc.Primary is { } primary ? FieldViewRect(primary).Center : default;
        var cmd = PlatformKeys.Command;
        var items = new List<Control>();
        if (LinkMenu(doc, p, cmd) is { Count: > 0 } linkItems)
        {
            items.AddRange(linkItems);
        }
        else if (!doc.FieldsFill && FieldAt(p) is { } field)
        {
            if (!doc.Selected.Contains(field))
            {
                doc.Select(field);
            }

            items.Add(Item("Cut", doc.CutCommand, new KeyGesture(Key.X, cmd)));
            items.Add(Item("Copy", doc.CopyCommand, new KeyGesture(Key.C, cmd)));
            items.Add(Item("Paste", doc.PasteCommand, new KeyGesture(Key.V, cmd)));
            items.Add(Item("Duplicate", doc.DuplicateCommand, new KeyGesture(Key.D, cmd)));
            items.Add(Item("Duplicate Across Pages", doc.DuplicateAcrossPagesCommand));
            items.Add(Item("Delete", doc.DeleteCommand, new KeyGesture(Key.Delete)));
            items.Add(new Separator());
            if (doc.HasMultipleSelected)
            {
                items.Add(new MenuItem
                {
                    Header = "Align",
                    ItemsSource = new Control[]
                    {
                        Item("Left Edges", doc.AlignLeftCommand),
                        Item("Centers", doc.AlignCenterCommand),
                        Item("Right Edges", doc.AlignRightCommand),
                        new Separator(),
                        Item("Top Edges", doc.AlignTopCommand),
                        Item("Middles", doc.AlignMiddleCommand),
                        Item("Bottom Edges", doc.AlignBottomCommand),
                        new Separator(),
                        Item("Same Size", doc.SameSizeCommand),
                    },
                });
            }

            items.Add(new MenuItem
            {
                Header = "Tab Order",
                ItemsSource = new Control[] { Item("Earlier", doc.TabEarlierCommand), Item("Later", doc.TabLaterCommand) },
            });
            items.Add(new Separator());
            var properties = new MenuItem { Header = "Properties…" };
            properties.Click += (_, _) => EditPropertiesRequested?.Invoke(this, EventArgs.Empty);
            items.Add(properties);
        }
        else
        {
            var page = PageAt(p);
            items.Add(Item("Paste", doc.PasteCommand, new KeyGesture(Key.V, cmd)));
            items.Add(Item("Select All on This Page", doc.SelectAllCommand, new KeyGesture(Key.A, cmd)));
            if (page >= 0)
            {
                items.Add(new Separator());
                var add = new MenuItem { Header = "Add a Field Here" };
                add.ItemsSource = AddableFields.Select(t =>
                {
                    var item = new MenuItem { Header = t.Label };
                    item.Click += (_, _) => PlaceAt(doc, t.Tool, page, p);
                    return item;
                }).ToList();
                items.Add(add);
            }
        }

        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
        LastMenu = menu;
        menu.Open(this);
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>The menu shown last (for the UI check).</summary>
    internal ContextMenu? LastMenu { get; private set; }

    private static MenuItem Item(string header, System.Windows.Input.ICommand command, KeyGesture? gesture = null) =>
        new() { Header = header, Command = command, InputGesture = gesture };

    private static MenuItem Item(string header, Action click, KeyGesture? gesture = null)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>
    /// The right-click menu's link part, as in Word: on a link, Edit, Open, Copy Address and
    /// Remove; on picked words, Copy and Link; on a picture, shape or text box, Link.
    /// </summary>
    private List<Control> LinkMenu(DocumentViewModel doc, Point p, KeyModifiers cmd)
    {
        var link = new KeyGesture(Key.K, cmd);
        if (LinkAt(p) is { } on && (doc.FieldsFill || FieldAt(p) == null))
        {
            return
            [
                Item("Edit Link…", () => _ = doc.EditLinkAsync(on), link),
                Item("Open Link", () => doc.FollowLink(on)),
                Item("Copy Address", () => doc.CopyLinkAddress(on)),
                new Separator(),
                Item("Remove Link", () => doc.RemoveLink(on)),
            ];
        }

        if (doc.PickedText is { } words && words.Lines.Any(q => ToView(words.Page, q).Inflate(2).Contains(p)))
        {
            return [Item("Copy", doc.CopyCommand, new KeyGesture(Key.C, cmd)), Item("Link…", doc.LinkCommand, link)];
        }

        if (doc.FieldsFill && (ImageAt(p) ?? ShapeAt(p) ?? TextBoxAt(p)) is { } item && DocumentViewModel.Linkable(item))
        {
            doc.SelectComment(item);
            var linked = doc.LinkOver(item.PageIndex, item.Rect) != null;
            return [Item(linked ? "Edit Link…" : "Link…", doc.LinkCommand, link), new Separator(), Item("Delete", () => doc.DeleteComment(item), new KeyGesture(Key.Delete))];
        }

        if (doc.Tool == EditorTool.EditContent && ItemAt(doc, p) is { } piece)
        {
            _selectedItem = piece;
            InvalidateVisual();
            var linked = doc.LinkOver(piece.PageIndex, doc.Session.BoundsOf(piece)) != null;
            return [Item(linked ? "Edit Link…" : "Link…", doc.LinkCommand, link), new Separator(), Item("Delete", () => DeleteSelectedItem(doc), new KeyGesture(Key.Delete))];
        }

        return [];
    }

    /// <summary>Places a field of the default size with its top-left corner at a point.</summary>
    private void PlaceAt(DocumentViewModel doc, EditorTool tool, int page, Point p)
    {
        doc.IsFillMode = false;
        doc.Tool = tool;
        _dragPage = page;
        _dragStart = p;
        _dragMoved = false;
        PlaceField(doc, keepTool: false);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var doc = Document;
        var command = PlatformKeys.Command;
        if (doc == null || !e.KeyModifiers.HasFlag(command) || _scroller == null)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        // Zoom about the pointer: the point under it stays under it.
        var p = e.GetPosition(this);
        var before = Scale;
        doc.SetZoom(doc.Zoom * (e.Delta.Y > 0 ? 1.1 : 1 / 1.1));
        var ratio = Scale / before;
        var offset = _scroller.Offset;
        var inView = p - new Point(offset.X, offset.Y);
        var target = new Point(p.X * ratio, p.Y * ratio);
        Dispatcher.UIThread.Post(() => _scroller.Offset = new Vector(Math.Max(0, target.X - inView.X), Math.Max(0, target.Y - inView.Y)), DispatcherPriority.Render);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var doc = Document;
        if (doc == null || e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape && doc.PickedText != null)
        {
            doc.PickedText = null;
            e.Handled = true;
            return;
        }

        if (doc.Tool == EditorTool.EditContent && _selectedItem != null && !doc.IsFillMode)
        {
            var nudge = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            switch (e.Key)
            {
                case Key.Escape:
                    _selectedItem = null;
                    InvalidateVisual();
                    break;
                case Key.Delete or Key.Back:
                    DeleteSelectedItem(doc);
                    break;
                case Key.OemCloseBrackets or Key.OemOpenBrackets when e.KeyModifiers.HasFlag(PlatformKeys.Command) && doc.ItemSettings is { } layered:
                    var shifted = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                    var command = e.Key == Key.OemCloseBrackets
                        ? shifted ? layered.BringToFrontCommand : layered.BringForwardCommand
                        : shifted ? layered.SendToBackCommand : layered.SendBackwardCommand;
                    if (command.CanExecute(null))
                    {
                        command.Execute(null);
                    }

                    break;
                case Key.Left or Key.Right or Key.Up or Key.Down:
                    NudgeSelectedItem(doc, e.Key switch { Key.Left => -nudge, Key.Right => nudge, _ => 0 }, e.Key switch { Key.Up => nudge, Key.Down => -nudge, _ => 0 });
                    break;
                default:
                    return;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && doc.ColorPickTarget != null)
        {
            doc.ColorPickTarget = null;
            _pickHint = null;
            Cursor = ToolCursor();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (doc.Tool != EditorTool.Select)
            {
                doc.Tool = EditorTool.Select;
            }
            else
            {
                doc.Select(null);
                doc.SelectComment(null);
            }

            e.Handled = true;
            return;
        }

        if (doc.SelectedRedaction is { } picked && e.Key is Key.Delete or Key.Back)
        {
            doc.RemoveRedactionMark(picked);
            e.Handled = true;
            return;
        }

        if (doc.SelectedComment is { } comment && !doc.IsFillMode)
        {
            if (e.Key is Key.Delete or Key.Back)
            {
                doc.DeleteComment(comment);
                e.Handled = true;
            }
            else if (e.Key is Key.OemCloseBrackets or Key.OemOpenBrackets && e.KeyModifiers.HasFlag(PlatformKeys.Command))
            {
                var shifted = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                doc.Session.ArrangeComment(comment, e.Key == Key.OemCloseBrackets
                    ? shifted ? PDFinium.Core.Text.Arrange.Front : PDFinium.Core.Text.Arrange.Forward
                    : shifted ? PDFinium.Core.Text.Arrange.Back : PDFinium.Core.Text.Arrange.Backward);
                e.Handled = true;
            }

            return;
        }

        if (doc.IsFillMode || doc.Selected.Count == 0)
        {
            return;
        }

        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var (dx, dy) = e.Key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => (0, 0),
        };
        if (dx != 0 || dy != 0)
        {
            // Arrow keys move in view directions; convert to page space for rotated pages.
            var g = Pages[doc.Primary!.PageIndex].Geometry;
            var (ux0, uy0) = g.ToUser(0, 0);
            var (ux1, uy1) = g.ToUser(dx, dy);
            doc.Nudge(ux1 - ux0, uy1 - uy0);
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back)
        {
            doc.DeleteCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---- Fill mode -----------------------------------------------------------------------

    /// <summary>
    /// Whether a click here fills a field: in Preview & Fill always; elsewhere off the Forms tab,
    /// with Select or Hand. Every other tool works on the page, even over a field.
    /// </summary>
    private bool FillsHere(DocumentViewModel doc, Point p) =>
        doc.FieldsFill && (doc.IsFillMode || doc.Tool is EditorTool.Select or EditorTool.Hand) && FieldAt(p) is { ReadOnly: false };

    private void FillAt(Point p)
    {
        CloseEditor(commit: true);
        if (FieldAt(p) is not { ReadOnly: false } f)
        {
            return;
        }

        if (f.Kind == FieldKind.Signature)
        {
            if (Document is { SignField: { } sign })
            {
                _ = sign(f);
            }

            return;
        }

        Fill(f);
    }

    private void Fill(FormField f)
    {
        var doc = Document!;
        switch (f.Kind)
        {
            case FieldKind.CheckBox:
                f.Value = f.IsOn ? "" : f.ExportValue;
                break;
            case FieldKind.Radio:
                using (doc.Session.Undo.Group("Fill field"))
                {
                    foreach (var other in doc.Session.Fields.Where(o => o.Kind == FieldKind.Radio && o.Name == f.Name && o != f))
                    {
                        other.Value = "";
                    }

                    f.Value = f.ExportValue;
                }

                break;
            case FieldKind.Text or FieldKind.Date:
                OpenTextEditor(f);
                break;
            case FieldKind.Dropdown or FieldKind.ListBox:
                OpenChoiceEditor(f);
                break;
        }

        InvalidateVisual();
    }

    private void OpenTextEditor(FormField f)
    {
        var s = Scale;
        var view = Pages[f.PageIndex].Geometry.Rotate is 90 or 270 ? (W: f.Rect.Top - f.Rect.Bottom, H: f.Rect.Right - f.Rect.Left) : (W: f.Rect.Right - f.Rect.Left, H: f.Rect.Top - f.Rect.Bottom);
        var box = new TextBox
        {
            Text = f.Value,
            FontFamily = FontFamilyFor(f.Font),
            FontSize = Math.Max(6, AppearanceBuilder.TextSize(f, f.Value.Length > 0 ? f.Value : "Mg", view.W, view.H) * s),
            AcceptsReturn = f.Multiline,
            TextWrapping = f.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxLength = f.MaxLength,
            Padding = new Thickness(AppearanceBuilder.Padding * s, 0),
            MinHeight = 0,
            MinWidth = 0,
            VerticalContentAlignment = f.Multiline ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Center,
            TextAlignment = f.Align switch { TextAlign.Center => Avalonia.Media.TextAlignment.Center, TextAlign.Right => Avalonia.Media.TextAlignment.Right, _ => Avalonia.Media.TextAlignment.Left },
            PlaceholderText = f.Kind == FieldKind.Date ? f.DateFormat : null,
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseEditor(commit: false);
                Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && !f.Multiline)
            {
                CloseEditor(commit: true);
                Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Tab)
            {
                MoveFill(f, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => CloseIfFocusLeft(box);
        ShowEditor(f, box);
        box.SelectAll();
        if (f.Kind == FieldKind.Date)
        {
            OpenDatePicker(f, box);
        }
    }

    private Avalonia.Controls.Primitives.Popup? _datePopup;

    /// <summary>For the UI check: the calendar open under a date field being filled.</summary>
    internal Avalonia.Controls.Calendar? DatePickerForCheck => _datePopup == null ? null : _datePickerCalendar;

    private Avalonia.Controls.Calendar? _datePickerCalendar;
    private (Button Name, ListBox List, Flyout Flyout)? _datePickerMonth;
    private NumericUpDown? _datePickerYear;
    private Button? _datePickerToday;

    /// <summary>For the UI check: the calendar's month list, year box and Today button.</summary>
    private TextBlock? _datePickerMonthName;

    /// <summary>For the UI check: the month name shown, and whether it has the room it needs.</summary>
    internal (string? Text, bool Fits) DateMonthNameForCheck => _datePickerMonthName is { } t ? (t.Text, t.Bounds.Width + 0.5 >= t.DesiredSize.Width) : (null, false);

    /// <summary>For the UI check: the text in the date field being filled.</summary>
    internal string? DateTypedForCheck => _datePopup != null && _editor is TextBox typed ? typed.Text : null;

    internal bool DateMonthListOpenForCheck => _datePickerMonth?.Flyout.IsOpen == true;

    internal (Button? Month, ListBox? Months, NumericUpDown? Year, Button? Today) DatePickerControlsForCheck =>
        _datePopup == null ? (null, null, null, null) : (_datePickerMonth?.Name, _datePickerMonth?.List, _datePickerYear, _datePickerToday);

    /// <summary>
    /// Hides a calendar's own title row (month and year, its arrows) once its template is built:
    /// the picker shows its own. If the template isn't as expected, the title just stays.
    /// </summary>
    private static void HideCalendarTitle(Avalonia.Controls.Calendar calendar)
    {
        void Hide(object? sender, EventArgs e)
        {
            if (calendar.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_HeaderButton") is not { Parent: Grid title })
            {
                return;
            }

            calendar.LayoutUpdated -= Hide;
            title.IsVisible = false;
            if (title.Parent is Grid { RowDefinitions.Count: > 1 } body && Grid.GetRow(title) == 0)
            {
                body.RowDefinitions[0].Height = GridLength.Auto;
            }
        }

        calendar.LayoutUpdated += Hide;
    }

    private bool InDatePicker(Visual? v) => v != null && _datePopup?.Child is Visual picker && (picker == v || picker.IsVisualAncestorOf(v));

    /// <summary>
    /// Once focus has settled: the box is done if focus left it and its calendar, not when it
    /// only moved between them.
    /// </summary>
    private void CloseIfFocusLeft(TextBox box) => Dispatcher.UIThread.Post(() =>
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        // The month list is a popup of its own: open, focus is in it, not gone.
        if (_editor == box && focused != box && !InDatePicker(focused) && _datePickerMonth?.Flyout.IsOpen != true)
        {
            CloseEditor(commit: true);
        }
    }, DispatcherPriority.Input);

    /// <summary>
    /// A calendar under a date field being filled: picking a day writes it in the field's format.
    /// Typing still works, and a date typed moves the calendar to it.
    /// </summary>
    private void OpenDatePicker(FormField f, TextBox box)
    {
        var picked = AcrobatDate.Parse(f.Value, f.DateFormat);
        var calendar = new Avalonia.Controls.Calendar
        {
            SelectedDate = picked,
            DisplayDate = picked ?? DateTime.Today,
            IsTodayHighlighted = true,
        };
        // A day clicked, or Enter on the highlighted one, fills the field and closes the calendar,
        // even when it is the day already picked (the calendar reports only changes). The arrow
        // keys and Today only move the highlight.
        void Commit(DateTime day)
        {
            if (_editor == box)
            {
                box.Text = AcrobatDate.Format(day, f.DateFormat);
                CloseEditor(commit: true);
                Focus();
            }
        }

        calendar.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && (e.Source as Visual)?.FindAncestorOfType<CalendarDayButton>(includeSelf: true) is { DataContext: DateTime day })
            {
                Commit(day);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        calendar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && calendar.SelectedDate is { } day)
            {
                Commit(day);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        box.TextChanged += (_, _) =>
        {
            if (AcrobatDate.Parse(box.Text ?? "", f.DateFormat) is { } typed)
            {
                calendar.SelectedDate = typed;
                calendar.DisplayDate = typed;
            }
        };
        // Above the days: the month and year as a list and a box, so a date years away is a few
        // keys, with the arrows for a month at a time and Today. They replace the calendar's own
        // title, which changed the year only by clicking through to its year and decade views.
        var months = CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Take(12).ToList();
        // The month as the year is, in a spinner whose arrows step a month (across years); the
        // name itself opens the list of months.
        var monthList = new ListBox { ItemsSource = months, SelectedIndex = calendar.DisplayDate.Month - 1 };
        var monthFlyout = new Flyout { Content = monthList, Placement = PlacementMode.BottomEdgeAlignedLeft };
        // Every month name sits in the button unseen, so it is as wide as the longest in this
        // language and no name is ever cut off.
        var monthName = new TextBlock { Text = months[calendar.DisplayDate.Month - 1] };
        var monthSizer = new Grid { Children = { monthName } };
        foreach (var name in months)
        {
            monthSizer.Children.Add(new TextBlock { Text = name, Opacity = 0, IsHitTestVisible = false });
        }

        var month = new Button
        {
            Content = monthSizer,
            Flyout = monthFlyout,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0),
            MinHeight = 0,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var monthSpinner = new ButtonSpinner { Content = month, MinHeight = 0 };
        monthSpinner.Spin += (_, e) => calendar.DisplayDate = calendar.DisplayDate.AddMonths(e.Direction == SpinDirection.Increase ? 1 : -1);
        var year = new NumericUpDown
        {
            Value = calendar.DisplayDate.Year,
            Minimum = 1,
            Maximum = 9999,
            Increment = 1,
            FormatString = "0",
            MinHeight = 0,
        };
        var showing = false;
        void Show(DateTime first)
        {
            if (!showing && first.Date != new DateTime(calendar.DisplayDate.Year, calendar.DisplayDate.Month, 1))
            {
                calendar.DisplayDate = first;
            }
        }

        monthList.SelectionChanged += (_, _) =>
        {
            if (!showing && monthList.SelectedIndex >= 0)
            {
                Show(new DateTime(calendar.DisplayDate.Year, monthList.SelectedIndex + 1, 1));
                monthFlyout.Hide();
            }
        };
        year.ValueChanged += (_, _) =>
        {
            if (year.Value is { } y)
            {
                Show(new DateTime((int)y, calendar.DisplayDate.Month, 1));
            }
        };
        calendar.DisplayDateChanged += (_, _) =>
        {
            showing = true;
            monthList.SelectedIndex = calendar.DisplayDate.Month - 1;
            monthName.Text = months[calendar.DisplayDate.Month - 1];
            year.Value = calendar.DisplayDate.Year;
            showing = false;
        };

        var today = new Button
        {
            Content = new StackPanel
            {
                Classes = { "iconText" },
                Children = { new FluentIcons.Avalonia.FluentIcon { Icon = FluentIcons.Common.Icon.CalendarToday }, new TextBlock { Text = "Today" } },
            },
        };
        // Today fills in today. From another month it also shows this one and stays open, to
        // choose a day near today instead; on this month already, it closes.
        today.Click += (_, _) =>
        {
            var now = DateTime.Today;
            if (calendar.DisplayDate.Year == now.Year && calendar.DisplayDate.Month == now.Month)
            {
                Commit(now);
                return;
            }

            box.Text = AcrobatDate.Format(now, f.DateFormat);
            calendar.SelectedDate = now;
            calendar.DisplayDate = now;
        };
        _datePickerCalendar = calendar;
        _datePickerMonth = (month, monthList, monthFlyout);
        _datePickerYear = year;
        _datePickerToday = today;
        // Each as wide as it needs: the month for its longest name, the year for four digits.
        var header = new Grid { Margin = new Thickness(8, 8, 8, 4), ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto") };
        monthSpinner.Margin = new Thickness(0, 0, 4, 0);
        year.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(year, 1);
        Grid.SetColumn(today, 2);
        header.Children.Add(monthSpinner);
        header.Children.Add(year);
        header.Children.Add(today);
        _datePickerMonthName = monthName;
        HideCalendarTitle(calendar);
        var frame = new Border
        {
            Child = new StackPanel { Children = { header, calendar } },
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
        };
        // The theme's flyout colours, so it reads in dark mode as in light.
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("FlyoutPresenterBackground"));
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("FlyoutBorderThemeBrush"));
        calendar.Background = Brushes.Transparent;
        calendar.BorderThickness = new Thickness(0);
        calendar.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        var popup = new Avalonia.Controls.Primitives.Popup
        {
            Child = frame,
            PlacementTarget = box,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            VerticalOffset = 2,
            IsLightDismissEnabled = false,
        };
        popup.Child.LostFocus += (_, _) => CloseIfFocusLeft(box);
        popup.Child.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseEditor(commit: false);
                Focus();
                e.Handled = true;
            }
        };
        _datePopup = popup;
        LogicalChildren.Add(popup);
        popup.Open();
    }

    private void CloseDatePicker()
    {
        if (_datePopup is { } popup)
        {
            _datePopup = null;
            popup.Close();
            LogicalChildren.Remove(popup);
        }
    }

    private void OpenChoiceEditor(FormField f)
    {
        var combo = new ComboBox
        {
            ItemsSource = f.Options.ToList(),
            SelectedItem = f.Options.Contains(f.Value) ? f.Value : null,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            MinHeight = 0,
            FontFamily = FontFamilyFor(f.Font),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (_editor == combo && combo.SelectedItem is string chosen)
            {
                f.Value = chosen;
            }
        };
        combo.DropDownClosed += (_, _) => Dispatcher.UIThread.Post(() => { if (_editor == combo) { CloseEditor(commit: true); Focus(); } });
        combo.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab)
            {
                MoveFill(f, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
            }
        };
        ShowEditor(f, combo);
        combo.IsDropDownOpen = true;
    }

    private void ShowEditor(FormField f, Control editor)
    {
        _editing = f;
        _editor = editor;
        VisualChildren.Add(editor);
        LogicalChildren.Add(editor);
        InvalidateArrange();
        Dispatcher.UIThread.Post(() => editor.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Tab and Shift+Tab: the next or previous fillable box in tab order.</summary>
    private void MoveFill(FormField from, int direction)
    {
        var doc = Document!;
        CloseEditor(commit: true);
        var fields = doc.Session.Fields;
        var i = fields.IndexOf(from);
        for (var n = 0; n < fields.Count; n++)
        {
            i = (i + direction + fields.Count) % fields.Count;
            var next = fields[i];
            if (!next.ReadOnly && next.Kind is FieldKind.Text or FieldKind.Date or FieldKind.Dropdown or FieldKind.ListBox)
            {
                doc.GoToPage(next.PageIndex, next.Rect);
                Fill(next);
                return;
            }
        }
    }

    private void CloseEditor(bool commit)
    {
        CloseBoxEditor(commit);
        CloseLineEditor(commit);
        var editor = _editor;
        var field = _editing;
        if (editor == null || field == null)
        {
            return;
        }

        _editor = null;
        _editing = null;
        CloseDatePicker();
        if (commit && editor is TextBox box && box.Text != field.Value)
        {
            field.Value = box.Text ?? "";
        }

        VisualChildren.Remove(editor);
        LogicalChildren.Remove(editor);
        InvalidateVisual();
    }
}
