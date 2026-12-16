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

    /// <param name="pages">The pages to convert, in order (from 0); null for all.</param>
    public static async Task<WordResult> WriteAsync(PdfiumDocument pdf, Stream output, IReadOnlyList<int>? pages = null, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var sizes = await pdf.GetPageSizesAsync();
        var chosen = pages?.Where(p => p >= 0 && p < sizes.Length).ToList() ?? [.. Enumerable.Range(0, sizes.Length)];
        var body = new StringBuilder();
        var media = new List<byte[]>();
        var paragraphs = 0;
        for (var n = 0; n < chosen.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            var page = chosen[n];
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
                var pageBreak = n > 0 && i == 0;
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

            if (blocks.Count == 0 && n > 0)
            {
                body.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
            }

            progress?.Report(n + 1);
        }

        var first = chosen.Count > 0 ? sizes[chosen[0]] : (612, 792);
        body.Append(string.Create(CultureInfo.InvariantCulture,
            $"<w:sectPr><w:pgSz w:w=\"{Twips(first.Width)}\" w:h=\"{Twips(first.Height)}\"{(first.Width > first.Height ? " w:orient=\"landscape\"" : "")}/>" +
            $"<w:pgMar w:top=\"1080\" w:right=\"{Twips(Math.Clamp(first.Width / 12, 36, 72))}\" w:bottom=\"1080\" w:left=\"{Twips(Math.Clamp(first.Width / 12, 36, 72))}\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>"));
        Package(output, body.ToString(), media);
        return new WordResult(chosen.Count, paragraphs, media.Count);
    }

    /// <summary>A paragraph of text, or a picture, with where it sits on the page (y up).</summary>
    private sealed record Block(double Top, double Bottom, double Left, double Right, IReadOnlyList<Piece> Pieces, PdfRect? Picture = null);

    /// <summary>
    /// Words in one style. <see cref="Tab"/>: it sits apart from the words before it on the line
    /// (a column), so a tab stop at <see cref="Left"/> puts it there.
    /// </summary>
    private sealed record Piece(string Text, FieldFont Family, double Size, bool Bold, bool Italic, uint Color, double Left, bool Tab = false);

    /// <summary>One line of the page: its pieces left to right, and where it sits.</summary>
    private sealed record Row(List<Piece> Pieces, double Baseline, double Size, double Top, double Bottom, double Left, double Right)
    {
        public bool HasTab => Pieces.Any(p => p.Tab);

        public string Text => string.Concat(Pieces.Select(p => p.Text));
    }

    /// <summary>
    /// The page's text and pictures in reading order. Text is rebuilt from its lines, whatever
    /// their style: pieces on one baseline make a row (joined by a space, or by a tab when far
    /// apart), and rows one under the other at an even step make a paragraph, so a bold or
    /// coloured word stays inside its sentence.
    /// </summary>
    private static List<Block> Blocks(List<PageItem> items)
    {
        var lines = items.SelectMany(i => i switch
        {
            TextParagraph p => p.Lines,
            TextLine l => [l],
            _ => (IEnumerable<TextLine>)[],
        }).Where(l => l.Text.Trim().Length > 0).ToList();

        // Turned text (a stamp, a side label) can't flow with its neighbours: it stands alone.
        var turned = lines.Where(l => l.Angle != 0).ToList();
        lines = lines.Where(l => l.Angle == 0).OrderByDescending(l => l.Y).ThenBy(l => l.Bounds.Left).ToList();

        // Rows: lines sharing a baseline, left to right.
        var rows = new List<Row>();
        foreach (var line in lines)
        {
            var pieces = PiecesOf(line);
            var piece = pieces[0];
            var row = rows.LastOrDefault(r => Math.Abs(r.Baseline - line.Y) < 0.3 * Math.Max(r.Size, line.Size) && line.Bounds.Left >= r.Right - 1);
            if (row == null)
            {
                rows.Add(new Row(pieces, line.Y, line.Size, line.Bounds.Top, line.Bounds.Bottom, line.Bounds.Left, line.Bounds.Right));
                continue;
            }

            var gap = line.Bounds.Left - row.Right;
            var size = Math.Max(row.Size, line.Size);
            if (gap > 2 * size)
            {
                piece = piece with { Tab = true };
            }
            else if (gap > 0.15 * size && !row.Pieces[^1].Text.EndsWith(' ') && !line.Text.StartsWith(' '))
            {
                // The space goes with the words before, so a bold word's run is just the word.
                row.Pieces[^1] = row.Pieces[^1] with { Text = row.Pieces[^1].Text + " " };
            }

            row.Pieces.Add(piece);
            row.Pieces.AddRange(pieces.Skip(1));
            rows[rows.IndexOf(row)] = row with { Top = Math.Max(row.Top, line.Bounds.Top), Bottom = Math.Min(row.Bottom, line.Bounds.Bottom), Right = line.Bounds.Right, Size = size };
        }

        rows = [.. rows.OrderByDescending(r => r.Baseline).ThenBy(r => r.Left)];

        // Paragraphs: rows starting at the same place, one under the other at an even step.
        var blocks = new List<Block>();
        List<Row> run = [];
        void Close()
        {
            if (run.Count > 0)
            {
                blocks.Add(Paragraph(run));
                run = [];
            }
        }

        foreach (var row in rows)
        {
            if (run.Count > 0 && !Continues(run, row))
            {
                Close();
            }

            run.Add(row);
        }

        Close();
        foreach (var line in turned)
        {
            blocks.Add(new Block(line.Bounds.Top, line.Bounds.Bottom, line.Bounds.Left, line.Bounds.Right,
                [new Piece(line.Text, line.Family, line.Size, line.Bold, line.Italic, line.Color, line.Bounds.Left)]));
        }

        foreach (var pic in items.OfType<PagePicture>().Where(p => p.Bounds.Width > 4 && p.Bounds.Height > 4))
        {
            blocks.Add(new Block(pic.Bounds.Top, pic.Bounds.Bottom, pic.Bounds.Left, pic.Bounds.Right, [], pic.Bounds));
        }

        blocks.Sort((a, b) => b.Top != a.Top ? b.Top.CompareTo(a.Top) : a.Left.CompareTo(b.Left));
        return blocks;
    }

    /// <summary>A line's words as pieces in their looks: one piece, or one for each look of a line in several.</summary>
    private static List<Piece> PiecesOf(TextLine line)
    {
        if (line.Spans.Count < 2)
        {
            return [new Piece(line.Text, line.Family, line.Size, line.Bold, line.Italic, line.Color, line.Bounds.Left)];
        }

        return [.. line.Spans.Where(s => s.Start < line.Text.Length).Select(s => new Piece(
            line.Text.Substring(s.Start, Math.Min(s.Length, line.Text.Length - s.Start)), s.Style.Family, s.Style.Size, s.Style.Bold, s.Style.Italic, s.Style.Color, line.Bounds.Left))];
    }

    private static bool Continues(List<Row> run, Row next)
    {
        var first = run[0];
        if (next.HasTab || first.HasTab || Math.Abs(next.Left - first.Left) > 0.5 * first.Size || Math.Abs(next.Size - first.Size) > 0.2 * first.Size)
        {
            return false;
        }

        var step = run[^1].Baseline - next.Baseline;
        return step >= first.Size * 0.9 && step <= 1.8 * first.Size
            && (run.Count == 1 || Math.Abs(step - (run[0].Baseline - run[1].Baseline)) <= 0.15 * first.Size);
    }

    /// <summary>
    /// Rows as one paragraph: a row nearly as wide as the widest runs on into the next (a space,
    /// or nothing after a hyphen); a shorter one ended where the writer ended it (a line break).
    /// </summary>
    private static Block Paragraph(List<Row> rows)
    {
        var widest = rows.Max(r => r.Right - r.Left);
        var pieces = new List<Piece>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var start = row.Pieces[0];
            if (i > 0)
            {
                var before = rows[i - 1];
                var join = before.Right - before.Left < 0.75 * widest ? "\n" : before.Text.TrimEnd().EndsWith('-') ? "" : " ";
                start = start with { Text = join + start.Text.TrimStart() };
            }

            pieces.Add(start);
            pieces.AddRange(row.Pieces.Skip(1));
        }

        // Neighbours in the same style become one piece.
        var merged = new List<Piece>();
        foreach (var piece in pieces)
        {
            if (merged.Count > 0 && !piece.Tab && merged[^1] is var last && last.Family == piece.Family && last.Bold == piece.Bold && last.Italic == piece.Italic
                && last.Color == piece.Color && Math.Abs(last.Size - piece.Size) < 0.05 * last.Size)
            {
                merged[^1] = last with { Text = last.Text + piece.Text };
            }
            else
            {
                merged.Add(piece);
            }
        }

        return new Block(rows.Max(r => r.Top), rows.Min(r => r.Bottom), rows.Min(r => r.Left), rows.Max(r => r.Right), merged);
    }

    /// <summary>The page's own left and right margins: where its content starts and ends, within reason.</summary>
    private static (double Left, double Right) Margins(List<Block> blocks, double width) => blocks.Count == 0
        ? (72, 72)
        : (Math.Clamp(blocks.Min(b => b.Left), 18, 108), Math.Clamp(width - blocks.Max(b => b.Right), 18, 108));

    private static string TextParagraph(Block block, double left, double right, double pageWidth, double before, bool pageBreak)
    {
        var xml = new StringBuilder("<w:p><w:pPr>");
        var middle = (block.Left + block.Right) / 2;
        var centred = !block.Pieces.Any(p => p.Tab) && !block.Pieces.Any(p => p.Text.Contains('\n')) && Math.Abs(middle - pageWidth / 2) < 0.03 * pageWidth && block.Left - left > 36;
        var tabs = block.Pieces.Where(p => p.Tab).Select(p => Twips(Math.Max(0, p.Left - left))).Where(t => t > 0).Distinct().Order().ToList();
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
            if (piece.Tab)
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
