using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFinium.Core.Annotations;

namespace PDFinium.App.Services;

/// <summary>Reads a picture file for placing on a page: JPEGs as they are, anything else as pixels.</summary>
public static class ImageLoader
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

    /// <summary>Pictures larger than this on a side are scaled down: plenty for print, and keeps files small.</summary>
    private const int MaxSide = 3000;

    public static bool CanLoad(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static ImageData Load(string path) => Load(File.ReadAllBytes(path));

    public static ImageData Load(byte[] bytes)
    {
        // A JPEG in grey or RGB goes into the PDF unchanged: no quality lost, no size gained.
        if (ImageData.JpegFrame(bytes) is { Components: 1 or 3 } frame && frame.Width > 0 && frame.Height > 0)
        {
            return new ImageData(frame.Width, frame.Height, null, bytes);
        }

        Bitmap decoded;
        try
        {
            decoded = new Bitmap(new MemoryStream(bytes));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new InvalidDataException("This file isn't a picture PDFinium can read (PNG, JPEG, GIF, BMP or WebP).", e);
        }

        using (decoded)
        {
            var size = decoded.PixelSize;
            var scale = Math.Min(1.0, (double)MaxSide / Math.Max(size.Width, size.Height));
            using var bitmap = scale < 1
                ? decoded.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))))
                : null;
            return Pixels(bitmap ?? decoded);
        }
    }

    /// <summary>A decoded bitmap as straight RGBA, whatever order and alpha form the platform decoded it in.</summary>
    private static ImageData Pixels(Bitmap bitmap)
    {
        var (w, h) = (bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        var stride = w * 4;
        var raw = new byte[stride * h];
        var handle = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), raw.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        var bgra = bitmap.Format is not { } format || format == PixelFormat.Bgra8888;
        if (bitmap.Format is { } f && f != PixelFormat.Bgra8888 && f != PixelFormat.Rgba8888)
        {
            throw new InvalidDataException("This picture's colour format isn't supported.");
        }

        var premultiplied = bitmap.AlphaFormat == AlphaFormat.Premul;
        var rgba = new byte[raw.Length];
        for (var i = 0; i < raw.Length; i += 4)
        {
            var (r, g, b, a) = bgra ? (raw[i + 2], raw[i + 1], raw[i], raw[i + 3]) : (raw[i], raw[i + 1], raw[i + 2], raw[i + 3]);
            if (bitmap.AlphaFormat == AlphaFormat.Opaque)
            {
                a = 255;
            }
            else if (premultiplied && a is > 0 and < 255)
            {
                r = (byte)Math.Min(255, r * 255 / a);
                g = (byte)Math.Min(255, g * 255 / a);
                b = (byte)Math.Min(255, b * 255 / a);
            }

            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, a);
        }

        return new ImageData(w, h, rgba, null);
    }
}
