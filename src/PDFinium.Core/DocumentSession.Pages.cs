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
        List<PageItem> Added);

    private PagesState Capture() => new(
        _source, _read, _comments, [.. Fields], [.. Comments], new(_items), new(_edits), [.. _added]);

    /// <summary>Makes <paramref name="steps"/> to the pages, as one step that undo takes back.</summary>
    public async Task ChangePagesAsync(string description, IReadOnlyList<PageStep> steps)
    {
        var before = Capture();
        var bytes = await Task.Run(Build);
        var changed = await PdfiumDocument.ChangePagesAsync(bytes, steps);
        var source = await Task.Run(() => PdfSource.Open(changed));
        var read = await Task.Run(() => FormReader.Read(source));
        var comments = await Task.Run(() => CommentReader.Read(source));
        var after = new PagesState(source, read, comments, [.. read.Fields], [.. comments.Comments], [], [], []);
        _retired.AddRange(new[] { before.Source, source }.Except(_retired));
        await RestoreAsync(after);
        _pagesChanged = true;
        Undo.Push(new UndoStep(description, () => _ = RestoreAsync(before), () => _ = RestoreAsync(after)));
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
