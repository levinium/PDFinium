using PDFinium.Core.Pdf;

namespace PDFinium.Core.Annotations;

/// <summary>Changes to pages' /Annots arrays that the form writer applies along with its own.</summary>
public sealed class PageAnnotEdits
{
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

        foreach (var c in comments)
        {
            if (c.PageIndex < 0 || c.PageIndex >= source.Pages.Count || (c.InReplyTo is { } p && !refs.ContainsKey(p)))
            {
                continue;
            }

            var page = source.Pages[c.PageIndex];
            var pageRef = new PdfRef(page.Reference.ObjectNumber, page.Reference.Generation);
            var reference = refs[c];
            var values = c.Values();
            if (Existing(c))
            {
                var record = read.Records[c.ObjectNumber!.Value];
                var saved = c.Saved;
                if (saved == null || values with { Resolved = false } != saved with { Resolved = false })
                {
                    var dict = PdfDict.FromToken(record.Dict);
                    Fill(dict, c, now);
                    if (saved != null && saved.Text != c.Text)
                    {
                        dict["RC"] = null; // Rich text would show the old words in Acrobat.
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
