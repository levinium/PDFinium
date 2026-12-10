using System.Globalization;
using SkiaSharp;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>
/// How hard to shrink: pictures drawn finer than <see cref="PictureDpi"/> are scaled down (null
/// keeps them). With <see cref="TargetBytes"/>, the resolution and quality are chosen instead: the
/// finest that brings the file under that size.
/// </summary>
public sealed record ShrinkOptions(int? PictureDpi, int JpegQuality = 75, long? TargetBytes = null);

/// <summary>The smaller file, and how many pictures were made smaller.</summary>
public sealed record ShrinkResult(byte[] Bytes, int Pictures);

/// <summary>
/// Writes a file smaller: only the objects still in use, each once; streams that were stored
/// plain or loosely compressed packed tightly; page thumbnails dropped (readers make their own);
/// and, when asked, pictures scaled down to the resolution they are shown at.
/// </summary>
internal static class Compactor
{
    public static ShrinkResult Shrink(byte[] bytes, ShrinkOptions options)
    {
        using var source = PdfSource.Open(bytes);
        var drawn = options.PictureDpi == null ? [] : DrawnSizes(source);
        var pictures = 0;

        // How many colours an ICC profile describes (its /N): 1 grey, 3 RGB, 4 CMYK.
        int IccComponents(PdfRef profile) =>
            source.Resolve(new UglyToad.PdfPig.Tokens.IndirectReferenceToken(new UglyToad.PdfPig.Core.IndirectReference(profile.Number, profile.Generation)))
                is UglyToad.PdfPig.Tokens.StreamToken { StreamDictionary: var icc } && icc.Data.TryGetValue("N", out var n) && n is UglyToad.PdfPig.Tokens.NumericToken number
                ? number.Int
                : 0;
        PdfValue Transform(long number, PdfValue value)
        {
            switch (value)
            {
                case PdfStream s when Name(s.Dict, "Subtype") == "Image":
                    if (options.PictureDpi is { } dpi && drawn.TryGetValue(number, out var size) && Picture(s, size, dpi, options.JpegQuality, IccComponents) is { } smaller)
                    {
                        pictures++;
                        return smaller;
                    }

                    return s;
                case PdfStream s:
                    return Packed(s);
                case PdfDict d when Name(d, "Type") == "Page" && d["Thumb"] != null:
                    d["Thumb"] = null;
                    return d;
                default:
                    return value;
            }
        }

        return new ShrinkResult(PdfRewriter.Write(source, new Dictionary<long, PdfValue>(), null, Transform), pictures);
    }

    private static string? Name(PdfDict dict, string key) => (dict[key] as PdfName)?.Value;

