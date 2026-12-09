using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// One open file: its bytes, the PDFium copy used for display, the form model and its undo
/// history. Saving writes the form back as an incremental update; the file on disk changes only
/// when the user saves.
/// </summary>
public sealed class DocumentSession : IChangeRecorder, IAsyncDisposable
{
    private PdfSource _source;
    private FormReadResult _read;
    private CommentReadResult _comments;

    private DocumentSession(string? path, PdfSource source, FormReadResult read, CommentReadResult comments, PdfiumDocument pdfium)
    {
        _comments = comments;
        Path = path;
        _source = source;
        _read = read;
        Pdfium = pdfium;
        foreach (var f in read.Fields)
        {
            f.Recorder = this;
        }

        Fields = new ObservableCollection<FormField>(read.Fields);
        Fields.CollectionChanged += OnFieldsChanged;
        foreach (var c in comments.Comments)
        {
            c.Recorder = this;
        }

        Comments = new ObservableCollection<Comment>(comments.Comments);
        Comments.CollectionChanged += OnCommentsChanged;
    }

    /// <summary>Where the file lives; null for a document never saved (recovered, or opened from bytes).</summary>
    public string? Path { get; private set; }

    /// <summary>The name offered when a never-saved document is first saved (from the Word file it came from).</summary>
    public string? SuggestedName { get; set; }

    public string DisplayName => Path == null ? SuggestedName ?? "Untitled.pdf" : System.IO.Path.GetFileName(Path);

    public PdfiumDocument Pdfium { get; }

    public IReadOnlyList<SourcePage> Pages => _source.Pages;

    /// <summary>The fields in tab order.</summary>
    public ObservableCollection<FormField> Fields { get; }

    /// <summary>Notes, each followed by its replies.</summary>
    public ObservableCollection<Comment> Comments { get; }

    public UndoStack Undo { get; } = new();

    /// <summary>Fields in the file PDFinium shows but keeps as they are (push buttons, signed signatures).</summary>
    public int KeptFieldCount => _read.KeptFieldCount;

    /// <summary>True when the file had an XFA form, which saving replaces with the standard AcroForm.</summary>
    public bool HadXfa => _read.HasXfa;

    public bool CanSave => !_source.IsEncrypted;

    // Editing existing text ---------------------------------------------------------------------

    private readonly Dictionary<int, Task<List<Text.TextLine>>> _lines = [];
    private readonly Dictionary<Text.TextLine, string> _textEdits = [];

    /// <summary>Lines whose words have been changed since the file was opened or saved, with their new words.</summary>
    public IReadOnlyDictionary<Text.TextLine, string> TextEdits => _textEdits;

    /// <summary>After the pages show changed text: the page pictures need drawing again.</summary>
    public event EventHandler? TextChanged;

    /// <summary>The page's editable lines, as the file has them (edits don't change this list).</summary>
    public Task<List<Text.TextLine>> TextLinesAsync(int page)
    {
        if (!_lines.TryGetValue(page, out var task) || task.IsFaulted)
        {
            _lines[page] = task = ReadLines(page);
        }

        return task;
    }

    private async Task<List<Text.TextLine>> ReadLines(int page) => Text.TextLine.Group(page, await Pdfium.ReadTextRunsAsync(page));

    /// <summary>Gives a line new words (its own words again take the edit away), as one undo step.</summary>
    public void EditText(Text.TextLine line, string text)
    {
        text = text.ReplaceLineEndings(" ").TrimEnd();
        var before = _textEdits.TryGetValue(line, out var old) ? old : null;
        var after = text == line.Text ? null : text;
        if (before == after)
        {
            return;
        }

        void Set(string? value)
        {
            if (value == null)
            {
                _textEdits.Remove(line);
            }
            else
            {
                _textEdits[line] = value;
            }

            _ = ShowTextEditsAsync();
        }

        Set(after);
        Undo.Push(new UndoStep("Edit text", () => Set(before), () => Set(after)));
    }

    private IReadOnlyList<TextReplacement> Replacements() =>
        [.. _textEdits.Select(e => new TextReplacement(e.Key.PageIndex, e.Key.Objects, e.Value, e.Key.StandardFont, e.Key.Size, e.Key.X, e.Key.Y, e.Key.Color))];

    private int _textVersion;

