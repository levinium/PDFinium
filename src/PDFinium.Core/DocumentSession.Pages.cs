using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// Changing the pages themselves: their order, turn and size, adding and removing them. The
/// file as it would be saved is changed in one go and read again; undo puts back the whole
/// document as it was, fields, comments and unsaved edits included, so the steps before it
/// still undo.
/// </summary>
public sealed partial class DocumentSession
{
    private readonly List<PdfSource> _retired = [];
    private bool _restoring;
    private bool _pagesChanged;

    /// <summary>After pages were added, removed, moved, turned or resized: everything shown per page is laid out again.</summary>
    public event EventHandler? PagesChanged;

    /// <summary>Everything that changes when the pages do.</summary>
    private sealed record PagesState(
        PdfSource Source,
        FormReadResult Read,
        CommentReadResult CommentsRead,
        List<FormField> Fields,
        List<Comment> Comments,
        Dictionary<int, Task<List<PageItem>>> Items,
        Dictionary<PageItem, ItemEdit> Edits,
        List<PageItem> Added)
    {
        /// <summary>The bookmarks as they were, and as the file had them.</summary>
        public (IReadOnlyList<Navigation.Bookmark> Now, IReadOnlyList<Navigation.Bookmark> Read) Outline { get; init; }

        /// <summary>Watermarks and backgrounds added or taken off since the last save.</summary>
        public IReadOnlyList<PageObjectEdit> Stamps { get; init; } = [];

        /// <summary>The description and attached files as they are now, and as the file had them.</summary>
        public (Document.DocumentInfo Now, Document.DocumentInfo Read) Info { get; init; } = (new(), new());

        public (IReadOnlyList<Document.Attachment> Now, IReadOnlyList<Document.Attachment> Read) Attachments { get; init; } = ([], []);

        /// <summary>Areas marked for redaction, not applied yet.</summary>
        public IReadOnlyList<RedactionMark> RedactionMarks { get; init; } = [];
    }

    private PagesState Capture() => new(
        _source, _read, _comments, [.. Fields], [.. Comments], new(_items), new(_edits), [.. _added]) { Outline = (Outline, _outlineRead), Stamps = _stamps, RedactionMarks = RedactionMarks, Info = (Info, _infoRead), Attachments = (Attachments, _attachmentsRead) };

    /// <summary>The state of a file just written: nothing edited, its bookmarks read from it.</summary>
    private static PagesState Fresh(PdfSource source, FormReadResult read, CommentReadResult comments)
    {
        var outline = Navigation.OutlineReader.Read(source);
        var info = Document.DocumentInfoIO.Read(source);
        var attachments = Document.AttachmentIO.Read(source);
        return new(source, read, comments, [.. read.Fields], [.. comments.Comments], [], [], [])
        {
            Outline = (outline, outline), Info = (info, info), Attachments = (attachments, attachments),
        };
    }

    /// <summary>Makes <paramref name="steps"/> to the pages, as one step that undo takes back.</summary>
    public async Task ChangePagesAsync(string description, IReadOnlyList<PageStep> steps)
    {
        var before = Capture();
        var bytes = await Task.Run(Build);
        var changed = await PdfiumDocument.ChangePagesAsync(bytes, await Task.Run(() => WithWholeWidgets(bytes, steps)));
        var source = await Task.Run(() => PdfSource.Open(changed));
        var read = await Task.Run(() => FormReader.Read(source));
        var comments = await Task.Run(() => CommentReader.Read(source));
        var after = Fresh(source, read, comments);
        _retired.AddRange(new[] { before.Source, source }.Except(_retired));
        await RestoreAsync(after);

        // PDFium moves every comment's box with scaled content; a line's ends and a text box's
        // lettering are PDFinium's own, so they are scaled here and the comments written again.
        _restoring = true;
        bool scaled;
        try
        {
            scaled = steps is [PageStep.Resize { Scale: true } resize] && ScaleComments(before.Source, resize);
        }
        finally
        {
            _restoring = false;
        }

        // Fields a copied or inserted page brought: written into the form now, as new fields.
        if (scaled || read.Orphans.Count > 0)
        {
            var rebuilt = await Task.Run(Build);
            source = await Task.Run(() => PdfSource.Open(rebuilt));
            read = await Task.Run(() => FormReader.Read(source));
            comments = await Task.Run(() => CommentReader.Read(source));
            after = Fresh(source, read, comments);
            _retired.Add(source);
            await RestoreAsync(after);
        }
        _pagesChanged = true;
        Undo.Push(new UndoStep(description, () => _ = RestoreAsync(before), () => _ = RestoreAsync(after)));
    }

