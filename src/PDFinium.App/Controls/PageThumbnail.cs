using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFinium.App.ViewModels;
using PDFinium.Pdfium;

namespace PDFinium.App.Controls;

/// <summary>A small picture of one page, rendered the first time it scrolls into view and then kept.</summary>
public sealed class PageThumbnail : Control
{
    public const double ThumbWidth = 120;

    public static readonly StyledProperty<DocumentViewModel?> DocumentProperty =
        AvaloniaProperty.Register<PageThumbnail, DocumentViewModel?>(nameof(Document));

    public static readonly StyledProperty<int> PageIndexProperty =
        AvaloniaProperty.Register<PageThumbnail, int>(nameof(PageIndex));

    private Bitmap? _bitmap;
    private (DocumentViewModel?, int, int) _for;
    private int _retries;

    static PageThumbnail()
    {
        AffectsMeasure<PageThumbnail>(DocumentProperty, PageIndexProperty);
        AffectsRender<PageThumbnail>(DocumentProperty, PageIndexProperty);
    }

    // Each thumbnail hears for itself that the pages' content changed, and draws again: one the
    // list was recycling when the window walked the list would otherwise miss it and keep the
    // old picture.
    private DocumentViewModel? _heard;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            Listen(VisualRoot != null ? Document : null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Listen(Document);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Listen(null);
    }

    private void Listen(DocumentViewModel? doc)
    {
        if (_heard == doc)
        {
            return;
        }

        if (_heard != null)
        {
            _heard.ThumbnailsStale -= OnStale;
        }

        _heard = doc;
        if (doc != null)
        {
            doc.ThumbnailsStale += OnStale;
        }
    }

    private void OnStale(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual, Avalonia.Threading.DispatcherPriority.Background);

    public DocumentViewModel? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public int PageIndex
    {
        get => GetValue(PageIndexProperty);
        set => SetValue(PageIndexProperty, value);
    }

    private (double W, double H) Size()
    {
        var doc = Document;
        if (doc == null || PageIndex >= doc.PageCount)
        {
            return (ThumbWidth, ThumbWidth * 1.3);
        }

        var g = doc.Session.Pages[PageIndex].Geometry;
        var scale = Math.Min(ThumbWidth / g.Width, ThumbWidth * 1.4 / g.Height);
        return (g.Width * scale, g.Height * scale);
    }

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
    {
        var (w, h) = Size();
        return new Avalonia.Size(w, h);
    }

    public override void Render(DrawingContext context)
    {
        var r = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.White, r);
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), 1), r);
        if (Document == null)
        {
            return;
        }

        // After a page change the same number can be a different page, or the same one turned.
        var key = (Document, PageIndex, Document.PagesVersion);
        if (_for != key)
        {
            _for = key;
            _bitmap = Document.Thumbnails.GetValueOrDefault(PageIndex);
            if (_bitmap == null)
            {
                _bitmap = Document.StaleThumbnails.GetValueOrDefault(PageIndex);
                _ = RenderAsync(Document, PageIndex, Document.PagesVersion);
            }
        }

        if (_bitmap != null)
        {
            context.DrawImage(_bitmap, new Rect(_bitmap.Size), r);
        }
    }

    private async Task RenderAsync(DocumentViewModel doc, int page, int version)
    {
        var (w, h) = Size();
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = Math.Max(1, (int)(w * scaling));
        var height = Math.Max(1, (int)(h * scaling));
        var stride = width * 4;
        var pixels = new byte[stride * height];
        try
        {
            await doc.Session.Pdfium.RenderAsync(page, width, height, pixels, stride);
        }
        catch (Exception e) when (e is PdfiumException or ObjectDisposedException)
        {
            // The document was being reloaded (a watermark, a background): try again shortly, a
            // few times, or the old picture would stay until something else redrew the list.
            if (_for == (doc, page, version) && _retries++ < 5)
            {
                _for = default;
                Avalonia.Threading.DispatcherTimer.RunOnce(InvalidateVisual, TimeSpan.FromMilliseconds(250));
            }

            return;
        }

        _retries = 0;

        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(pixels, y * stride, buffer.Address + y * buffer.RowBytes, stride);
            }
        }

        if (doc.PagesVersion != version)
        {
            // The pages changed while this drew: draw them again if this is still that page.
            bitmap.Dispose();
            if (_for.Item1 == doc && _for.Item2 == page)
            {
                InvalidateVisual();
            }

            return;
        }

        doc.ThumbnailDrawn(page, bitmap);
        if (_for == (doc, page, version))
        {
            _bitmap = bitmap;
            InvalidateVisual();
        }
    }
}
