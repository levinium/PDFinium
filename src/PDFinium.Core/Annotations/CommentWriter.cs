using PDFinium.Core.Pdf;

namespace PDFinium.Core.Annotations;

/// <summary>Changes to pages' /Annots arrays that the form writer applies along with its own.</summary>
public sealed class PageAnnotEdits
{
    /// <summary>Catalog entries to set (null removes one), such as the bookmarks' outline.</summary>
    public Dictionary<string, PdfValue?> Catalog { get; } = [];

    /// <summary>Annotations (by object number) to take off their page.</summary>
    public HashSet<long> Remove { get; } = [];

    /// <summary>Annotations to add, per page, after the form's widgets.</summary>
    public Dictionary<int, List<PdfRef>> Add { get; } = [];

    public void Append(int page, PdfRef reference)
    {
        if (!Add.TryGetValue(page, out var list))
        {
            Add[page] = list = [];
        }

        list.Add(reference);
    }
}

/// <summary>
/// Writes comments into the incremental update. Comments read from the file are rewritten in
/// place (same object number, every entry PDFinium doesn't edit kept) only when they changed;
/// new ones get new objects; deleted ones leave their page with their popup and review states.
/// </summary>
public static class CommentWriter
{
    // Print, NoZoom, NoRotate: how Acrobat writes a note. Review states add Hidden.
    private const int NoteFlags = 4 | 8 | 16;
    private const int StateFlags = NoteFlags | 2;

