using PDFinium.Core.Pdf;

namespace PDFinium.Core.Annotations;

/// <summary>
/// A picture placed on a page. A JPEG keeps its own bytes (embedded as they are); anything else is
/// held as straight (not premultiplied) RGBA pixels, row by row from the top.
/// </summary>
public sealed record ImageData(int Width, int Height, byte[]? Rgba, byte[]? Jpeg)
{
    /// <summary>Whether any pixel is see-through (only RGBA images can be).</summary>
    public bool HasAlpha
    {
        get
        {
            if (Rgba == null)
            {
                return false;
            }

            for (var i = 3; i < Rgba.Length; i += 4)
            {
                if (Rgba[i] != 255)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The image as PDF image XObjects: the picture, and its transparency mask if it has one.</summary>
    internal (PdfStream Image, PdfStream? Mask) ToPdf()
    {
        var dict = new PdfDict()
            .Name("Type", "XObject")
            .Name("Subtype", "Image")
            .Set("Width", PdfNumber.Int(Width))
            .Set("Height", PdfNumber.Int(Height))
            .Set("BitsPerComponent", PdfNumber.Int(8));
        if (Jpeg != null)
        {
            var components = JpegComponents(Jpeg);
            dict.Name("ColorSpace", components switch { 1 => "DeviceGray", 4 => "DeviceCMYK", _ => "DeviceRGB" }).Name("Filter", "DCTDecode");
            if (components == 4)
            {
                // Adobe's CMYK JPEGs are stored inverted.
                dict.Set("Decode", PdfArray.Numbers(1, 0, 1, 0, 1, 0, 1, 0));
            }

            return (new PdfStream(dict, Jpeg), null);
        }

        var pixels = Rgba ?? throw new InvalidOperationException("An image needs pixels or JPEG bytes.");
        var rgb = new byte[Width * Height * 3];
        var alpha = new byte[Width * Height];
        for (int i = 0, o = 0, a = 0; i + 3 < pixels.Length && o < rgb.Length; i += 4, o += 3, a++)
        {
            rgb[o] = pixels[i];
            rgb[o + 1] = pixels[i + 1];
            rgb[o + 2] = pixels[i + 2];
            alpha[a] = pixels[i + 3];
        }

        dict.Name("ColorSpace", "DeviceRGB").Name("Filter", "FlateDecode");
        PdfStream? mask = null;
        if (HasAlpha)
        {
            mask = new PdfStream(new PdfDict()
                .Name("Type", "XObject")
                .Name("Subtype", "Image")
                .Set("Width", PdfNumber.Int(Width))
                .Set("Height", PdfNumber.Int(Height))
                .Set("BitsPerComponent", PdfNumber.Int(8))
                .Name("ColorSpace", "DeviceGray")
                .Name("Filter", "FlateDecode"), PdfStreams.Compress(alpha));
        }

        return (new PdfStream(dict, PdfStreams.Compress(rgb)), mask);
    }

    /// <summary>The colour channels a JPEG has, from its frame header (3 if it can't be found).</summary>
    public static int JpegComponents(byte[] jpeg) => JpegFrame(jpeg)?.Components ?? 3;

    /// <summary>A JPEG's size and colour channels, from its start-of-frame marker.</summary>
    public static (int Width, int Height, int Components)? JpegFrame(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        var i = 2;
        while (i + 9 < jpeg.Length)
        {
            if (jpeg[i] != 0xFF)
            {
                i++;
                continue;
            }

            var marker = jpeg[i + 1];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7) or 0xFF)
            {
                i += marker == 0xFF ? 1 : 2;
                continue;
            }

            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF))
            {
                return ((jpeg[i + 7] << 8) | jpeg[i + 8], (jpeg[i + 5] << 8) | jpeg[i + 6], jpeg[i + 9]);
            }

            i += 2 + length;
        }

        return null;
    }
}
