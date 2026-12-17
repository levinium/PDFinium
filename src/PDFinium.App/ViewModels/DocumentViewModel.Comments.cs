using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>What the panel on the right shows.</summary>
public enum SidePanel
{
    Properties,
    Comments,
}

/// <summary>A note and its replies, as one card in the Comments panel.</summary>
public sealed partial class CommentThread : ObservableObject
{
    private readonly DocumentViewModel _owner;

    public CommentThread(DocumentViewModel owner, Comment note, IEnumerable<Comment> replies)
    {
        _owner = owner;
        Note = note;
        Replies = [.. replies];
    }

    public Comment Note { get; }

    public ObservableCollection<Comment> Replies { get; }

    public string PageLabel => $"Page {Note.PageIndex + 1}";

    /// <summary>"Highlight", "Underline" or "Strikethrough" for marked-up text; empty for a note.</summary>
    public string KindLabel => Note.Kind switch
    {
        CommentKind.Highlight => "Highlight",
        CommentKind.Underline => "Underline",
        CommentKind.StrikeOut => "Strikethrough",
        CommentKind.TextBox => "Text on the Page",
        CommentKind.Rectangle => "Rectangle",
        CommentKind.Ellipse => "Ellipse",
        CommentKind.Line => "Line",
        CommentKind.Arrow => "Arrow",
        CommentKind.Whiteout => "Whiteout",
        CommentKind.Image => Note.IsSignature ? "Signature" : "Picture",
        CommentKind.Ink => "Drawing",
        _ => "",
    };

    public bool IsMarkup => Note.IsMarkup;

    public string Placeholder => Note.IsMarkup || Note.IsShape || Note.IsImage ? "Add a comment (optional)" : Note.IsTextBox ? "Type the text" : "Write a comment";

    public bool IsTextBox => Note.IsTextBox;

    /// <summary>A shape with an outline to style (not whiteout, which is always white).</summary>
    public bool IsStyledShape => Note.IsShape && Note.Kind != CommentKind.Whiteout;

    /// <summary>Shows the size or thickness and the colours.</summary>
    public bool HasStyle => IsTextBox || IsStyledShape;

    /// <summary>A label above the text for things that aren't notes on their own.</summary>
    public bool ShowsKind => IsTextBox || Note.IsShape || Note.IsImage;

    /// <summary>Outline thicknesses offered for a shape.</summary>
    public static IReadOnlyList<double> LineWidths { get; } = [0.5, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24];

    /// <summary>Sizes offered for a text box.</summary>
    public static IReadOnlyList<double> FontSizes { get; } = [8, 9, 10, 11, 12, 14, 16, 18, 24, 32, 48];

    /// <summary>The full colour picker's colour for a text box or shape.</summary>
    public Avalonia.Media.Color PickedColor
    {
        get => PageItemSettings.ToColor(Note.Color);
        set
        {
            if (PageItemSettings.ToRgb(value) != Note.Color)
            {
                SetColor(PageItemSettings.ToRgb(value).ToString("X6"));
            }
        }
    }

    /// <summary>Sets a text box's colour from a hex RRGGBB string.</summary>
    [RelayCommand]
    private void SetColor(string rgb)
    {
        Note.Color = Convert.ToUInt32(rgb, 16);
        OnPropertyChanged(nameof(PickedColor));
        if (Note.IsTextBox)
        {
            _owner.TextBoxColor = Note.Color;
        }
        else
        {
            _owner.ShapeColor = Note.Color;
        }
    }

    public bool IsSelected => ReferenceEquals(_owner.SelectedComment, Note);

    [ObservableProperty]
    public partial string ReplyDraft { get; set; } = "";