    /// <returns>The object number given to each comment added here.</returns>
    public static Dictionary<Comment, long> Apply(PdfSource source, CommentReadResult read, IReadOnlyList<Comment> comments,
        IncrementalWriter writer, PageAnnotEdits edits, DateTimeOffset now)
    {
        var assigned = new Dictionary<Comment, long>();
        bool Existing(Comment c) => c.ObjectNumber is { } n && read.Records.ContainsKey(n);

        var kept = comments.Where(Existing).Select(c => c.ObjectNumber!.Value).ToHashSet();
        foreach (var (number, record) in read.Records.Where(r => !kept.Contains(r.Key)))
        {
            edits.Remove.Add(number);
            Forget(record, edits);
        }

        var refs = new Dictionary<Comment, PdfRef>();
        foreach (var c in comments)
        {
            if (Existing(c))
            {
                refs[c] = read.Records[c.ObjectNumber!.Value].Reference;
            }
            else
            {
                refs[c] = writer.Allocate();
                assigned[c] = refs[c].Number;
            }
        }

        // A page whose pictures, shapes and text boxes were put in a new order: they leave its
        // /Annots and go back on in their order (new ones go on after the file's own anyway).
        var reordered = new HashSet<int>();
        var readOrder = read.Comments.Where(c => c.ObjectNumber != null).Select((c, i) => (c.ObjectNumber!.Value, i)).ToDictionary(x => x.Value, x => x.i);
        foreach (var onPage in comments.Where(c => DocumentSession.IsLayered(c) && c.PageIndex >= 0).GroupBy(c => c.PageIndex))
        {
            var order = onPage.Select(c => Existing(c) && readOrder.TryGetValue(c.ObjectNumber!.Value, out var i) ? i : int.MaxValue).ToList();
            if (order.Zip(order.Skip(1)).Any(pair => pair.First > pair.Second))
            {
                reordered.Add(onPage.Key);
            }
        }

        foreach (var c in comments)
        {
            if (c.PageIndex < 0 || c.PageIndex >= source.Pages.Count || (c.InReplyTo is { } p && !refs.ContainsKey(p)))
            {
                continue;
            }

            var page = source.Pages[c.PageIndex];
            var pageRef = new PdfRef(page.Reference.ObjectNumber, page.Reference.Generation);
            var reference = refs[c];
            if (reordered.Contains(c.PageIndex) && Existing(c) && DocumentSession.IsLayered(c) && read.Records[c.ObjectNumber!.Value].PageIndex == c.PageIndex)
            {
                edits.Remove.Add(reference.Number);
                edits.Append(c.PageIndex, reference);
            }
            var values = c.Values();
            if (Existing(c))
            {
                var record = read.Records[c.ObjectNumber!.Value];
                var saved = c.Saved;
                if (saved == null || values with { Resolved = false } != saved with { Resolved = false })
                {
                    var dict = PdfDict.FromToken(record.Dict);
                    if (c.IsLink)
                    {
                        LinkEntries(dict, c, source);
                    }
                    else
                    {
                        Fill(dict, c, now);
                    }

                    if (saved != null && saved.Text != c.Text)
                    {
                        dict["RC"] = null; // Rich text would show the old words in Acrobat.
                    }

                    if (c.IsMarkup && saved != null && (saved.Color != c.Color || !saved.Quads.SequenceEqual(c.Quads)))
                    {
                        dict["AP"] = new PdfDict().Set("N", writer.Add(MarkupAppearance(c)));
                        dict["QuadPoints"] = QuadPoints(c.Quads);
                        dict["Rect"] = Bounds(c.Quads);
                    }

                    if (c.IsTextBox)
                    {
                        TextBoxEntries(dict, c, writer);
                    }

                    if (c.IsShape)
                    {
                        ShapeEntries(dict, c, writer);
                    }

                    if (record.PageIndex != c.PageIndex)
                    {
                        edits.Remove.Add(reference.Number);
                        Forget(record, edits);
                        dict["Popup"] = null;
                        dict["P"] = pageRef;
                        edits.Append(c.PageIndex, reference);
                    }

                    writer.Set(reference, dict);
                }

                if (!c.IsReply && saved != null && saved.Resolved != c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                continue;
            }

            if (c.IsLink)
            {
                var link = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", "Link")
                    .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                    .Set("F", PdfNumber.Int(4))
                    .Set("P", pageRef)
                    .Set("Border", PdfArray.Numbers(0, 0, 0));
                LinkEntries(link, c, source);
                edits.Append(c.PageIndex, reference);
                writer.Set(reference, link);
                continue;
            }

            if (c.IsImage && !c.IsReply && c.Image is { } picture)
            {
                var stamp = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", "Stamp")
                    .Set("Subj", new PdfTextString(c.IsSignature ? "Signature" : "Image"))
                    .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                    .Set("CreationDate", new PdfTextString(CommentReader.FormatDate(c.Modified)))
                    .Set("F", PdfNumber.Int(4))
                    .Set("P", pageRef);
                Fill(stamp, c, now);
                stamp["C"] = null;

                // The image fills a unit box; viewers stretch the appearance to /Rect, so moving
                // or resizing later only changes /Rect.
                var (pixels, mask) = picture.ToPdf();
                if (mask != null)
                {
                    pixels.Dict.Set("SMask", writer.Add(mask));
                }

                var appearance = new PdfStream(
                    new PdfDict()
                        .Name("Type", "XObject")
                        .Name("Subtype", "Form")
                        .Set("BBox", PdfArray.Numbers(0, 0, 1, 1))
                        .Set("Resources", new PdfDict().Set("XObject", new PdfDict().Set("Im0", writer.Add(pixels)))),
                    "q 1 0 0 1 0 0 cm /Im0 Do Q"u8.ToArray());
                stamp.Set("AP", new PdfDict().Set("N", writer.Add(appearance)));
                edits.Append(c.PageIndex, reference);
                if (c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                writer.Set(reference, stamp);
                continue;
            }

            if (c.IsShape && !c.IsReply)
            {
                var shape = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", c.Kind switch { CommentKind.Ellipse => "Circle", CommentKind.Line or CommentKind.Arrow => "Line", CommentKind.Ink => "Ink", _ => "Square" })
                    .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                    .Set("CreationDate", new PdfTextString(CommentReader.FormatDate(c.Modified)))
                    .Set("F", PdfNumber.Int(4))
                    .Set("P", pageRef);
                if (c.Kind == CommentKind.Whiteout)
                {
                    shape.Set("Subj", new PdfTextString("Whiteout"));
                }

                Fill(shape, c, now);
                ShapeEntries(shape, c, writer);
                edits.Append(c.PageIndex, reference);
                if (c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                writer.Set(reference, shape);
                continue;
            }

            if (c.IsTextBox && !c.IsReply)
            {
                var box = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", "FreeText")
                    .Name("IT", "FreeTextTypeWriter")
                    .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                    .Set("CreationDate", new PdfTextString(CommentReader.FormatDate(c.Modified)))
                    .Set("F", PdfNumber.Int(4))
                    .Set("P", pageRef)
                    .Set("BS", new PdfDict().Set("W", PdfNumber.Int(0)));
                Fill(box, c, now);
                TextBoxEntries(box, c, writer);
                edits.Append(c.PageIndex, reference);
                if (c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                writer.Set(reference, box);
                continue;
            }

            if (c.IsMarkup && !c.IsReply)
            {
                var markup = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", c.Kind.ToString())
                    .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                    .Set("CreationDate", new PdfTextString(CommentReader.FormatDate(c.Modified)))
                    .Set("F", PdfNumber.Int(4))
                    .Set("P", pageRef)
                    .Set("QuadPoints", QuadPoints(c.Quads))
                    .Set("AP", new PdfDict().Set("N", writer.Add(MarkupAppearance(c))));
                Fill(markup, c, now);
                if (c.MarkOf != null)
                {
                    markup.Set("Subj", new PdfTextString("Link"));
                }

                markup["Rect"] = Bounds(c.Quads);
                edits.Append(c.PageIndex, reference);
                if (c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                writer.Set(reference, markup);
                continue;
            }

            var note = new PdfDict()
                .Name("Type", "Annot")
                .Name("Subtype", "Text")
                .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
                .Set("CreationDate", new PdfTextString(CommentReader.FormatDate(c.Modified)))
                .Set("F", PdfNumber.Int(NoteFlags))
                .Set("P", pageRef)
                .Name("Name", "Comment")
                .Set("Open", new PdfBool(false));
            Fill(note, c, now);
            if (c.InReplyTo is { } parent)
            {
                note.Set("IRT", refs[parent]).Name("RT", "R");
            }
            else
            {
                var r = c.Rect;
                var popup = writer.Add(new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", "Popup")
                    .Set("Rect", PdfArray.Numbers(r.Right, r.Top - 120, r.Right + 200, r.Top))
                    .Set("F", PdfNumber.Int(NoteFlags))
                    .Set("Parent", reference)
                    .Set("Open", new PdfBool(false)));
                note.Set("Popup", popup);
                note.Set("AP", new PdfDict().Set("N", writer.Add(NoteAppearance(c))));
                edits.Append(c.PageIndex, reference);
                edits.Append(c.PageIndex, popup);
                if (c.Resolved)
                {
                    edits.Append(c.PageIndex, writer.Add(State(c, reference, pageRef, now)));
                }

                writer.Set(reference, note);
                continue;
            }

            edits.Append(c.PageIndex, reference);
            writer.Set(reference, note);
        }

        return assigned;
    }

    /// <summary>A link's area and where it goes: a page as /Dest, a web address as a URI action.</summary>
    private static void LinkEntries(PdfDict dict, Comment c, PdfSource source)
    {
        var r = c.Rect;
        dict["Rect"] = PdfArray.Numbers(r.Left, r.Bottom, r.Right, r.Top);

        // Linked words over more than one line: only the words are live, not the box around them.
        dict["QuadPoints"] = c.Quads.Count > 0 ? QuadPoints(c.Quads) : null;
        dict["Dest"] = null;
        dict["A"] = null;
        if (c.Link?.Uri is { } uri)
        {
            dict["A"] = new PdfDict().Name("S", "URI").Set("URI", new PdfTextString(uri));
        }
        else if (c.Link is { Page: >= 0 } target && target.Page < source.Pages.Count)
        {
            var page = source.Pages[target.Page].Reference;
            PdfValue pageRef = new PdfRef(page.ObjectNumber, page.Generation);
            dict["Dest"] = target.Top is { } top
                ? new PdfArray([pageRef, new PdfName("XYZ"), PdfNull.Instance, new PdfNumber(top), PdfNull.Instance])
                : new PdfArray([pageRef, new PdfName("Fit")]);
        }
    }

    private static PdfArray QuadPoints(IReadOnlyList<Pdfium.PdfRect> quads) =>
        new([.. quads.SelectMany(q => new[] { q.Left, q.Top, q.Right, q.Top, q.Left, q.Bottom, q.Right, q.Bottom }).Select(v => (PdfValue)new PdfNumber(v))]);

    private static void Forget(CommentRecord record, PageAnnotEdits edits)
    {
        if (record.Popup is { } popup)
        {
            edits.Remove.Add(popup.Number);
        }

        foreach (var state in record.States)
        {
            edits.Remove.Add(state.Number);
        }
    }

    /// <summary>What a text box needs beyond any comment: its size from its text, how it looks, and its font.</summary>
    private static void TextBoxEntries(PdfDict dict, Comment c, IncrementalWriter writer)
    {
        var b = TextBoxLayout.Bounds(c);
        dict["Rect"] = PdfArray.Numbers(b.Left, b.Bottom, b.Right, b.Top);
        dict["DA"] = new PdfTextString(TextBoxLayout.DefaultAppearance(c));
        dict["C"] = null; // No border colour: the text carries the colour.
        dict["RC"] = null;
        dict["AP"] = new PdfDict().Set("N", writer.Add(TextBoxLayout.Appearance(c)));
        dict[TextBoxLayout.SizingKey] = new PdfNumber((int)c.Sizing);
        dict[TextBoxLayout.VAlignKey] = c.VAlign == PDFinium.Core.Text.TextVAlign.Top ? null : new PdfNumber((int)c.VAlign);
    }

    /// <summary>What a shape needs beyond any comment: its outline, fill, line ends and how it looks.</summary>
    private static void ShapeEntries(PdfDict dict, Comment c, IncrementalWriter writer)
    {
        var whiteout = c.Kind == CommentKind.Whiteout;
        var width = whiteout ? 0 : c.LineWidth;
        dict["BS"] = new PdfDict().Name("S", "S").Set("W", new PdfNumber(width));
        dict["IC"] = whiteout ? PdfArray.Numbers(1, 1, 1) : null;
        if (c.IsLine)
        {
            var e = c.Ends;
            var r = Comment.LineBounds(e, width, c.Kind == CommentKind.Arrow);
            dict["Rect"] = PdfArray.Numbers(r.Left, r.Bottom, r.Right, r.Top);
            dict["L"] = PdfArray.Numbers(e.Left, e.Bottom, e.Right, e.Top);
            dict["LE"] = new PdfArray([new PdfName("None"), new PdfName(c.Kind == CommentKind.Arrow ? "OpenArrow" : "None")]);
        }

        if (c.IsInk)
        {
            dict["InkList"] = new PdfArray([.. c.InkPaths().Select(s => (PdfValue)PdfArray.Numbers([.. s.SelectMany(p => new[] { p.X, p.Y })]))]);
            dict["CA"] = c.Opacity < 1 ? new PdfNumber(c.Opacity) : null;
        }

        dict["AP"] = new PdfDict().Set("N", writer.Add(ShapeAppearance(c)));
    }

    /// <summary>A shape drawn in page space, its outline inside its box as Acrobat draws it.</summary>
    internal static PdfStream ShapeAppearance(Comment c)
    {
        static string N(double v) => Forms.AppearanceBuilder.N(v);
        var rgb = $"{N(((c.Color >> 16) & 0xFF) / 255.0)} {N(((c.Color >> 8) & 0xFF) / 255.0)} {N((c.Color & 0xFF) / 255.0)}";
        var w = c.Kind == CommentKind.Whiteout ? 0 : c.LineWidth;
        var ops = new System.Text.StringBuilder();
        var r = c.Rect;
        var bbox = r;
        switch (c.Kind)
        {
            case CommentKind.Whiteout:
                ops.Append($"1 g {N(r.Left)} {N(r.Bottom)} {N(r.Right - r.Left)} {N(r.Top - r.Bottom)} re f").Append('\n');
                break;
            case CommentKind.Ink:
                ops.Append($"/GS0 gs {N(w)} w 1 J 1 j {rgb} RG").Append('\n');
                foreach (var stroke in c.InkPaths())
                {
                    var path = Ink.Smooth(stroke);
                    ops.Append($"{N(path.Start.X)} {N(path.Start.Y)} m");
                    foreach (var (c1, c2, end) in path.Curves)
                    {
                        ops.Append($" {N(c1.X)} {N(c1.Y)} {N(c2.X)} {N(c2.Y)} {N(end.X)} {N(end.Y)} c");
                    }

                    ops.Append(" S").Append('\n');
                }

                break;
            case CommentKind.Rectangle:
                ops.Append($"{N(w)} w {rgb} RG {N(r.Left + w / 2)} {N(r.Bottom + w / 2)} {N(r.Right - r.Left - w)} {N(r.Top - r.Bottom - w)} re S").Append('\n');
                break;
            case CommentKind.Ellipse:
                const double k = 0.5523;
                var (cx, cy) = ((r.Left + r.Right) / 2, (r.Bottom + r.Top) / 2);
                var (rx, ry) = (Math.Max(0.5, (r.Right - r.Left - w) / 2), Math.Max(0.5, (r.Top - r.Bottom - w) / 2));
                ops.Append($"{N(w)} w {rgb} RG {N(cx + rx)} {N(cy)} m").Append('\n');
                ops.Append($"{N(cx + rx)} {N(cy + ry * k)} {N(cx + rx * k)} {N(cy + ry)} {N(cx)} {N(cy + ry)} c").Append('\n');
                ops.Append($"{N(cx - rx * k)} {N(cy + ry)} {N(cx - rx)} {N(cy + ry * k)} {N(cx - rx)} {N(cy)} c").Append('\n');
                ops.Append($"{N(cx - rx)} {N(cy - ry * k)} {N(cx - rx * k)} {N(cy - ry)} {N(cx)} {N(cy - ry)} c").Append('\n');
                ops.Append($"{N(cx + rx * k)} {N(cy - ry)} {N(cx + rx)} {N(cy - ry * k)} {N(cx + rx)} {N(cy)} c S").Append('\n');
                break;
            default:
                var e = c.Ends;
                bbox = Comment.LineBounds(e, w, c.Kind == CommentKind.Arrow);
                ops.Append($"{N(w)} w 1 J 1 j {rgb} RG {N(e.Left)} {N(e.Bottom)} m {N(e.Right)} {N(e.Top)} l S").Append('\n');
                if (c.Kind == CommentKind.Arrow && ArrowHead(e, w) is { } head)
                {
                    ops.Append($"{N(head.A.X)} {N(head.A.Y)} m {N(e.Right)} {N(e.Top)} l {N(head.B.X)} {N(head.B.Y)} l S").Append('\n');
                }

                break;
        }

        var dict = new PdfDict()
            .Name("Type", "XObject")
            .Name("Subtype", "Form")
            .Set("BBox", PdfArray.Numbers(bbox.Left, bbox.Bottom, bbox.Right, bbox.Top));
        if (c.IsInk)
        {
            // See-through ink (a highlighter) darkens what is under it, as a real one does.
            var state = new PdfDict().Name("Type", "ExtGState").Set("CA", new PdfNumber(c.Opacity));
            if (c.Opacity < 0.6)
            {
                state.Name("BM", "Multiply");
            }

            dict.Set("Resources", new PdfDict().Set("ExtGState", new PdfDict().Set("GS0", state)));
        }

        return new PdfStream(dict, System.Text.Encoding.ASCII.GetBytes(ops.ToString()));
    }

    /// <summary>The two back corners of an open arrowhead at a line's end, 30 degrees either side.</summary>
    public static ((double X, double Y) A, (double X, double Y) B)? ArrowHead(Pdfium.PdfRect ends, double width)
    {
        var (dx, dy) = (ends.Right - ends.Left, ends.Top - ends.Bottom);
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.01)
        {
            return null;
        }

        var (ux, uy) = (dx / length, dy / length);
        var reach = Comment.ArrowLength(width);
        var (cos, sin) = (Math.Cos(Math.PI / 6), Math.Sin(Math.PI / 6));
        return (
            (ends.Right - reach * (ux * cos - uy * sin), ends.Top - reach * (uy * cos + ux * sin)),
            (ends.Right - reach * (ux * cos + uy * sin), ends.Top - reach * (uy * cos - ux * sin)));
    }

    private static PdfArray Bounds(IReadOnlyList<Pdfium.PdfRect> quads) => PdfArray.Numbers(
        quads.Min(q => q.Left) - 1, quads.Min(q => q.Bottom) - 1, quads.Max(q => q.Right) + 1, quads.Max(q => q.Top) + 1);

    /// <summary>
    /// How marked-up text looks, drawn in page space: highlights as colour multiplied over the
    /// text (so the words stay readable), underlines and strike-throughs as lines.
    /// </summary>
    /// <summary>
    /// A sticky note's icon: a speech bubble in the note's colour with three lines of "writing",
    /// so every reader shows the same icon and flattening has something to draw.
    /// </summary>
    internal static PdfStream NoteAppearance(Comment c)
    {
        static string N(double v) => Forms.AppearanceBuilder.N(v);
        var (w, h) = (Math.Max(8, c.Rect.Right - c.Rect.Left), Math.Max(8, c.Rect.Top - c.Rect.Bottom));
        var rgb = string.Join(' ', new[] { (c.Color >> 16) & 0xFF, (c.Color >> 8) & 0xFF, c.Color & 0xFF }.Select(v => N(v / 255.0)));
        var (left, right, top, bottom) = (0.5, w - 0.5, h - 0.5, h * 0.28);
        var ops = new System.Text.StringBuilder()
            .Append(rgb).Append(" rg 0.25 0.25 0.25 RG 1 w 1 j\n")
            .Append($"{N(left)} {N(top)} m {N(right)} {N(top)} l {N(right)} {N(bottom)} l {N(w * 0.45)} {N(bottom)} l {N(w * 0.22)} 0.5 l {N(w * 0.28)} {N(bottom)} l {N(left)} {N(bottom)} l b\n")
            .Append("0.25 0.25 0.25 RG 0.8 w\n");
        for (var i = 1; i <= 3; i++)
        {
            var y = top - (top - bottom) * i / 4;
            ops.Append($"{N(w * 0.2)} {N(y)} m {N(w * (i == 3 ? 0.6 : 0.8))} {N(y)} l S\n");
        }

        var dict = new PdfDict()
            .Name("Type", "XObject")
            .Name("Subtype", "Form")
            .Set("BBox", PdfArray.Numbers(0, 0, w, h));
        return new PdfStream(dict, System.Text.Encoding.ASCII.GetBytes(ops.ToString()));
    }

    private static PdfStream MarkupAppearance(Comment c)
    {
        var rgb = string.Join(' ', new[] { (c.Color >> 16) & 0xFF, (c.Color >> 8) & 0xFF, c.Color & 0xFF }.Select(v => Forms.AppearanceBuilder.N(v / 255.0)));
        var ops = new System.Text.StringBuilder();
        if (c.Kind == CommentKind.Highlight)
        {
            ops.Append("/GS0 gs ").Append(rgb).Append(" rg").Append('\n');
            foreach (var q in c.Quads)
            {
                ops.Append($"{Forms.AppearanceBuilder.N(q.Left)} {Forms.AppearanceBuilder.N(q.Bottom)} {Forms.AppearanceBuilder.N(q.Right - q.Left)} {Forms.AppearanceBuilder.N(q.Top - q.Bottom)} re f").Append('\n');
            }
        }
        else
        {
            ops.Append(rgb).Append(" RG").Append('\n');
            foreach (var q in c.Quads)
            {
                var h = q.Top - q.Bottom;
                var width = Math.Max(0.5, h / 14);
                var y = c.Kind == CommentKind.Underline ? q.Bottom + width / 2 + h * 0.04 : q.Bottom + h * 0.42;
                ops.Append($"{Forms.AppearanceBuilder.N(width)} w {Forms.AppearanceBuilder.N(q.Left)} {Forms.AppearanceBuilder.N(y)} m {Forms.AppearanceBuilder.N(q.Right)} {Forms.AppearanceBuilder.N(y)} l S").Append('\n');
            }
        }

        var dict = new PdfDict()
            .Name("Type", "XObject")
            .Name("Subtype", "Form")
            .Set("BBox", Bounds(c.Quads));
        if (c.Kind == CommentKind.Highlight)
        {
            dict.Set("Resources", new PdfDict().Set("ExtGState", new PdfDict().Set("GS0", new PdfDict().Name("Type", "ExtGState").Name("BM", "Multiply"))));
        }

        return new PdfStream(dict, System.Text.Encoding.ASCII.GetBytes(ops.ToString()));
    }

    private static void Fill(PdfDict dict, Comment c, DateTimeOffset now)
    {
        var r = c.Rect;
        dict["Rect"] = PdfArray.Numbers(r.Left, r.Bottom, r.Right, r.Top);
        dict["Contents"] = new PdfTextString(c.Text);
        dict["T"] = new PdfTextString(c.Author);
        dict["M"] = new PdfTextString(CommentReader.FormatDate(c.Modified == DateTimeOffset.MinValue ? now : c.Modified));
        dict["C"] = PdfArray.Numbers(((c.Color >> 16) & 0xFF) / 255.0, ((c.Color >> 8) & 0xFF) / 255.0, (c.Color & 0xFF) / 255.0);
    }

    /// <summary>A review state annotation, as Acrobat records "Completed" and "None" (reopened).</summary>
    private static PdfDict State(Comment c, PdfRef note, PdfRef page, DateTimeOffset now)
    {
        var state = c.Resolved ? "Completed" : "None";
        var r = c.Rect;
        return new PdfDict()
            .Name("Type", "Annot")
            .Name("Subtype", "Text")
            .Set("Rect", PdfArray.Numbers(r.Left, r.Bottom, r.Right, r.Top))
            .Set("Contents", new PdfTextString($"{state} set by {c.Author}"))
            .Set("T", new PdfTextString(c.Author))
            .Set("M", new PdfTextString(CommentReader.FormatDate(now)))
            .Set("NM", new PdfTextString(Guid.NewGuid().ToString()))
            .Set("F", PdfNumber.Int(StateFlags))
            .Set("P", page)
            .Set("IRT", note)
            .Name("StateModel", "Review")
            .Set("State", new PdfTextString(state));
    }
}
