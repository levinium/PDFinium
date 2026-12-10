using PDFinium.Core.Annotations;
using SkiaSharp;

namespace PDFinium.Core.Signatures;

/// <summary>A point of a drawn stroke, in the drawing pad's own units (y grows downwards).</summary>
public readonly record struct InkPoint(double X, double Y);

/// <summary>
/// Makes signature pictures: typed names in a handwriting font, strokes drawn with the mouse or a
/// pen, or a photo or scan of a signature. Each comes out as straight RGBA with a see-through
/// background, trimmed to the ink.
/// </summary>
public static class SignatureArt
{
    /// <summary>Ink colours: black and a dark blue.</summary>
    public const uint Black = 0x141414, Blue = 0x1A3A8F;

    /// <summary>Handwriting fonts tried in order; the ones this computer has are offered.</summary>
    private static readonly string[] Handwriting =
    [
        "Segoe Script", "Ink Free", "Lucida Handwriting", "Brush Script MT", "Mistral", "Freestyle Script",
        "Snell Roundhand", "Bradley Hand", "Apple Chancery", "Savoye LET", "Noteworthy",
        "URW Chancery L", "Z003", "Purisa", "Comic Neue",
    ];

    /// <summary>A slanted serif, which every system has in some form, for when no handwriting font is there.</summary>
    public const string Fallback = "Serif Italic";

    /// <summary>The handwriting fonts this computer has, then <see cref="Fallback"/>.</summary>
    public static IReadOnlyList<string> Fonts()
    {
        var found = new List<string>();
        foreach (var name in Handwriting)
        {
            using var typeface = SKFontManager.Default.MatchFamily(name);
            if (typeface != null && string.Equals(typeface.FamilyName, name, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(name);
            }
        }

        found.Add(Fallback);
        return found;
    }

    private static SKTypeface Typeface(string font) => font == Fallback
        ? SKTypeface.FromFamilyName("serif", SKFontStyle.Italic) ?? SKTypeface.Default
        : SKTypeface.FromFamilyName(font) ?? SKTypeface.Default;

    /// <summary>A typed name in <paramref name="font"/>, about 96 pixels tall.</summary>
    public static ImageData? Typed(string text, string font, uint color)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        using var typeface = Typeface(font);
        using var skFont = new SKFont(typeface, 96);
        using var paint = new SKPaint { Color = Ink(color), IsAntialias = true };
        var width = skFont.MeasureText(text, paint);
        var (w, h) = ((int)Math.Ceiling(width) + 60, 200);
        return Draw(w, h, canvas => canvas.DrawText(text, 30, 130, skFont, paint));
    }

    /// <summary>Strokes drawn on a pad, drawn again at <paramref name="scale"/> times the pad's size.</summary>
    public static ImageData? Drawn(IReadOnlyList<IReadOnlyList<InkPoint>> strokes, uint color, double penWidth = 2.5, double scale = 3)
    {
        var points = strokes.SelectMany(s => s).ToList();
        if (points.Count == 0)
        {
            return null;
        }

        var pad = penWidth * scale * 2;
        var (left, top) = (points.Min(p => p.X) * scale - pad, points.Min(p => p.Y) * scale - pad);
        var (w, h) = ((int)Math.Ceiling(points.Max(p => p.X) * scale + pad - left), (int)Math.Ceiling(points.Max(p => p.Y) * scale + pad - top));
        using var paint = new SKPaint
        {
            Color = Ink(color), IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(penWidth * scale), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
        };
        return Draw(Math.Max(1, w), Math.Max(1, h), canvas =>
        {
            canvas.Translate((float)-left, (float)-top);
            foreach (var stroke in strokes.Where(s => s.Count > 0))
            {
                using var path = new SKPath();
                var at = (float)scale;
                path.MoveTo((float)stroke[0].X * at, (float)stroke[0].Y * at);
                if (stroke.Count == 1)
                {
                    path.LineTo((float)stroke[0].X * at + 0.1f, (float)stroke[0].Y * at); // A dot.
                }

                // Smooth: curves through the midpoints between points.
                for (var i = 1; i < stroke.Count - 1; i++)
                {
                    var (a, b) = (stroke[i], stroke[i + 1]);
                    path.QuadTo((float)a.X * at, (float)a.Y * at, (float)(a.X + b.X) / 2 * at, (float)(a.Y + b.Y) / 2 * at);
                }

                if (stroke.Count > 1)
                {
                    path.LineTo((float)stroke[^1].X * at, (float)stroke[^1].Y * at);
                }

                canvas.DrawPath(path, paint);
            }
        });
    }

