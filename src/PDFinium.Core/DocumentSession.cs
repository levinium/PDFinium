using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Core.Text;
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

    // Editing the page's own content --------------------------------------------------------

    private readonly Dictionary<int, Task<List<PageItem>>> _items = [];
    private readonly Dictionary<PageItem, ItemEdit> _edits = [];

    /// <summary>Items changed since the file was opened or saved, with how.</summary>
    public IReadOnlyDictionary<PageItem, ItemEdit> Edits => _edits;

    /// <summary>After the pages show changed content: the page pictures need drawing again.</summary>
    public event EventHandler? ContentChanged;

    /// <summary>Counts every content change; <see cref="ShownVersion"/> catches up once the pages show it.</summary>
    public int ContentVersion { get; private set; }

    public int ShownVersion { get; private set; }

    /// <summary>The page's text, pictures and graphics, as the file has them (edits don't change this list).</summary>
    public Task<List<PageItem>> PageItemsAsync(int page)
    {
        if (!_items.TryGetValue(page, out var task) || task.IsFaulted)
        {
            _items[page] = task = ReadItems(page);
        }

        return task;
    }

    private async Task<List<PageItem>> ReadItems(int page)
    {
        var g = Pages[page].Geometry;
        return PageItem.Read(page, await Pdfium.ReadPageObjectsAsync(page), g.Width, g.Height);
    }

    /// <summary>The page's lines of text.</summary>
    public async Task<List<TextLine>> TextLinesAsync(int page) => [.. (await PageItemsAsync(page)).OfType<TextLine>()];

    /// <summary>How an item has been changed (an empty edit when it hasn't).</summary>
    public ItemEdit EditOf(PageItem item) => _edits.TryGetValue(item, out var e) ? e : new ItemEdit();

    /// <summary>The words a line shows now.</summary>
    public string TextOf(TextLine line) => EditOf(line).Text ?? line.Text;

    /// <summary>Where an item is now: moved, stretched, or as wide as a line's new words.</summary>
    public PdfRect BoundsOf(PageItem item)
    {
        var edit = EditOf(item);
        if (item is not TextLine line)
        {
            return edit.Bounds ?? item.Bounds;
        }

        var box = line.Bounds;
        if (edit.Redraws)
        {
            var size = edit.Size ?? line.Size;
            var k = size / line.Size;
            var width = Math.Max(4, FontMetrics.Measure(edit.Family ?? line.Family, TextOf(line), size));
            box = new PdfRect(box.Left, line.Y - (line.Y - box.Bottom) * k, box.Left + width, line.Y + (box.Top - line.Y) * k);
        }

        if (edit.Bounds is { } moved)
        {
            var (dx, dy) = (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom);
            box = new PdfRect(box.Left + dx, box.Bottom + dy, box.Right + dx, box.Top + dy);
        }

        return box;
    }

    /// <summary>Changes an item as one undo step.</summary>
    public void Edit(PageItem item, Func<ItemEdit, ItemEdit> change, string description, object? mergeKey = null)
    {
        var before = EditOf(item);
        var after = change(before);
        if (item is TextLine line && after.Text == line.Text)
        {
            after = after with { Text = null }; // Its own words again: no new words to draw.
        }

        if (after == before)
        {
            return;
        }

        void Set(ItemEdit value)
        {
            if (value.IsEmpty)
            {
                _edits.Remove(item);
            }
            else
            {
                _edits[item] = value;
            }

            _ = ShowContentAsync();
        }

        Set(after);
        Undo.Push(new UndoStep(description, () => Set(before), () => Set(after), mergeKey));
    }

    /// <summary>The standard font a line is drawn in once its words or font change.</summary>
    public static string StandardFont(TextLine line, ItemEdit edit) =>
        (line with { Family = edit.Family ?? line.Family, Bold = edit.Bold ?? line.Bold, Italic = edit.Italic ?? line.Italic }).StandardFont;

    /// <summary>Gives a line new words (its own words again take the edit away).</summary>
    public void EditText(TextLine line, string text) =>
        Edit(line, e => e with { Text = text.ReplaceLineEndings(" ").TrimEnd() }, "Edit text");

    public void MoveItem(PageItem item, PdfRect bounds) =>
        Edit(item, e => e with { Bounds = bounds }, item.CanResize && Math.Abs(bounds.Width - BoundsOf(item).Width) > 0.01 ? "Resize" : "Move");

    public void DeleteItem(PageItem item) => Edit(item, e => e with { Deleted = true }, "Delete");

    /// <summary>The edits as PDFium makes them.</summary>
    private IReadOnlyList<PageObjectEdit> ObjectEdits() => [.. _edits.Select(pair => ObjectEdit(pair.Key, pair.Value))];

    private PageObjectEdit ObjectEdit(PageItem item, ItemEdit edit)
    {
        var result = new PageObjectEdit(item.PageIndex, item.Objects) { Remove = edit.Deleted };
        if (edit.Deleted)
        {
            return result;
        }

        if (item is TextLine line)
        {
            var (dx, dy) = edit.Bounds is { } moved ? (moved.Left - line.Bounds.Left, moved.Bottom - line.Bounds.Bottom) : (0, 0);
            return edit.Redraws
                ? result with { Text = new NewText(TextOf(line), StandardFont(line, edit), edit.Size ?? line.Size, line.X + dx, line.Y + dy, edit.Color ?? line.Color) }
                : result with { Transform = ObjectMatrix.Translate(dx, dy), Fill = edit.Color };
        }

        var to = edit.Bounds ?? item.Bounds;
        if (edit.Picture is { } picture)
        {
            return result with { Picture = NewPicture(picture, to) };
        }

        return result with
        {
            Transform = Placement(item.Bounds, to, edit.Turns, edit.FlipX, edit.FlipY),
            Fill = item is PageGraphic { Fill: not null } ? edit.Color : null,
            Stroke = item is PageGraphic { Stroke: not null } ? edit.Stroke : null,
            StrokeWidth = item is PageGraphic { Stroke: not null } ? edit.StrokeWidth : null,
        };
    }

    /// <summary>
    /// Takes what is drawn in <paramref name="from"/> to <paramref name="to"/>: mirrored and
    /// turned about its middle, then stretched to fit.
    /// </summary>
    public static ObjectMatrix Placement(PdfRect from, PdfRect to, int turns, bool flipX, bool flipY)
    {
        if (turns % 4 == 0 && !flipX && !flipY)
        {
            return ObjectMatrix.Fit(from, to);
        }

        var (w, h) = turns % 2 == 0 ? (from.Width, from.Height) : (from.Height, from.Width);
        return ObjectMatrix.Translate(-(from.Left + from.Right) / 2, -(from.Bottom + from.Top) / 2)
            .Then(ObjectMatrix.Scale(flipX ? -1 : 1, flipY ? -1 : 1))
            .Then(ObjectMatrix.Turn(turns))
            .Then(ObjectMatrix.Scale(w > 0.01 ? to.Width / w : 1, h > 0.01 ? to.Height / h : 1))
            .Then(ObjectMatrix.Translate((to.Left + to.Right) / 2, (to.Bottom + to.Top) / 2));
    }

    private static NewPicture NewPicture(Annotations.ImageData image, PdfRect at)
    {
        if (image.Jpeg != null)
        {
            return new NewPicture(image.Width, image.Height, image.Jpeg, null, at);
        }

        var rgba = image.Rgba!;
        var bgra = new byte[rgba.Length];
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (rgba[i + 2], rgba[i + 1], rgba[i], rgba[i + 3]);
        }

        return new NewPicture(image.Width, image.Height, null, bgra, at);
    }

    /// <summary>Turns a picture or graphic a quarter turn (anticlockwise for positive), keeping its middle.</summary>
    public void Turn(PageItem item, int turns)
    {
        var b = BoundsOf(item);
        var (cx, cy) = ((b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2);
        var turned = turns % 2 == 0 ? b : new PdfRect(cx - b.Height / 2, cy - b.Width / 2, cx + b.Height / 2, cy + b.Width / 2);
        Edit(item, e => e with { Turns = ((e.Turns + turns) % 4 + 4) % 4, Bounds = turned }, "Rotate");
    }

    /// <summary>Puts a different picture in a picture's place, as large as fits with its own proportions.</summary>
    public void ReplacePicture(PagePicture item, Annotations.ImageData image)
    {
        var b = BoundsOf(item);
        var k = Math.Min(b.Width / image.Width, b.Height / image.Height);
        var (w, h) = (image.Width * k, image.Height * k);
        var (cx, cy) = ((b.Left + b.Right) / 2, (b.Bottom + b.Top) / 2);
        Edit(item, e => e with { Picture = image, Turns = 0, FlipX = false, FlipY = false, Bounds = new PdfRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2) }, "Replace picture");
    }

    /// <summary>Redraws the pages from the file with the edits made.</summary>
    private async Task ShowContentAsync()
    {
        var version = ++ContentVersion;
        await Pdfium.ReloadAsync(_source.Bytes, ObjectEdits());
        if (version == ContentVersion)
        {
            ShownVersion = version;
            ContentChanged?.Invoke(this, EventArgs.Empty);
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
        var source = _edits.Count == 0
            ? _source
            : PdfSource.Open(PdfiumDocument.SaveWithEditsAsync(_source.Bytes, ObjectEdits()).GetAwaiter().GetResult());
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
        if (_edits.Count > 0)
        {
            _edits.Clear();
            _items.Clear();
            Undo.Clear();
            await Pdfium.ReloadAsync(bytes, []);
            ShownVersion = ++ContentVersion;
            ContentChanged?.Invoke(this, EventArgs.Empty);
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