    /// <summary>
    /// Copied pages come from files whose fields' widgets carry everything themselves, since
    /// PDFium's copy loses a widget's link to its field: the fields then arrive whole.
    /// </summary>
    private static List<PageStep> WithWholeWidgets(byte[] bytes, IReadOnlyList<PageStep> steps)
    {
        byte[]? self = null;
        var result = new List<PageStep>();
        foreach (var step in steps)
        {
            result.Add(step switch
            {
                PageStep.Copy c => new PageStep.Insert(c.At, self ??= Unlinked(bytes, null) ?? bytes, c.Pages),
                PageStep.Insert i when Unlinked(i.From, i.Password) is { } whole => i with { From = whole },
                _ => step,
            });
        }

        return result;
    }

    /// <summary>The file with its widgets made whole, or null when it can't be read.</summary>
    private static byte[]? Unlinked(byte[] bytes, string? password)
    {
        try
        {
            using var source = PdfSource.Open(bytes, password);
            return FormReader.Unlinked(source);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Scales lines' ends and text boxes' lettering on the resized pages; true if any changed.</summary>
    private bool ScaleComments(PdfSource was, PageStep.Resize resize)
    {
        var changed = false;
        foreach (var page in resize.Pages.Where(p => p >= 0 && p < was.Pages.Count))
        {
            var g = was.Pages[page].Geometry;
            var m = resize.MatrixFor(g.CropBox, g.Rotate / 90);
            foreach (var c in Comments.Where(c => c.PageIndex == page))
            {
                if (c.Kind is CommentKind.Line or CommentKind.Arrow)
                {
                    var (x1, y1) = m.Apply(c.Ends.Left, c.Ends.Bottom);
                    var (x2, y2) = m.Apply(c.Ends.Right, c.Ends.Top);
                    c.Ends = new PdfRect(x1, y1, x2, y2);
                    changed = true;
                }
                else if (c.Kind == CommentKind.TextBox)
                {
                    c.FontSize *= Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>A new file holding copies of <paramref name="pages"/>, as this document would be saved now.</summary>
    public async Task<byte[]> ExtractPagesAsync(IReadOnlyList<int> pages)
    {
        var bytes = await Task.Run(Build);
        return await PdfiumDocument.ExtractPagesAsync(bytes, pages);
    }

    private async Task RestoreAsync(PagesState state)
    {
        _restoring = true;
        try
        {
            _source = state.Source;
            _read = state.Read;
            Pdfium.KeptWidgets = KeptWidgets(state.Source, state.Read);
            _comments = state.CommentsRead;
            Replace(Fields, state.Fields);
            Replace(Comments, state.Comments);
            _items.Clear();
            foreach (var (k, v) in state.Items)
            {
                _items[k] = v;
            }

            _edits.Clear();
            foreach (var (k, v) in state.Edits)
            {
                _edits[k] = v;
            }

            _added.Clear();
            _added.AddRange(state.Added);
            (Outline, _outlineRead) = state.Outline;
            _stamps = state.Stamps;
            RedactionMarks = state.RedactionMarks;
            (Info, _infoRead) = state.Info;
            (Attachments, _attachmentsRead) = state.Attachments;
        }
        finally
        {
            _restoring = false;
        }

        foreach (var f in Fields)
        {
            f.Recorder = this;
        }

        foreach (var c in Comments)
        {
            c.Recorder = this;
        }

        var version = ++ContentVersion;
        await Pdfium.ReloadAsync(_source.Bytes, ObjectEdits());
        if (version == ContentVersion)
        {
            ShownVersion = version;
        }

        PagesChanged?.Invoke(this, EventArgs.Empty);
        ContentChanged?.Invoke(this, EventArgs.Empty);
        OutlineChanged?.Invoke(this, EventArgs.Empty);
        RedactionMarksChanged?.Invoke(this, EventArgs.Empty);
        DocumentInfoChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Makes <paramref name="list"/> hold <paramref name="items"/>, one change at a time so listeners see each.</summary>
    private static void Replace<T>(System.Collections.ObjectModel.ObservableCollection<T> list, List<T> items)
    {
        var keep = items.ToHashSet();
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(list[i]))
            {
                list.RemoveAt(i);
            }
        }

        var have = list.ToHashSet();
        for (var i = 0; i < items.Count; i++)
        {
            if (!have.Contains(items[i]))
            {
                list.Insert(i, items[i]);
            }
            else if (!Equals(list[i], items[i]))
            {
                list.Move(list.IndexOf(items[i]), i);
            }
        }
    }
}