    /// <summary>
    /// A photo or scan of a signature: decoded, made at most 1500 pixels wide, its paper made
    /// see-through when <paramref name="clearPaper"/> (light pixels fade out), and trimmed.
    /// </summary>
    public static ImageData FromPicture(byte[] file, bool clearPaper)
    {
        using var decoded = SKBitmap.Decode(file) ?? throw new InvalidDataException("This file isn't a picture PDFinium can read (PNG, JPEG, GIF, BMP or WebP).");
        var scale = Math.Min(1.0, 1500.0 / Math.Max(decoded.Width, decoded.Height));
        var info = new SKImageInfo(Math.Max(1, (int)(decoded.Width * scale)), Math.Max(1, (int)(decoded.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        using (var image = SKImage.FromBitmap(decoded))
        {
            surface.Canvas.DrawImage(image, new SKRect(0, 0, info.Width, info.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        var rgba = Straight(surface, info.Width, info.Height);
        if (clearPaper)
        {
            ClearPaper(rgba);
        }

        return Trim(info.Width, info.Height, rgba) ?? throw new InvalidDataException("The picture has nothing on it once its paper is taken away.");
    }

    /// <summary>
    /// Light pixels become see-through: brighter than 80% gone, darker than 45% kept, a fade between.
    /// </summary>
    private static void ClearPaper(byte[] rgba)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var light = (0.299 * rgba[i] + 0.587 * rgba[i + 1] + 0.114 * rgba[i + 2]) / 255;
            var keep = Math.Clamp((0.8 - light) / 0.35, 0, 1);
            rgba[i + 3] = (byte)(rgba[i + 3] * keep);
        }
    }

    /// <summary>The signature as PNG bytes, to keep it between runs.</summary>
    public static byte[] Png(ImageData image)
    {
        using var bitmap = ToBitmap(image);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>A kept PNG read back.</summary>
    public static ImageData FromPng(byte[] png)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(png)) ?? throw new InvalidDataException("This saved signature can't be read.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = SKBitmap.Decode(codec, info) ?? throw new InvalidDataException("This saved signature can't be read.");
        return new ImageData(info.Width, info.Height, bitmap.Bytes, null);
    }

    private static SKBitmap ToBitmap(ImageData image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (image.Rgba is { } rgba)
        {
            System.Runtime.InteropServices.Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        }
        else if (image.Jpeg is { } jpeg)
        {
            using var decoded = SKBitmap.Decode(jpeg);
            decoded?.ScalePixels(bitmap.PeekPixels(), new SKSamplingOptions(SKFilterMode.Linear));
        }

        return bitmap;
    }

    private static SKColor Ink(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Draws on a clear canvas, then trims to the ink.</summary>
    private static ImageData? Draw(int w, int h, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        draw(surface.Canvas);
        return Trim(w, h, Straight(surface, w, h));
    }

    /// <summary>A surface's pixels as straight (not premultiplied) RGBA.</summary>
    private static byte[] Straight(SKSurface surface, int w, int h)
    {
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        surface.ReadPixels(info, bitmap.GetPixels(), info.RowBytes, 0, 0);
        return bitmap.Bytes;
    }

    /// <summary>The smallest box round the visible pixels, with a small margin; null when there are none.</summary>
    internal static ImageData? Trim(int w, int h, byte[] rgba)
    {
        var (left, top, right, bottom) = (w, h, -1, -1);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (rgba[(y * w + x) * 4 + 3] > 8)
                {
                    (left, right) = (Math.Min(left, x), Math.Max(right, x));
                    (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
                }
            }
        }

        if (right < 0)
        {
            return null;
        }

        const int margin = 4;
        (left, top) = (Math.Max(0, left - margin), Math.Max(0, top - margin));
        (right, bottom) = (Math.Min(w - 1, right + margin), Math.Min(h - 1, bottom + margin));
        var (tw, th) = (right - left + 1, bottom - top + 1);
        var trimmed = new byte[tw * th * 4];
        for (var y = 0; y < th; y++)
        {
            Buffer.BlockCopy(rgba, ((top + y) * w + left) * 4, trimmed, y * tw * 4, tw * 4);
        }

        return new ImageData(tw, th, trimmed, null);
    }
}