    internal void RefreshSelection()
    {
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(ShowsOrder));
        OnPropertyChanged(nameof(ShowsBoxSize));
    }

    // ---- A picked text box's size: its width and its height each fit the words or are set, as page text's do.

    public bool ShowsBoxSize => IsSelected && Note.IsTextBox;

    public bool FitWidth
    {
        get => DocumentSession.FitsWidth(Note.Sizing);
        set
        {
            if (value != FitWidth)
            {
                // Set: as wide as the words are now, so nothing moves until it is changed.
                var bounds = TextBoxLayout.Bounds(Note);
                Resize(value ? Note.Rect : FittedRect() with { Right = bounds.Right + 0.5 }, DocumentSession.SizingFor(value, FitHeight), Note.VAlign, value ? "Fit width to words" : "Set width");
            }
        }
    }

    public bool FitHeight
    {
        get => DocumentSession.FitsHeight(Note.Sizing);
        set
        {
            if (value != FitHeight)
            {
                // Fit: the box closes around the words where they sit. Set: as tall as it is now.
                Resize(value ? TextBoxLayout.WordsBox(Note) : TextBoxLayout.Bounds(Note), DocumentSession.SizingFor(FitWidth, value), Note.VAlign, value ? "Fit height to words" : "Set height");
            }
        }
    }

    public double BoxWidth
    {
        get => Math.Round(TextBoxLayout.Bounds(Note).Width, 1);
        set
        {
            if (Math.Abs(value - BoxWidth) > 0.05)
            {
                var r = FittedRect();
                Resize(r with { Right = r.Left + Math.Max(24, value) }, DocumentSession.SizingFor(false, FitHeight), Note.VAlign, "Set width");
            }
        }
    }

    public double BoxHeight
    {
        get => Math.Round(TextBoxLayout.Bounds(Note).Height, 1);
        set
        {
            if (Math.Abs(value - BoxHeight) > 0.05)
            {
                var r = TextBoxLayout.Bounds(Note);
                Resize(r with { Bottom = r.Top - Math.Max(4, value) }, DocumentSession.SizingFor(FitWidth, false), Note.VAlign, "Set height");
            }
        }
    }

    public bool IsVAlignTop => Note.VAlign == TextVAlign.Top;

    public bool IsVAlignMiddle => Note.VAlign == TextVAlign.Middle;

    public bool IsVAlignBottom => Note.VAlign == TextVAlign.Bottom;

    /// <summary>Where the words sit: a box as tall as its words stays where it is, and grows away from that edge as lines are added.</summary>
    [RelayCommand]
    private void SetVAlign(string align)
    {
        var to = Enum.Parse<TextVAlign>(align);
        if (to != Note.VAlign)
        {
            Resize(FitHeight ? TextBoxLayout.Bounds(Note) : Note.Rect, Note.Sizing, to, "Vertical alignment");
        }

        OnPropertyChanged(nameof(IsVAlignTop));
        OnPropertyChanged(nameof(IsVAlignMiddle));
        OnPropertyChanged(nameof(IsVAlignBottom));
    }

    /// <summary>Where the box is, its height kept as stored: a height that fits the words stays anchored where it is.</summary>
    private PdfRect FittedRect() => FitHeight ? TextBoxLayout.Bounds(Note) : Note.Rect with { Right = TextBoxLayout.Bounds(Note).Right };

    private void Resize(PdfRect rect, TextSizing sizing, TextVAlign align, string what)
    {
        using (_owner.Session.Undo.Group(what))
        {
            Note.Rect = rect;
            Note.Sizing = sizing;
            Note.VAlign = align;
        }
    }

    /// <summary>The box changed, here or on the page: the panel shows it.</summary>
    internal void RefreshBox()
    {
        foreach (var name in (string[])[nameof(FitWidth), nameof(FitHeight), nameof(BoxWidth), nameof(BoxHeight), nameof(IsVAlignTop), nameof(IsVAlignMiddle), nameof(IsVAlignBottom)])
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>A picked picture, shape or text box: it can go in front of or behind the others.</summary>
    public bool ShowsOrder => IsSelected && PDFinium.Core.DocumentSession.IsLayered(Note);

    /// <summary>The comments' order changed: which ways it can still go.</summary>
    internal void RefreshOrder()
    {
        BringForwardCommand.NotifyCanExecuteChanged();
        BringToFrontCommand.NotifyCanExecuteChanged();
        SendBackwardCommand.NotifyCanExecuteChanged();
        SendToBackCommand.NotifyCanExecuteChanged();
    }

    private bool Can(PDFinium.Core.Text.Arrange step) => _owner.Session.CanArrange(Note, step);

    [RelayCommand(CanExecute = nameof(CanBringForward))]
    private void BringForward() => _owner.Session.ArrangeComment(Note, PDFinium.Core.Text.Arrange.Forward);

    private bool CanBringForward() => Can(PDFinium.Core.Text.Arrange.Forward);

    [RelayCommand(CanExecute = nameof(CanBringToFront))]
    private void BringToFront() => _owner.Session.ArrangeComment(Note, PDFinium.Core.Text.Arrange.Front);

    private bool CanBringToFront() => Can(PDFinium.Core.Text.Arrange.Front);

    [RelayCommand(CanExecute = nameof(CanSendBackward))]
    private void SendBackward() => _owner.Session.ArrangeComment(Note, PDFinium.Core.Text.Arrange.Backward);

    private bool CanSendBackward() => Can(PDFinium.Core.Text.Arrange.Backward);

    [RelayCommand(CanExecute = nameof(CanSendToBack))]
    private void SendToBack() => _owner.Session.ArrangeComment(Note, PDFinium.Core.Text.Arrange.Back);

    private bool CanSendToBack() => Can(PDFinium.Core.Text.Arrange.Back);

    [RelayCommand]
    private void Select() => _owner.SelectComment(Note, scroll: true);

    [RelayCommand]
    private void ToggleResolved() => Note.Resolved = !Note.Resolved;

    [RelayCommand]
    private void Delete() => _owner.DeleteComment(Note);

    [RelayCommand]
    private void PostReply()
    {
        if (ReplyDraft.Trim().Length == 0)
        {
            return;
        }

        // Cleared first: posting rebuilds this card, which carries the draft over.
        var text = ReplyDraft.Trim();
        ReplyDraft = "";
        _owner.Reply(Note, text);
    }

    [RelayCommand]
    private void DeleteReply(Comment reply) => _owner.DeleteComment(reply);
}