    /// <summary>Redraws the pages from the file with the edits made.</summary>
    private async Task ShowTextEditsAsync()
    {
        var version = ++_textVersion;
        await Pdfium.ReloadAsync(_source.Bytes, Replacements());
        if (version == _textVersion)
        {
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public static async Task<DocumentSession> OpenAsync(string path, string? password = null)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        return await OpenAsync(bytes, path, password);
    }

    public static async Task<DocumentSession> OpenAsync(byte[] bytes, string? path, string? password = null)
    {
        var pdfium = await PdfiumDocument.OpenAsync(bytes, password);
        try
        {
            var source = await Task.Run(() => PdfSource.Open(bytes, password));
            var read = await Task.Run(() => FormReader.Read(source));
            var comments = await Task.Run(() => CommentReader.Read(source));
            return new DocumentSession(path, source, read, comments, pdfium);
        }
        catch
        {
            await pdfium.DisposeAsync();
            throw;
        }
    }

    /// <summary>The file as it would be saved now.</summary>
    public byte[] Build() => BuildWithComments().Bytes;

    private (byte[] Bytes, Dictionary<Comment, long> Added) BuildWithComments()
    {
        var added = new Dictionary<Comment, long>();

        // Changed text first: PDFium writes the pages' new content as one update; fields and
        // comments are written as another on top of it.
        var source = _textEdits.Count == 0
            ? _source
            : PdfSource.Open(PdfiumDocument.SaveWithTextAsync(_source.Bytes, Replacements()).GetAwaiter().GetResult());
        try
        {
            var bytes = FormWriter.Save(source, _read, Fields,
                (writer, edits) => added = CommentWriter.Apply(source, _comments, Comments, writer, edits, DateTimeOffset.Now));
            return (bytes, added);
        }
        finally
        {
            if (source != _source)
            {
                source.Dispose();
            }
        }
    }

    /// <summary>
    /// Saves to <paramref name="path"/> (the current file when null). The new bytes are written to
    /// a temporary file beside the target first and then moved over it, so a failed save never
    /// leaves a half-written file.
    /// </summary>
    public async Task SaveAsync(string? path = null)
    {
        path ??= Path ?? throw new InvalidOperationException("Choose where to save the file.");
        var (bytes, added) = await Task.Run(BuildWithComments);
        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, path, overwrite: true);

        // Later saves build on this version, and every field now exists in the file by its name.
        var source = PdfSource.Open(bytes);
        var read = FormReader.Read(source);
        var comments = CommentReader.Read(source);
        _source.Dispose();
        _source = source;
        _read = read;
        _comments = comments;
        foreach (var f in Fields)
        {
            f.OriginalName = f.Name.Trim();
        }

        foreach (var c in Comments)
        {
            if (added.TryGetValue(c, out var number))
            {
                c.ObjectNumber = number;
            }

            c.Saved = c.Values();
        }

        Path = path;
        Undo.MarkSaved();

        // Saved text edits are part of the file now: the lines are read again from it, and the
        // steps that made them can't be undone any more.
        if (_textEdits.Count > 0)
        {
            _textEdits.Clear();
            _lines.Clear();
            Undo.Clear();
            await Pdfium.ReloadAsync(bytes, []);
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Record(object target, string property, object? oldValue, object? newValue, Action<object?> apply)
    {
        // Typing into one property of one field or comment merges into a single step.
        var merge = property is nameof(FormField.Name) or nameof(FormField.Value) or nameof(FormField.Tooltip) or nameof(FormField.DefaultValue) or nameof(Comment.Text)
            ? (target, property)
            : (object?)null;
        var description = target is Comment ? DescribeComment(property) : Describe(property);
        Undo.Push(new UndoStep(description, () => apply(oldValue), () => apply(newValue), merge));
    }

    private static string DescribeComment(string property) => property switch
    {
        nameof(Comment.Rect) or nameof(Comment.PageIndex) => "Move comment",
        nameof(Comment.Resolved) => "Resolve comment",
        nameof(Comment.Color) => "Change comment color",
        _ => "Edit comment",
    };

    private static string Describe(string property) => property switch
    {
        nameof(FormField.Rect) => "Move field",
        nameof(FormField.Value) => "Fill field",
        nameof(FormField.PageIndex) => "Move field",
        _ => "Change " + string.Concat(property.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString())).ToLowerInvariant(),
    };

    private void OnFieldsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var f in e.NewItems?.OfType<FormField>() ?? [])
        {
            f.Recorder = this;
        }

        if (Undo.IsReplaying)
        {
            return;
        }

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                var added = e.NewItems!.OfType<FormField>().ToList();
                var at = e.NewStartingIndex;
                Undo.Push(new UndoStep(added.Count == 1 ? "Add field" : "Add fields",
                    () => { foreach (var f in added) Fields.Remove(f); },
                    () => { for (var i = 0; i < added.Count; i++) Fields.Insert(Math.Min(at + i, Fields.Count), added[i]); }));
                break;
            case NotifyCollectionChangedAction.Remove:
                var removed = e.OldItems!.OfType<FormField>().ToList();
                var from = e.OldStartingIndex;
                Undo.Push(new UndoStep(removed.Count == 1 ? "Delete field" : "Delete fields",
                    () => { for (var i = 0; i < removed.Count; i++) Fields.Insert(Math.Min(from + i, Fields.Count), removed[i]); },
                    () => { foreach (var f in removed) Fields.Remove(f); }));
                break;
            case NotifyCollectionChangedAction.Move:
                var moved = (FormField)e.OldItems![0]!;
                var (oldIndex, newIndex) = (e.OldStartingIndex, e.NewStartingIndex);
                Undo.Push(new UndoStep("Change tab order",
                    () => Fields.Move(Fields.IndexOf(moved), oldIndex),
                    () => Fields.Move(Fields.IndexOf(moved), newIndex)));
                break;
        }
    }

    private void OnCommentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var c in e.NewItems?.OfType<Comment>() ?? [])
        {
            c.Recorder = this;
        }

        if (Undo.IsReplaying)
        {
            return;
        }

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                var added = e.NewItems!.OfType<Comment>().ToList();
                var at = e.NewStartingIndex;
                Undo.Push(new UndoStep(added.Any(c => !c.IsReply) ? "Add comment" : "Reply",
                    () => { foreach (var c in added) Comments.Remove(c); },
                    () => { for (var i = 0; i < added.Count; i++) Comments.Insert(Math.Min(at + i, Comments.Count), added[i]); }));
                break;
            case NotifyCollectionChangedAction.Remove:
                var removed = e.OldItems!.OfType<Comment>().ToList();
                var from = e.OldStartingIndex;
                Undo.Push(new UndoStep("Delete comment",
                    () => { for (var i = 0; i < removed.Count; i++) Comments.Insert(Math.Min(from + i, Comments.Count), removed[i]); },
                    () => { foreach (var c in removed) Comments.Remove(c); }));
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _source.Dispose();
        await Pdfium.DisposeAsync();
    }
}