    /// <summary>A stream packed with Flate at its best, when that is smaller.</summary>
    private static PdfStream Packed(PdfStream s)
    {
        var filter = s.Dict["Filter"];
        var flate = filter is PdfName { Value: "FlateDecode" } || filter is PdfArray { Items: [PdfName { Value: "FlateDecode" }] };
        if (s.Data.Length < 64 || s.Dict["DecodeParms"] != null || (filter != null && !flate) || Name(s.Dict, "Type") is "Metadata" or "XRef")
        {
            return s;
        }

        try
        {
            var plain = flate ? Inflate(s.Data) : s.Data;
            var packed = PdfStreams.Compress(plain);
            if (packed.Length >= s.Data.Length)
            {
                return s;
            }

            var dict = Copy(s.Dict);
            dict["Filter"] = new PdfName("FlateDecode");
            return new PdfStream(dict, packed);
        }
        catch (InvalidDataException)
        {
            return s;
        }
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new System.IO.Compression.ZLibStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static PdfDict Copy(PdfDict d)
    {
        var copy = new PdfDict();
        foreach (var (key, value) in d.Entries)
        {
            copy[key] = value;
        }

        return copy;
    }

    /// <summary>
    /// The picture scaled down to <paramref name="dpi"/> at the largest size it is drawn, when it is
    /// finer than that and one PDFinium can redo (8-bit grey, RGB or CMYK, plain or with an ICC
    /// profile, JPEG or Flate, no decode array); null otherwise or when the result isn't smaller.
    /// CMYK pictures come out as RGB, which every screen and office printer uses.
    /// </summary>
    private static PdfStream? Picture(PdfStream s, (double Width, double Height) drawn, int dpi, int quality, Func<PdfRef, int> iccComponents)
    {
        var d = s.Dict;
        if (d["ImageMask"] is PdfBool { Value: true } || d["Decode"] != null || d["DecodeParms"] != null
            || d["BitsPerComponent"] is not PdfNumber { Value: 8 } || d["Width"] is not PdfNumber w || d["Height"] is not PdfNumber h)
        {
            return null;
        }

        var components = d["ColorSpace"] switch
        {
            PdfName { Value: "DeviceRGB" } => 3,
            PdfName { Value: "DeviceGray" } => 1,
            PdfName { Value: "DeviceCMYK" } => 4,
            PdfArray { Items: [PdfName { Value: "ICCBased" }, PdfRef profile] } => iccComponents(profile) is var n and (1 or 3 or 4) ? n : 0,
            _ => 0,
        };
        var filter = d["Filter"] switch
        {
            PdfName n => n.Value,
            PdfArray { Items: [PdfName n] } => n.Value,
            _ => null,
        };
        if (components == 0 || filter is not ("DCTDecode" or "FlateDecode"))
        {
            return null;
        }

        var (width, height) = ((int)w.Value, (int)h.Value);
        var shownDpi = Math.Min(width / Math.Max(drawn.Width / 72, 0.01), height / Math.Max(drawn.Height / 72, 0.01));
        if (width <= 0 || height <= 0 || shownDpi <= dpi * 1.25)
        {
            return null;
        }

        var scale = dpi / shownDpi;
        var (newWidth, newHeight) = (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
        using var original = Decode(s.Data, filter, width, height, components);
        if (original == null)
        {
            return null;
        }

        using var resized = original.Resize(new SKImageInfo(newWidth, newHeight, SKColorType.Rgba8888, SKAlphaType.Opaque), new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (resized == null)
        {
            return null;
        }

        // CMYK is decoded to RGB and stays RGB.
        var output = components == 4 ? 3 : components;
        var raw = Raw(resized, output);
        var lossless = PdfStreams.Compress(raw);
        byte[]? jpeg = null;
        using (var image = SKImage.FromBitmap(output == 1 ? Gray(resized) : resized))
        using (var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality))
        {
            if (encoded != null && JpegComponents(encoded.ToArray()) == output)
            {
                jpeg = encoded.ToArray();
            }
        }

        // JPEG for photos (and for what was JPEG already); Flate keeps sharp drawings sharp.
        var useJpeg = jpeg != null && (filter == "DCTDecode" || jpeg.Length * 2 < lossless.Length);
        var data = useJpeg ? jpeg! : lossless;
        if (data.Length >= s.Data.Length)
        {
            return null;
        }

        var dict = Copy(d);
        dict["Width"] = PdfNumber.Int(newWidth);
        dict["Height"] = PdfNumber.Int(newHeight);
        dict["Filter"] = new PdfName(useJpeg ? "DCTDecode" : "FlateDecode");
        if (components == 4)
        {
            dict["ColorSpace"] = new PdfName("DeviceRGB");
        }

        return new PdfStream(dict, data);
    }

    private static SKBitmap? Decode(byte[] data, string filter, int width, int height, int components)
    {
        if (filter == "DCTDecode")
        {
            var decoded = SKBitmap.Decode(data);
            if (decoded == null || decoded.Width != width || decoded.Height != height)
            {
                decoded?.Dispose();
                return null;
            }

            return decoded;
        }

        byte[] raw;
        try
        {
            raw = Inflate(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (raw.Length < (long)width * height * components)
        {
            return null;
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var pixels = new byte[width * height * 4];
        for (int i = 0, o = 0; i < width * height; i++, o += 4)
        {
            if (components == 1)
            {
                pixels[o] = pixels[o + 1] = pixels[o + 2] = raw[i];
            }
            else if (components == 4)
            {
                // CMYK to RGB the simple way: each ink takes away its share, black from all three.
                var k = 255 - raw[i * 4 + 3];
                pixels[o] = (byte)((255 - raw[i * 4]) * k / 255);
                pixels[o + 1] = (byte)((255 - raw[i * 4 + 1]) * k / 255);
                pixels[o + 2] = (byte)((255 - raw[i * 4 + 2]) * k / 255);
            }
            else
            {
                pixels[o] = raw[i * 3];
                pixels[o + 1] = raw[i * 3 + 1];
                pixels[o + 2] = raw[i * 3 + 2];
            }

            pixels[o + 3] = 255;
        }

        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }

    /// <summary>The bitmap's pixels as the picture stores them: grey bytes, or RGB triples.</summary>
    private static byte[] Raw(SKBitmap bitmap, int components)
    {
        using var rgba = bitmap.ColorType == SKColorType.Rgba8888 ? null : bitmap.Copy(SKColorType.Rgba8888);
        var source = rgba ?? bitmap;
        var pixels = source.Bytes;
        var count = source.Width * source.Height;
        var raw = new byte[count * components];
        for (var i = 0; i < count; i++)
        {
            if (components == 1)
            {
                raw[i] = pixels[i * 4];
            }
            else
            {
                raw[i * 3] = pixels[i * 4];
                raw[i * 3 + 1] = pixels[i * 4 + 1];
                raw[i * 3 + 2] = pixels[i * 4 + 2];
            }
        }

        return raw;
    }

    private static SKBitmap Gray(SKBitmap bitmap)
    {
        var gray = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        var raw = Raw(bitmap, 1);
        System.Runtime.InteropServices.Marshal.Copy(raw, 0, gray.GetPixels(), raw.Length);
        return gray;
    }

    /// <summary>How many colour components a JPEG has (from its frame header); 0 if none is found.</summary>
    private static int JpegComponents(byte[] jpeg)
    {
        for (var i = 2; i + 9 < jpeg.Length;)
        {
            if (jpeg[i] != 0xFF)
            {
                return 0;
            }

            var marker = jpeg[i + 1];
            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (marker is >= 0xC0 and <= 0xC3)
            {
                return jpeg[i + 9];
            }

            i += 2 + length;
        }

        return 0;
    }

    /// <summary>The largest size, in points, each picture (by object number) is drawn at on any page.</summary>
    private static Dictionary<long, (double Width, double Height)> DrawnSizes(PdfSource source)
    {
        var sizes = new Dictionary<long, (double Width, double Height)>();
        foreach (var page in source.Pages)
        {
            Walk(source, ContentMarks.Content(source, page.Dict), XObjectsOf(source, page.Dict, inherit: true), Matrix.Identity, sizes, 0);
        }

        return sizes;
    }

    private static DictionaryToken? XObjectsOf(PdfSource source, DictionaryToken holder, bool inherit)
    {
        for (var depth = 0; inherit && depth < 32 && !holder.Data.ContainsKey("Resources"); depth++)
        {
            if (source.Get<DictionaryToken>(holder, "Parent") is not { } up)
            {
                return null;
            }

            holder = up;
        }

        return source.Get<DictionaryToken>(holder, "Resources") is { } resources ? source.Get<DictionaryToken>(resources, "XObject") : null;
    }

    private static void Walk(PdfSource source, byte[] content, DictionaryToken? xobjects, Matrix start, Dictionary<long, (double, double)> sizes, int depth)
    {
        var ctm = start;
        var saved = new Stack<Matrix>();
        foreach (var (op, operands) in ContentMarks.Operations(content))
        {
            switch (op)
            {
                case "q":
                    saved.Push(ctm);
                    break;
                case "Q" when saved.Count > 0:
                    ctm = saved.Pop();
                    break;
                case "cm" when operands.Count >= 6 && Numbers(operands) is { } m:
                    ctm = m.Then(ctm);
                    break;
                case "Do" when operands.Count > 0 && operands[^1].StartsWith('/') && xobjects != null:
                    var entry = xobjects.Data.GetValueOrDefault(operands[^1][1..]);
                    if (source.Resolve(entry) is not StreamToken stream)
                    {
                        break;
                    }

                    var subtype = (stream.StreamDictionary.Data.GetValueOrDefault("Subtype") as NameToken)?.Data;
                    if (subtype == "Image" && entry is IndirectReferenceToken r)
                    {
                        var (w, h) = (Math.Sqrt(ctm.A * ctm.A + ctm.B * ctm.B), Math.Sqrt(ctm.C * ctm.C + ctm.D * ctm.D));
                        var before = sizes.GetValueOrDefault(r.Data.ObjectNumber);
                        sizes[r.Data.ObjectNumber] = (Math.Max(before.Item1, w), Math.Max(before.Item2, h));
                    }
                    else if (subtype == "Form" && depth < 12)
                    {
                        var matrix = source.Get<ArrayToken>(stream.StreamDictionary, "Matrix") is { Data.Count: 6 } a
                            ? new Matrix([.. a.Data.Select(t => source.Resolve(t) is NumericToken n ? n.Double : 0)])
                            : Matrix.Identity;
                        byte[] inner;
                        try
                        {
                            inner = PdfStreams.Decode(stream);
                        }
                        catch (InvalidDataException)
                        {
                            break;
                        }

                        Walk(source, inner, XObjectsOf(source, stream.StreamDictionary, inherit: false) ?? xobjects, matrix.Then(ctm), sizes, depth + 1);
                    }

                    break;
            }
        }
    }

    private static Matrix? Numbers(List<string> operands)
    {
        var values = new double[6];
        for (var i = 0; i < 6; i++)
        {
            if (!double.TryParse(operands[operands.Count - 6 + i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                return null;
            }
        }

        return new Matrix(values);
    }

    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public Matrix(double[] v)
            : this(v[0], v[1], v[2], v[3], v[4], v[5])
        {
        }

        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        /// <summary>This matrix applied first, then <paramref name="next"/>.</summary>
        public Matrix Then(Matrix next) => new(
            A * next.A + B * next.C, A * next.B + B * next.D,
            C * next.A + D * next.C, C * next.B + D * next.D,
            E * next.A + F * next.C + next.E, E * next.B + F * next.D + next.F);
    }
}
