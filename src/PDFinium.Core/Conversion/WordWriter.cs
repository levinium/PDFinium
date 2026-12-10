using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;
using SkiaSharp;

namespace PDFinium.Core.Conversion;

/// <summary>What a conversion to Word made.</summary>
public sealed record WordResult(int Pages, int Paragraphs, int Pictures);

/// <summary>
/// Writes a PDF as an editable Word document (.docx): its text as paragraphs in reading order,
/// with font, size, weight, slant, colour and centring kept; text side by side on one line
/// separated by tabs; pictures as pictures; each PDF page starting a new Word page. The layout
/// flows rather than being copied exactly, so the words can be edited as in any Word document.
/// </summary>
public static class WordWriter
{
    /// <summary>Pictures are taken from the page drawn at this resolution.</summary>
    private const int PictureDpi = 150;

    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static async Task<WordResult> WriteAsync(PdfiumDocument pdf, Stream output, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var sizes = await pdf.GetPageSizesAsync();
        var body = new StringBuilder();
        var media = new List<byte[]>();
        var paragraphs = 0;
        for (var page = 0; page < sizes.Length; page++)
        {
            cancel.ThrowIfCancellationRequested();
            var (width, height) = sizes[page];
            var items = PageItem.Read(page, await pdf.ReadPageObjectsAsync(page, cancel), width, height);
            var blocks = Blocks(items);
            byte[]? pixels = null;
            var (pw, ph) = ((int)Math.Ceiling(width * PictureDpi / 72), (int)Math.Ceiling(height * PictureDpi / 72));
            if (blocks.Any(b => b.Picture != null))
            {
                pixels = new byte[pw * ph * 4];
                await pdf.RenderOutputAsync(page, pw, ph, pixels, pw * 4, printing: false, cancel);
            }

            var (left, right) = Margins(blocks, width);
            var top = height - 54.0;
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var before = Math.Clamp(top - block.Top, 0, 200);
                top = block.Bottom;
                var pageBreak = page > 0 && i == 0;
                if (block.Picture is { } box && pixels != null)
                {
                    var png = Crop(pixels, pw, ph, box, height);
                    if (png == null)
                    {
                        continue;
                    }

                    media.Add(png);
                    var indent = Math.Max(0, box.Left - left);
                    var fit = Math.Min(1, (width - left - right - indent) / Math.Max(1, box.Width));
                    body.Append(PictureParagraph(media.Count, box.Width * fit, box.Height * fit, indent, before, pageBreak));
                }
                else
                {
                    body.Append(TextParagraph(block, left, right, width, before, pageBreak));
                    paragraphs++;
                }
            }

            if (blocks.Count == 0 && page > 0)
            {
                body.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
            }

            progress?.Report(page + 1);
        }