public sealed partial class DocumentViewModel
{
    /// <summary>The size of a note's icon on the page, in points (as Acrobat makes them).</summary>
    public const double NoteSize = 20;

    /// <summary>Who new comments are from; set by the window from the app's settings.</summary>
    public Func<string> AuthorSource { get; set; } = () => Environment.UserName;

    /// <summary>The notes in page order, each with its replies, for the Comments panel.</summary>
    public ObservableCollection<CommentThread> Threads { get; } = [];

    /// <summary>Notes not yet resolved.</summary>
    public int OpenCommentCount => Session.Comments.Count(c => !c.IsReply && !c.Resolved && !c.IsLink && c.MarkOf == null);

    public string CommentsHeader => OpenCommentCount > 0 ? $"Comments ({OpenCommentCount})" : "Comments";

    public bool HasComments => Threads.Count > 0;

    /// <summary>The note selected on the page or in the panel; selecting one clears the field selection.</summary>
    [ObservableProperty]
    public partial Comment? SelectedComment { get; set; }

    [ObservableProperty]
    public partial SidePanel SidePanel { get; set; } = SidePanel.Properties;

    public bool ShowingComments => SidePanel == SidePanel.Comments;

    /// <summary>Asks the Comments panel to put the cursor in a note's text (a note was just added).</summary>
    public event Action<Comment>? EditCommentRequested;

    private readonly Dictionary<int, Task<PageContent>> _pageText = [];

    /// <summary>The page pictures are out of date (the page's own text was edited): draw them again.</summary>
    public event EventHandler? PagePicturesChanged;

    /// <summary>A page's text, pictures and graphics if they have been read already; otherwise starts reading them.</summary>
    public List<PDFinium.Core.Text.PageItem>? ItemsIfReady(int page)
    {
        var task = Session.PageItemsAsync(page);
        if (!task.IsCompleted)
        {
            // Draw again once they are there, so the outlines appear without moving the mouse.
            task.ContinueWith(_ => PagePicturesChanged?.Invoke(this, EventArgs.Empty), TaskScheduler.FromCurrentSynchronizationContext());
        }

        return task.IsCompletedSuccessfully ? [.. task.Result, .. Session.AddedOn(page)] : null;
    }

