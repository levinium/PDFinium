using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>An area of a page marked to be redacted, in PDF user space.</summary>
public sealed record RedactionMark(int PageIndex, PdfRect Area);

/// <summary>
/// Redaction: areas are marked first (shown, changeable, undoable), then applied together, which
/// takes out of the file everything under them and covers them with black.
/// </summary>
public sealed partial class DocumentSession
{
    /// <summary>The areas marked and not yet applied.</summary>
    public IReadOnlyList<RedactionMark> RedactionMarks { get; private set; } = [];

    public event EventHandler? RedactionMarksChanged;

    /// <summary>Makes <paramref name="marks"/> the marked areas, as one undo step.</summary>
    public void SetRedactionMarks(IReadOnlyList<RedactionMark> marks, string description)
    {
        var before = RedactionMarks;
        if (before.SequenceEqual(marks))
        {
            return;
        }

        ShowRedactionMarks(marks);
        Undo.Push(new UndoStep(description, () => ShowRedactionMarks(before), () => ShowRedactionMarks(marks)));
    }

    private void ShowRedactionMarks(IReadOnlyList<RedactionMark> marks)
    {
        RedactionMarks = marks;
        RedactionMarksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The form fields and comments (with their replies) that touch a marked area: they go too.</summary>
    public (List<FormField> Fields, List<Comment> Comments) UnderRedactionMarks()
    {
        bool Touches(int page, PdfRect r) => RedactionMarks.Any(m => m.PageIndex == page && Overlaps(Normal(r), Normal(m.Area)));
        var fields = Fields.Where(f => Touches(f.PageIndex, f.Rect)).ToList();
        var notes = Comments.Where(c => !c.IsReply && Touches(c.PageIndex, c.Rect)).ToHashSet();
        var comments = Comments.Where(c => notes.Contains(c) || (c.InReplyTo is { } parent && notes.Contains(parent))).ToList();
        return (fields, comments);
    }

    /// <summary>
    /// Takes everything under the marked areas out of the document, as one undo step: the words,
    /// pictures and drawings there, and the fields and comments touching them. The document is
    /// written whole afterwards, so saving it keeps no trace of what was taken out.
    /// </summary>
    /// <returns>How many pages were redacted.</returns>
    public async Task<int> ApplyRedactionsAsync()
    {
        var marks = RedactionMarks.Where(m => m.PageIndex >= 0 && m.PageIndex < Pages.Count).ToList();
        if (marks.Count == 0)
        {
            return 0;
        }

        var before = Capture();
        var (fields, comments) = UnderRedactionMarks();
        _restoring = true;
        try
        {
            foreach (var f in fields)
            {
                Fields.Remove(f);
            }

            foreach (var c in comments)
            {
                Comments.Remove(c);
            }

            RedactionMarks = [];
        }
        finally
        {
            _restoring = false;
        }

        PdfSource source;
        try
        {
            var bytes = await Task.Run(Build);
            var redacted = await PdfiumDocument.RedactAsync(bytes, [.. marks.Select(m => new RedactArea(m.PageIndex, m.Area))]);
            var pages = marks.Select(m => m.PageIndex).ToHashSet();
            var whole = await Task.Run(() =>
            {
                using var written = PdfSource.Open(redacted);
                return PdfRewriter.Redacted(written, pages);
            });
            source = await Task.Run(() => PdfSource.Open(whole));
        }
        catch
        {
            await RestoreAsync(before);
            throw;
        }

        var read = await Task.Run(() => FormReader.Read(source));
        var read2 = await Task.Run(() => CommentReader.Read(source));
        var after = Fresh(source, read, read2);
        _retired.AddRange(new[] { before.Source, source }.Except(_retired));
        await RestoreAsync(after);
        _pagesChanged = true;
        Undo.Push(new UndoStep("Redact", () => _ = RestoreAsync(before), () => _ = RestoreAsync(after)));
        return marks.Select(m => m.PageIndex).Distinct().Count();
    }

    private static PdfRect Normal(PdfRect r) => new(Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top));

    private static bool Overlaps(PdfRect a, PdfRect b) => a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;
}