        var first = sizes.Length > 0 ? sizes[0] : (612, 792);
        body.Append(string.Create(CultureInfo.InvariantCulture,
            $"<w:sectPr><w:pgSz w:w=\"{Twips(first.Width)}\" w:h=\"{Twips(first.Height)}\"{(first.Width > first.Height ? " w:orient=\"landscape\"" : "")}/>" +
            $"<w:pgMar w:top=\"1080\" w:right=\"{Twips(Math.Clamp(first.Width / 12, 36, 72))}\" w:bottom=\"1080\" w:left=\"{Twips(Math.Clamp(first.Width / 12, 36, 72))}\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>"));
        Package(output, body.ToString(), media);
        return new WordResult(sizes.Length, paragraphs, media.Count);
    }

    /// <summary>A paragraph of text, or a picture, with where it sits on the page (y up).</summary>
    private sealed record Block(double Top, double Bottom, double Left, double Right, IReadOnlyList<Piece> Pieces, PdfRect? Picture = null);

    /// <summary>Words in one style; pieces side by side on one line are joined by tabs.</summary>
    private sealed record Piece(string Text, FieldFont Family, double Size, bool Bold, bool Italic, uint Color, double Left);

    /// <summary>The page's text and pictures in reading order: top to bottom, and left to right along a line.</summary>
    private static List<Block> Blocks(List<PageItem> items)
    {
        var blocks = new List<Block>();
        foreach (var item in items)
        {
            switch (item)
            {
                case TextParagraph p:
                    blocks.Add(new Block(p.Bounds.Top, p.Bounds.Bottom, p.Bounds.Left, p.Bounds.Right, [Of(p.First, p.Text, p.Bounds.Left)]));
                    break;
                case TextLine l when l.Text.Trim().Length > 0:
                    blocks.Add(new Block(l.Bounds.Top, l.Bounds.Bottom, l.Bounds.Left, l.Bounds.Right, [Of(l, l.Text, l.Bounds.Left)]));
                    break;
                case PagePicture pic when pic.Bounds.Width > 4 && pic.Bounds.Height > 4:
                    blocks.Add(new Block(pic.Bounds.Top, pic.Bounds.Bottom, pic.Bounds.Left, pic.Bounds.Right, [], pic.Bounds));
                    break;
            }
        }

        blocks.Sort((a, b) => b.Top != a.Top ? b.Top.CompareTo(a.Top) : a.Left.CompareTo(b.Left));

        // Single lines whose middles share a height are one line of the page, read left to right.
        var merged = new List<Block>();
        foreach (var block in blocks)
        {
            if (merged.Count > 0 && merged[^1] is { Picture: null, Pieces.Count: > 0 } last && block.Picture == null
                && !last.Pieces[^1].Text.Contains('\n') && !block.Pieces[0].Text.Contains('\n')
                && Math.Abs((last.Top + last.Bottom) / 2 - (block.Top + block.Bottom) / 2) < 0.4 * Math.Max(1, block.Top - block.Bottom)
                && block.Left >= last.Right - 1)
            {
                merged[^1] = last with { Right = block.Right, Bottom = Math.Min(last.Bottom, block.Bottom), Top = Math.Max(last.Top, block.Top), Pieces = [.. last.Pieces, .. block.Pieces] };
            }
            else
            {
                merged.Add(block);
            }
        }

        return merged;
    }

    private static Piece Of(TextLine line, string text, double left) => new(text, line.Family, line.Size, line.Bold, line.Italic, line.Color, left);

    /// <summary>The page's own left and right margins: where its content starts and ends, within reason.</summary>
    private static (double Left, double Right) Margins(List<Block> blocks, double width) => blocks.Count == 0
        ? (72, 72)
        : (Math.Clamp(blocks.Min(b => b.Left), 18, 108), Math.Clamp(width - blocks.Max(b => b.Right), 18, 108));

    private static string TextParagraph(Block block, double left, double right, double pageWidth, double before, bool pageBreak)
    {
        var xml = new StringBuilder("<w:p><w:pPr>");
        var middle = (block.Left + block.Right) / 2;
        var centred = block.Pieces.Count == 1 && Math.Abs(middle - pageWidth / 2) < 0.03 * pageWidth && block.Left - left > 36;
        var tabs = block.Pieces.Skip(1).Select(p => Twips(Math.Max(0, p.Left - left))).Where(t => t > 0).Distinct().ToList();
        if (tabs.Count > 0)
        {
            xml.Append("<w:tabs>");
            foreach (var t in tabs)
            {
                xml.Append(CultureInfo.InvariantCulture, $"<w:tab w:val=\"left\" w:pos=\"{t}\"/>");
            }

            xml.Append("</w:tabs>");
        }

        var size = block.Pieces[0].Size;
        xml.Append(CultureInfo.InvariantCulture, $"<w:spacing w:before=\"{Twips(Math.Max(0, before - size * 0.2))}\" w:after=\"0\" w:line=\"{(int)Math.Round(240 * 1.15)}\" w:lineRule=\"auto\"/>");
        if (centred)
        {
            xml.Append("<w:jc w:val=\"center\"/>");
        }
        else if (block.Left - left > 2)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<w:ind w:left=\"{Twips(Math.Min(block.Left - left, pageWidth / 2))}\"/>");
        }

        xml.Append("</w:pPr>");
        if (pageBreak)
        {
            xml.Append("<w:r><w:br w:type=\"page\"/></w:r>");
        }

        for (var i = 0; i < block.Pieces.Count; i++)
        {
            var piece = block.Pieces[i];
            var props = RunProps(piece);
            if (i > 0)
            {
                xml.Append("<w:r>").Append(props).Append("<w:tab/></w:r>");
            }

            var lines = piece.Text.Split('\n');
            for (var j = 0; j < lines.Length; j++)
            {
                xml.Append("<w:r>").Append(props);
                if (j > 0)
                {
                    xml.Append("<w:br/>");
                }

                xml.Append("<w:t xml:space=\"preserve\">").Append(Escape(lines[j])).Append("</w:t></w:r>");
            }
        }

        return xml.Append("</w:p>").ToString();
    }

    private static string RunProps(Piece piece)
    {
        var font = piece.Family switch
        {
            FieldFont.Times => "Times New Roman",
            FieldFont.Courier => "Courier New",
            _ => "Arial",
        };
        var half = Math.Max(2, (int)Math.Round(piece.Size * 2));
        return
            $"<w:rPr><w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:cs=\"{font}\"/>{(piece.Bold ? "<w:b/>" : "")}{(piece.Italic ? "<w:i/>" : "")}" +
            $"{((piece.Color & 0xFFFFFF) != 0 ? $"<w:color w:val=\"{piece.Color & 0xFFFFFF:X6}\"/>" : "")}<w:sz w:val=\"{half}\"/><w:szCs w:val=\"{half}\"/></w:rPr>";
    }

    private static string PictureParagraph(int n, double width, double height, double indent, double before, bool pageBreak)
    {
        var (cx, cy) = ((long)(width * 12700), (long)(height * 12700));
        // Whole numbers only, so the culture makes no difference.
        return
            $"<w:p><w:pPr><w:spacing w:before=\"{Twips(before)}\" w:after=\"0\"/>{(indent > 2 ? $"<w:ind w:left=\"{Twips(indent)}\"/>" : "")}</w:pPr>" +
            (pageBreak ? "<w:r><w:br w:type=\"page\"/></w:r>" : "") +
            $"<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{n}\" name=\"Picture {n}\"/>" +
            "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            $"<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:nvPicPr><pic:cNvPr id=\"{n}\" name=\"image{n}.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"rIdImage{n}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>" +
            "</a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
    }

    /// <summary>The part of the drawn page under a picture's box, as PNG; null when it is off the page.</summary>
    private static byte[]? Crop(byte[] bgra, int pw, int ph, PdfRect box, double pageHeight)
    {
        var s = PictureDpi / 72.0;
        var x0 = Math.Clamp((int)Math.Floor(box.Left * s), 0, pw);
        var x1 = Math.Clamp((int)Math.Ceiling(box.Right * s), 0, pw);
        var y0 = Math.Clamp((int)Math.Floor((pageHeight - box.Top) * s), 0, ph);
        var y1 = Math.Clamp((int)Math.Ceiling((pageHeight - box.Bottom) * s), 0, ph);
        if (x1 - x0 < 2 || y1 - y0 < 2)
        {
            return null;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(x1 - x0, y1 - y0, SKColorType.Bgra8888, SKAlphaType.Premul));
        var row = (x1 - x0) * 4;
        var target = bitmap.GetPixels();
        for (var y = y0; y < y1; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(bgra, (y * pw + x0) * 4, target + (y - y0) * row, row);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static int Twips(double points) => (int)Math.Round(points * 20);

    /// <summary>XML text: escaped, with characters XML can't hold left out.</summary>
    private static string Escape(string text) =>
        SecurityElement.Escape(new string([.. text.Where(c => c == '\t' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF))]))!;

    private static void Package(Stream output, string body, IReadOnlyList<byte[]> media)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        Add("[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        Add("_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 1; i <= media.Count; i++)
        {
            rels.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"rIdImage{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image{i}.png\"/>");
        }

        Add("word/_rels/document.xml.rels", rels.Append("</Relationships>").ToString());
        Add("word/document.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"{W}\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"><w:body>" + body + "</w:body></w:document>");
        for (var i = 0; i < media.Count; i++)
        {
            using var stream = zip.CreateEntry($"word/media/image{i + 1}.png", CompressionLevel.NoCompression).Open();
            stream.Write(media[i]);
        }
    }
}