    private void OnTextChanged(object? sender, EventArgs e)
    {
        _pageText.Clear(); // Highlighting and Find read the words as they are now.
        PagePicturesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A page's characters, read once and kept (for picking text to mark up).</summary>
    public Task<PageContent> PageTextAsync(int page)
    {
        if (!_pageText.TryGetValue(page, out var task) || task.IsFaulted || task.IsCanceled)
        {
            _pageText[page] = task = Session.Pdfium.ReadPageContentAsync(page);
        }

        return task;
    }

    /// <summary>The page's characters if they have been read already; otherwise starts reading them.</summary>
    public PageContent? PageTextIfReady(int page)
    {
        var task = PageTextAsync(page);
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>Marks up the given lines of text on a page.</summary>
    public Comment AddMarkup(CommentKind kind, int pageIndex, IReadOnlyList<PdfRect> lines, string quote)
    {
        var markup = new Comment
        {
            Kind = kind,
            Quads = lines,
            PageIndex = pageIndex,
            Rect = new PdfRect(lines.Min(q => q.Left), lines.Min(q => q.Bottom), lines.Max(q => q.Right), lines.Max(q => q.Top)),
            Color = Comment.DefaultColorFor(kind),
            Author = AuthorSource(),
            Quote = quote,
        };
        Session.Comments.Add(markup);
        SelectComment(markup);
        return markup;
    }

    /// <summary>Marked-up text read from the file shows its words in the panel once the page's text is read.</summary>
    private async void FillQuotes()
    {
        foreach (var group in Session.Comments.Where(c => c.IsMarkup && c.Quote.Length == 0).GroupBy(c => c.PageIndex).ToList())
        {
            try
            {
                var content = await PageTextAsync(group.Key);
                foreach (var c in group)
                {
                    c.Quote = TextSelection.TextIn(content.Chars, c.Quads);
                }
            }
            catch (Exception e) when (e is PdfiumException or ObjectDisposedException)
            {
                // A page that can't be read keeps its markup without the words.
            }
        }
    }

    private void InitComments()
    {
        FillQuotes();
        Session.ContentChanged += OnTextChanged;
        Session.Undo.Changed += OnContentEdited;
        Session.Comments.CollectionChanged += OnCommentsChanged;
        foreach (var c in Session.Comments)
        {
            c.PropertyChanged += OnCommentPropertyChanged;
            KeepPlace(c);
        }

        Selected.CollectionChanged += (_, _) =>
        {
            if (Selected.Count > 0)
            {
                SelectedComment = null;
                SidePanel = SidePanel.Properties;
            }
        };
        RebuildThreads();
    }

    partial void OnSelectedCommentChanged(Comment? value)
    {
        if (value != null)
        {
            Selected.Clear();
            SidePanel = SidePanel.Comments;
        }

        foreach (var t in Threads)
        {
            t.RefreshSelection();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSidePanelChanged(SidePanel value) => OnPropertyChanged(nameof(ShowingComments));

    [RelayCommand]
    private void ShowPanel(SidePanel panel) => SidePanel = panel;

    public void SelectComment(Comment? comment, bool scroll = false)
    {
        SelectedComment = comment;
        if (comment != null)
        {
            PickedText = null;
        }

        if (scroll && comment != null)
        {
            var top = comment.InReplyTo ?? comment;
            ScrollRequested?.Invoke(top.PageIndex, top.Rect);
        }
    }

    /// <summary>The size and colour the next text box gets: whatever was used last.</summary>
    public double TextBoxSize { get; set; } = TextBoxLayout.DefaultSize;

    public uint TextBoxColor { get; set; }

    /// <summary>
    /// A text box to type into at a point, not yet on the page: <see cref="AddTextBox"/> adds it
    /// once it has text. It is as wide and as tall as its words, as clicked page text is.
    /// </summary>
    public Comment NewTextBox(int pageIndex, double left, double top, double pageRight, TextSizing sizing = TextSizing.AutoWidth)
    {
        var width = Math.Max(24, Math.Min(TextBoxLayout.DefaultWidth, pageRight - left));
        var height = 2 * TextBoxLayout.Inset + TextBoxSize * TextBoxLayout.LineSpacing;
        return new Comment
        {
            Kind = CommentKind.TextBox,
            Sizing = sizing,
            PageIndex = pageIndex,
            Rect = new PdfRect(left, top - height, left + width, top),
            FontSize = TextBoxSize,
            Color = TextBoxColor,
            Author = AuthorSource(),
        };
    }

    /// <summary>A new text box as it is typed: on the page and picked, so its settings show, but not added until <see cref="KeepTextBox"/>.</summary>
    public void AddTextBoxDraft(Comment box)
    {
        Session.AddDraft(box);
        SelectComment(box);
    }

    /// <summary>Adds a typed text box, as one undo step; the next one gets its size.</summary>
    public void KeepTextBox(Comment box)
    {
        TextBoxSize = box.FontSize;
        TextBoxColor = box.Color;
        Session.KeepDraft(box);
    }

    /// <summary>The colour and thickness the next shape gets: whatever was used last.</summary>
    public uint ShapeColor { get; set; } = Comment.DefaultColorFor(CommentKind.Rectangle);

    public double ShapeWidth { get; set; } = 2;

    /// <summary>
    /// Draws a shape: a box for rectangles, ellipses and whiteout (any two corners), or a line
    /// from (Left, Bottom) to (Right, Top) for lines and arrows.
    /// </summary>
    public Comment AddShape(CommentKind kind, int pageIndex, PdfRect drawn)
    {
        var line = kind is CommentKind.Line or CommentKind.Arrow;
        var whiteout = kind == CommentKind.Whiteout;
        var width = whiteout ? 0 : ShapeWidth;
        var shape = new Comment
        {
            Kind = kind,
            PageIndex = pageIndex,
            LineWidth = width,
            Ends = line ? drawn : default,
            Rect = line
                ? Comment.LineBounds(drawn, width, kind == CommentKind.Arrow)
                : new PdfRect(Math.Min(drawn.Left, drawn.Right), Math.Min(drawn.Bottom, drawn.Top), Math.Max(drawn.Left, drawn.Right), Math.Max(drawn.Bottom, drawn.Top)),
            Color = whiteout ? 0xFFFFFF : ShapeColor,
            Author = AuthorSource(),
        };
        Session.Comments.Add(shape);
        SelectComment(shape);
        return shape;
    }

    /// <summary>
    /// A freehand stroke with the pen in <see cref="InkSettings"/>: an ink comment with the Draw
    /// tool on the Comment tab, or drawn into the page itself with the one on the Home tab. The
    /// tool stays on for the next stroke.
    /// </summary>
    public void AddInk(int pageIndex, IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0)
        {
            return;
        }

        var pen = InkSettings.Current;
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes = [points];
        if (Tool == EditorTool.PageInk)
        {
            Session.AddInk(pageIndex, strokes, pen.Color, pen.Width, pen.Opacity);
            return;
        }

        var frame = Ink.Bounds(strokes, pen.Width);
        Session.Comments.Add(new Comment
        {
            Kind = CommentKind.Ink,
            PageIndex = pageIndex,
            InkStrokes = strokes,
            InkFrame = frame,
            Rect = frame,
            LineWidth = pen.Width,
            Color = pen.Color,
            Opacity = pen.Opacity,
            Author = AuthorSource(),
        });
    }

    /// <summary>
    /// Puts a picture in the middle of the current page, at its own size (96 pixels an inch) or
    /// smaller to fit within 60% of the page, and selects it.
    /// </summary>
    public Comment AddImage(ImageData image)
    {
        var page = Math.Clamp(CurrentPage - 1, 0, Session.Pages.Count - 1);
        var crop = Session.Pages[page].Geometry.CropBox;
        var (pageW, pageH) = (crop.Right - crop.Left, crop.Top - crop.Bottom);
        return PlaceImage(image, page, crop, pageW * 0.6, pageH * 0.6);
    }

    /// <summary>
    /// Signs: into <paramref name="field"/> when signing a signature field (the signature becomes
    /// part of the field and moves with it), otherwise as a picture in the middle of the current
    /// page at about signing size, returned.
    /// </summary>
    public Comment? AddSignature(ImageData image, PDFinium.Core.Forms.FormField? field = null)
    {
        if (field != null)
        {
            using (Session.Undo.Group("Sign"))
            {
                field.SignatureImage = image;
            }

            return null;
        }

        var page = Math.Clamp(CurrentPage - 1, 0, Session.Pages.Count - 1);
        return PlaceImage(image, page, Session.Pages[page].Geometry.CropBox, 180, 54, grow: true, signature: true);
    }

    /// <summary>A picture centred in <paramref name="area"/>, at 96 pixels an inch, fitted within the largest size given.</summary>
    private Comment PlaceImage(ImageData image, int page, PdfRect area, double maxW, double maxH, bool grow = false, bool signature = false)
    {
        var (w, h) = (image.Width * 0.75, image.Height * 0.75);
        var fit = Math.Min(maxW / w, maxH / h);
        fit = grow ? fit : Math.Min(1, fit);
        (w, h) = (w * fit, h * fit);
        var (cx, cy) = ((area.Left + area.Right) / 2, (area.Bottom + area.Top) / 2);
        var picture = new Comment
        {
            Kind = CommentKind.Image,
            IsSignature = signature,
            Image = image,
            PageIndex = page,
            Rect = new PdfRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2),
            Color = 0,
            Author = AuthorSource(),
        };
        Tool = EditorTool.Select;
        Session.Comments.Add(picture);
        SelectComment(picture);
        return picture;
    }

    public Comment AddComment(int pageIndex, double x, double y)
    {
        var note = new Comment
        {
            PageIndex = pageIndex,
            Rect = new PdfRect(x, y - NoteSize, x + NoteSize, y),
            Author = AuthorSource(),
        };
        Session.Comments.Add(note);
        SelectComment(note);
        EditCommentRequested?.Invoke(note);
        return note;
    }

    public void RequestEditComment(Comment comment) => EditCommentRequested?.Invoke(comment);

    public Comment Reply(Comment note, string text)
    {
        var reply = new Comment { InReplyTo = note, PageIndex = note.PageIndex, Rect = note.Rect, Author = AuthorSource(), Text = text };
        var last = Session.Comments.Select((c, i) => (c, i)).Where(x => ReferenceEquals(x.c, note) || ReferenceEquals(x.c.InReplyTo, note)).Max(x => x.i);
        Session.Comments.Insert(last + 1, reply);
        return reply;
    }

    /// <summary>Deletes a reply, or a note with all its replies, as one step.</summary>
    public void DeleteComment(Comment comment)
    {
        using (Session.Undo.Group("Delete comment"))
        {
            foreach (var reply in Session.Comments.Where(c => ReferenceEquals(c.InReplyTo, comment)).ToList())
            {
                Session.Comments.Remove(reply);
            }

            if (comment.IsLink && UnderlineOf(comment) is { } mark)
            {
                Session.Comments.Remove(mark);
            }

            foreach (var link in LinksOn(comment, comment.Rect))
            {
                RemoveLink(link);
            }

            Session.Comments.Remove(comment);
        }
    }

    private void OnCommentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var c in e.OldItems?.OfType<Comment>() ?? [])
        {
            c.PropertyChanged -= OnCommentPropertyChanged;
            _objectPlaces.Remove(c);
        }

        foreach (var c in e.NewItems?.OfType<Comment>() ?? [])
        {
            c.PropertyChanged += OnCommentPropertyChanged;
            KeepPlace(c);
        }

        if (SelectedComment != null && !Session.Comments.Contains(SelectedComment))
        {
            SelectedComment = null;
        }

        RebuildThreads();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnCommentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Comment.Rect) && sender is Comment moved)
        {
            CarryLinks(moved);
        }

        if (e.PropertyName == nameof(Comment.Resolved))
        {
            OnPropertyChanged(nameof(OpenCommentCount));
            OnPropertyChanged(nameof(CommentsHeader));
        }

        if (e.PropertyName == nameof(Comment.LineWidth) && sender is Comment { IsShape: true, Kind: not CommentKind.Whiteout } shape)
        {
            ShapeWidth = shape.LineWidth;
        }

        if (sender is Comment { IsTextBox: true } box && e.PropertyName is nameof(Comment.Rect) or nameof(Comment.Sizing) or nameof(Comment.VAlign)
            or nameof(Comment.Text) or nameof(Comment.FontSize))
        {
            Threads.FirstOrDefault(t => ReferenceEquals(t.Note, box))?.RefreshBox();
        }

        // Anything drawn on the page: the canvas redraws.
        if (e.PropertyName is nameof(Comment.Rect) or nameof(Comment.Resolved) or nameof(Comment.Color) or nameof(Comment.LineWidth)
            or nameof(Comment.Ends) or nameof(Comment.FontSize) or nameof(Comment.Text) or nameof(Comment.Sizing) or nameof(Comment.VAlign))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RebuildThreads()
    {
        var replies = Session.Comments.Where(c => c.InReplyTo != null).ToLookup(c => c.InReplyTo!);
        var notes = Session.Comments.Where(c => !c.IsReply && !c.IsLink && c.MarkOf == null)
            .OrderBy(c => c.PageIndex)
            .ThenByDescending(c => Math.Round(c.Rect.Top / 4)) // Same line: left to right.
            .ThenBy(c => c.Rect.Left);

        var existing = Threads.ToDictionary(t => t.Note);
        Threads.Clear();
        foreach (var note in notes)
        {
            // Keep each card (and a reply being typed) when only another note changed.
            if (existing.TryGetValue(note, out var thread) && thread.Replies.SequenceEqual(replies[note]))
            {
                thread.RefreshOrder();
                Threads.Add(thread);
            }
            else
            {
                Threads.Add(new CommentThread(this, note, replies[note]) { ReplyDraft = thread?.ReplyDraft ?? "" });
            }
        }

        OnPropertyChanged(nameof(HasComments));
        OnPropertyChanged(nameof(OpenCommentCount));
        OnPropertyChanged(nameof(CommentsHeader));
    }
}
