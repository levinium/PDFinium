using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>A rectangle on screen-like page space: points, origin top-left, y down.</summary>
public readonly record struct ViewRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;

    public ViewRect Offset(double dx, double dy) => this with { X = X + dx, Y = Y + dy };

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;

    public bool Intersects(ViewRect other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public static ViewRect FromCorners(double x1, double y1, double x2, double y2) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
}

/// <summary>
/// How one page maps between PDF user space (points, origin at the bottom-left of the media
/// box, y up) and view space (points, origin top-left of the visible page, y down, after the
/// page's /Rotate). Everything the user sees and drags is in view space; everything written to
/// the file is in user space.
/// </summary>
public sealed record PageGeometry(PdfRect CropBox, int Rotate)
{
    public double CropWidth => CropBox.Right - CropBox.Left;
    public double CropHeight => CropBox.Top - CropBox.Bottom;

    /// <summary>Displayed width in points (swapped for 90 and 270 degree pages).</summary>
    public double Width => Rotate is 90 or 270 ? CropHeight : CropWidth;

    public double Height => Rotate is 90 or 270 ? CropWidth : CropHeight;

    public static int NormalizeRotate(int rotate) => ((rotate % 360) + 360) % 360 / 90 * 90;

    public (double X, double Y) ToView(double ux, double uy)
    {
        var dx = ux - CropBox.Left;
        var dy = uy - CropBox.Bottom;
        return Rotate switch
        {
            90 => (dy, dx),
            180 => (CropWidth - dx, dy),
            270 => (CropHeight - dy, CropWidth - dx),
            _ => (dx, CropHeight - dy),
        };
    }

    public (double X, double Y) ToUser(double vx, double vy)
    {
        var (dx, dy) = Rotate switch
        {
            90 => (vy, vx),
            180 => (CropWidth - vx, vy),
            270 => (CropWidth - vy, CropHeight - vx),
            _ => (vx, CropHeight - vy),
        };
        return (dx + CropBox.Left, dy + CropBox.Bottom);
    }

    public ViewRect ToView(PdfRect r)
    {
        var (x1, y1) = ToView(r.Left, r.Bottom);
        var (x2, y2) = ToView(r.Right, r.Top);
        return ViewRect.FromCorners(x1, y1, x2, y2);
    }

    public PdfRect ToUser(ViewRect r)
    {
        var (x1, y1) = ToUser(r.X, r.Y);
        var (x2, y2) = ToUser(r.Right, r.Bottom);
        return new PdfRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }
}
