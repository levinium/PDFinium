using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Navigation;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// One open file: its bytes, the PDFium copy used for display, the form model and its undo
/// history. Saving writes the form back as an incremental update; the file on disk changes only
/// when the user saves.
/// </summary>
public sealed partial class DocumentSession : IChangeRecorder, IAsyncDisposable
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
        Pdfium.KeptWidgets = KeptWidgets(source, read);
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

    /// <summary>Fields that calculate, check or format with scripts PDFinium doesn't run (Acrobat does).</summary>
    public int ScriptedFieldCount => _read.ScriptedFieldCount;

    public bool CanSave => _securityProblem == null;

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
            // A protected file is edited unprotected in memory and protected again when saved.
            StandardSecurity? security = null;
            string? problem = null;
            byte[]? locked = null;
            if (await pdfium.IsEncryptedAsync())
            {
                locked = bytes;
                try
                {
                    using var encrypted = PdfSource.Open(bytes, password);
                    security = StandardSecurity.Read(encrypted, password ?? "")
                        ?? throw new NotSupportedException("PDFinium couldn't read this file's protection, so it can't save changes to it.");
                }
                catch (NotSupportedException e)
                {
                    problem = e.Message;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    problem = "PDFinium couldn't read this file's protection, so it can't save changes to it.";
                }

                var plain = await pdfium.SaveDecryptedAsync();
                await pdfium.DisposeAsync();
                pdfium = await PdfiumDocument.OpenAsync(plain);
                bytes = plain;
                password = null;
            }

            var source = await Task.Run(() => PdfSource.Open(bytes, password));
            var read = await Task.Run(() => FormReader.Read(source));
            var comments = await Task.Run(() => CommentReader.Read(source));
            var outline = await Task.Run(() => OutlineReader.Read(source));
            var session = new DocumentSession(path, source, read, comments, pdfium) { _outlineRead = outline, Outline = outline };
            session.ReadDocumentInfo(source);
            (session._security, session._securityProblem, session._lockedBytes) = (security, problem, locked);
            session.SnapshotFields();
            return session;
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
        var source = !HasContentChanges
            ? _source
            : PdfSource.Open(PdfiumDocument.SaveWithEditsAsync(_source.Bytes, ObjectEdits()).GetAwaiter().GetResult());
        try
        {
            var bytes = FormWriter.Save(source, _read, Fields,
                (writer, edits) =>
                {
                    added = CommentWriter.Apply(source, _comments, [.. Comments.Where(c => !_drafts.Contains(c))], writer, edits, DateTimeOffset.Now);
                    if (HasOutlineChanges)
                    {
                        edits.Catalog["Outlines"] = OutlineWriter.Write(source, Outline, writer);
                    }

                    if (HasInfoChanges)
                    {
                        Document.DocumentInfoIO.Write(source, Info, writer, edits.Catalog);
                    }

                    if (HasAttachmentChanges)
                    {
                        edits.Catalog["Names"] = Document.AttachmentIO.Names(source, Attachments, writer);
                    }
                });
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
        CheckAllowed();
        var (bytes, added) = await Task.Run(BuildWithComments);
        StandardSecurity? security;
        byte[] written;
        using (var plain = PdfSource.Open(bytes))
        {
            security = SecurityToWrite(plain);
            written = security == null ? bytes : await Task.Run(() => PdfRewriter.Encrypted(plain, security));
        }

        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, written);
        File.Move(temp, path, overwrite: true);
        var protectionSaved = _protection.Changed;
        (_security, _lockedBytes, _protection) = (security, security == null ? null : written, (false, null));

        // Later saves build on this version, and every field now exists in the file by its name.
        var source = PdfSource.Open(bytes);
        var read = FormReader.Read(source);
        var comments = CommentReader.Read(source);
        _outlineRead = Outline = OutlineReader.Read(source);
        OutlineChanged?.Invoke(this, EventArgs.Empty);
        ReadDocumentInfo(source);
        foreach (var old in _retired.Append(_source).Distinct())
        {
            old.Dispose();
        }

        _retired.Clear();
        _source = source;
        _read = read;
        _comments = comments;
        Pdfium.KeptWidgets = KeptWidgets(source, read);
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
        SnapshotFields();

        // The old protection is gone from the file, so the steps that changed it can't be undone.
        if (protectionSaved)
        {
            Undo.Clear();
            ProtectionChanged?.Invoke(this, EventArgs.Empty);
        }

        // Page changes undo by putting back the file as it was before them, which is gone now.
        if (_pagesChanged)
        {
            _pagesChanged = false;
            Undo.Clear();
        }

        // Saved text edits are part of the file now: the lines are read again from it, and the
        // steps that made them can't be undone any more.
        if (HasContentChanges)
        {
            await ForgetContentChangesAsync(bytes);
        }
    }

    /// <summary>The widgets of fields kept as they are (signed signatures, push buttons): their pages and boxes.</summary>
    private static List<(int Page, PdfRect Rect)> KeptWidgets(PdfSource source, FormReadResult read)
    {
        var kept = new HashSet<long>(Kept(read.Roots).SelectMany(n => n.Widgets).Select(w => w.ObjectNumber));
        var found = new List<(int, PdfRect)>();
        if (kept.Count == 0)
        {
            return found;
        }

        foreach (var page in source.Pages)
        {
            foreach (var annot in source.Get<UglyToad.PdfPig.Tokens.ArrayToken>(page.Dict, "Annots")?.Data ?? [])
            {
                if (annot is UglyToad.PdfPig.Tokens.IndirectReferenceToken r && kept.Contains(r.Data.ObjectNumber)
                    && source.Resolve(r) is UglyToad.PdfPig.Tokens.DictionaryToken widget
                    && source.Rect(source.Get<UglyToad.PdfPig.Tokens.ArrayToken>(widget, "Rect")) is { } box)
                {
                    found.Add((page.Index, box));
                }
            }
        }

        return found;

        static IEnumerable<SourceFieldNode> Kept(IEnumerable<SourceFieldNode> nodes) =>
            nodes.SelectMany(n => n.IsTerminal ? (n.Editable ? [] : [n]) : Kept(n.Children));
    }

    // Text boxes being typed: shown and listed, but not saved or undoable until kept.
    private readonly HashSet<Comment> _drafts = [];

    /// <summary>
    /// Puts a text box still being typed on the page and in the list, so its settings can be
    /// changed while it is typed, without an undo step: <see cref="KeepDraft"/> adds one step for
    /// it once it has text, <see cref="DropDraft"/> takes it off again.
    /// </summary>
    public void AddDraft(Comment comment)
    {
        _drafts.Add(comment);
        _restoring = true;
        try
        {
            Comments.Add(comment);
        }
        finally
        {
            _restoring = false;
        }
    }

    /// <summary>Keeps a draft: one undo step adds it, with everything set while it was typed.</summary>
    public void KeepDraft(Comment comment)
    {
        if (!_drafts.Remove(comment) || !Comments.Contains(comment))
        {
            return;
        }

        var at = Comments.IndexOf(comment);
        Undo.Push(new UndoStep("Add comment", () => Comments.Remove(comment), () => Comments.Insert(Math.Min(at, Comments.Count), comment)));
    }

    /// <summary>Takes a draft off the page, leaving no undo step.</summary>
    public void DropDraft(Comment comment)
    {
        if (!_drafts.Remove(comment))
        {
            return;
        }

        _restoring = true;
        try
        {
            Comments.Remove(comment);
        }
        finally
        {
            _restoring = false;
        }
    }

    public void Record(object target, string property, object? oldValue, object? newValue, Action<object?> apply)
    {
        if (_restoring || target is Comment draft && _drafts.Contains(draft))
        {
            return;
        }

        // Typing into one property of one field or comment merges into a single step.
        var merge = property is nameof(FormField.Name) or nameof(FormField.Value) or nameof(FormField.Tooltip) or nameof(FormField.DefaultValue) or nameof(Comment.Text) or nameof(Comment.Color)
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

        if (Undo.IsReplaying || _restoring)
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

        if (Undo.IsReplaying || _restoring)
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
            case NotifyCollectionChangedAction.Remove when e.OldItems!.OfType<Comment>().Any(_drafts.Remove):
                break; // A draft deleted while typed: it was never added.
            case NotifyCollectionChangedAction.Remove:
                var removed = e.OldItems!.OfType<Comment>().ToList();
                var from = e.OldStartingIndex;
                Undo.Push(new UndoStep("Delete comment",
                    () => { for (var i = 0; i < removed.Count; i++) Comments.Insert(Math.Min(from + i, Comments.Count), removed[i]); },
                    () => { foreach (var c in removed) Comments.Remove(c); }));
                break;
            case NotifyCollectionChangedAction.Move:
                var (was, now) = (e.OldStartingIndex, e.NewStartingIndex);
                Undo.Push(new UndoStep("Arrange", () => Comments.Move(now, was), () => Comments.Move(was, now)));
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var old in _retired.Append(_source).Distinct())
        {
            old.Dispose();
        }

        await Pdfium.DisposeAsync();
    }
}
