using System.ComponentModel;
using System.Runtime.CompilerServices;
using PDFinium.Core.Forms;
using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core.Annotations;

/// <summary>What a comment is on the page: a note icon, or marked-up text.</summary>
public enum CommentKind
{
    Note,
    Highlight,
    Underline,
    StrikeOut,

    /// <summary>Typed text placed on the page (a FreeText annotation, Acrobat's "Add Text").</summary>
    TextBox,

    /// <summary>Drawn shapes: Square, Circle and Line annotations.</summary>
    Rectangle,
    Ellipse,
    Line,
    Arrow,

    /// <summary>A white box over the page (a Square annotation filled white, marked /Subj (Whiteout)).</summary>
    Whiteout,

    /// <summary>A picture (a Stamp annotation marked /Subj (Image) whose appearance is the image).</summary>
    Image,

    /// <summary>An area of the page that goes somewhere when clicked (a Link annotation): a page or a web address.</summary>
    Link,

    /// <summary>Freehand strokes drawn with a pen, pencil or highlighter (an Ink annotation).</summary>
    Ink,
}

/// <summary>Where a link goes: a page (and the height on it to show at the top), or a web address.</summary>
public sealed record LinkTarget(int Page, double? Top, string? Uri)
{
    public static LinkTarget ToPage(int page, double? top = null) => new(page, top, null);

    public static LinkTarget ToWeb(string uri) => new(-1, null, uri);

    /// <summary>For a person: "Page 3", the web address, or "No page".</summary>
    public string Text => Uri ?? (Page >= 0 ? $"Page {Page + 1}" : "No page");

    /// <summary>Web, email and phone addresses only: a file may name a program or a script, which is never opened.</summary>
    public static bool IsSafeUri(string? uri) =>
        System.Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" or "tel";
}

/// <summary>
/// A comment: a sticky note on a page (a PDF Text annotation), or a reply to one. Replies have
/// <see cref="InReplyTo"/> set and sit at their note's place; only notes are drawn on the page.
/// Acrobat, Edge, Chrome and Preview read and show the same annotations.
/// </summary>
public sealed class Comment : INotifyPropertyChanged
{
    /// <summary>The yellow Acrobat and most viewers give a new note.</summary>
    public const uint DefaultColor = 0xFFD100;

    private int _pageIndex;
    private PdfRect _rect;
    private string _text = "";
    private string _author = "";
    private DateTimeOffset _modified = DateTimeOffset.Now;
    private uint _color = DefaultColor;
    private bool _resolved;

    /// <summary>Set by the document; null while the comment is being built or loaded.</summary>
    public IChangeRecorder? Recorder { get; set; }

    /// <summary>The annotation's object number in the file; null for a comment added here.</summary>
    public long? ObjectNumber { get; set; }

    /// <summary>What the file holds for this comment, to tell whether saving must rewrite it.</summary>
    internal CommentValues? Saved { get; set; }

    /// <summary>The note this replies to; null for a note.</summary>
    public Comment? InReplyTo { get; init; }

    public bool IsReply => InReplyTo != null;

    public CommentKind Kind { get; init; } = CommentKind.Note;

    /// <summary>Highlight, underline or strike-through: marks on text already on the page.</summary>
    public bool IsMarkup => Kind is CommentKind.Highlight or CommentKind.Underline or CommentKind.StrikeOut;

    public bool IsTextBox => Kind == CommentKind.TextBox;

    /// <summary>Rectangle, ellipse, line, arrow, whiteout or freehand ink.</summary>
    public bool IsShape => Kind is CommentKind.Rectangle or CommentKind.Ellipse or CommentKind.Line or CommentKind.Arrow or CommentKind.Whiteout or CommentKind.Ink;

    public bool IsInk => Kind == CommentKind.Ink;

    /// <summary>Ink: the strokes as drawn, each a list of points, in <see cref="InkFrame"/>. They never change.</summary>
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> InkStrokes { get; init; } = [];

    /// <summary>Ink: the box the strokes were drawn in. Moving or resizing changes <see cref="Rect"/>, and the strokes follow.</summary>
    public PdfRect InkFrame { get; init; }

    /// <summary>Ink: the strokes where the comment is now.</summary>
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> InkPaths() => Ink.Map(InkStrokes, InkFrame, Rect);

    private double _opacity = 1;

    /// <summary>How solid ink is drawn, from 0.05 to 1 (a highlighter is see-through).</summary>
    public double Opacity { get => _opacity; set => Set(ref _opacity, Math.Clamp(value, 0.05, 1)); }

    public bool IsImage => Kind == CommentKind.Image;

    /// <summary>A picture that is someone's signature (saved as /Subj (Signature)).</summary>
    public bool IsSignature { get; init; }

    public bool IsLink => Kind == CommentKind.Link;

    private LinkTarget? _link;

    /// <summary>Where a link goes.</summary>
    public LinkTarget? Link { get => _link; set => Set(ref _link, value); }

    /// <summary>The picture of an image comment. It never changes; moving or resizing changes <see cref="Rect"/>.</summary>
    public ImageData? Image { get; init; }

    /// <summary>A line or arrow: placed by its two ends, not a box.</summary>
    public bool IsLine => Kind is CommentKind.Line or CommentKind.Arrow;

    private double _lineWidth = 2;

    /// <summary>A shape's outline thickness in points.</summary>
    public double LineWidth { get => _lineWidth; set => Set(ref _lineWidth, Math.Clamp(value, 0, 24)); }

    private PdfRect _ends;

    /// <summary>A line's ends: from (Left, Bottom) to (Right, Top), in order, not sorted. <see cref="Rect"/> bounds them.</summary>
    public PdfRect Ends { get => _ends; set => Set(ref _ends, value); }

    /// <summary>How far an arrowhead reaches back from the line's end.</summary>
    public static double ArrowLength(double width) => Math.Max(9, width * 4.5);

    /// <summary>The box around a line's ends, wide enough for its thickness and arrowhead.</summary>
    public static PdfRect LineBounds(PdfRect ends, double width, bool arrow)
    {
        var pad = width / 2 + 1 + (arrow ? ArrowLength(width) / 2 : 0);
        return new PdfRect(
            Math.Min(ends.Left, ends.Right) - pad, Math.Min(ends.Bottom, ends.Top) - pad,
            Math.Max(ends.Left, ends.Right) + pad, Math.Max(ends.Bottom, ends.Top) + pad);
    }

    private double _fontSize = 12;

    /// <summary>A text box's font size in points.</summary>
    public double FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(value, 4, 144)); }

    private TextSizing _sizing = TextSizing.AutoHeight;

    /// <summary>A text box: whether its width and its height each fit its words or are set (<see cref="Rect"/> holds a set size).</summary>
    public TextSizing Sizing { get => _sizing; set => Set(ref _sizing, value); }

    private TextVAlign _vAlign;

    /// <summary>A text box: where its words sit in a set height, and the edge it grows away from.</summary>
    public TextVAlign VAlign { get => _vAlign; set => Set(ref _vAlign, value); }

    private IReadOnlyList<PdfRect> _quads = [];

    /// <summary>
    /// For marked-up or linked text: one rectangle per line, in PDF user space. <see cref="Rect"/>
    /// bounds them. A link over an area or an object has none.
    /// </summary>
    public IReadOnlyList<PdfRect> Quads { get => _quads; set => Set(ref _quads, value); }

    /// <summary>A link's underline: an Underline mark under the same words (saved as /Subj (Link)), moved and removed with it.</summary>
    public Comment? LinkMark { get; set; }

    /// <summary>An underline that is a link's style, not a comment: the link it belongs to.</summary>
    public Comment? MarkOf { get; set; }

    /// <summary>The colour Word gives links.</summary>
    public const uint LinkBlue = 0x0563C1;

    private string _quote = "";

    /// <summary>The marked-up words, for the Comments panel. Not saved: read from the page.</summary>
    public string Quote
    {
        get => _quote;
        set
        {
            if (_quote != value)
            {
                _quote = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Quote)));
            }
        }
    }

    /// <summary>The colour a new comment of this kind gets.</summary>
    public static uint DefaultColorFor(CommentKind kind) => kind switch
    {
        CommentKind.Highlight => 0xFFE14D,
        CommentKind.Underline => 0x1565C0,
        CommentKind.StrikeOut => 0xC62828,
        CommentKind.TextBox => 0x000000,
        CommentKind.Rectangle or CommentKind.Ellipse or CommentKind.Line or CommentKind.Arrow => 0xC62828,
        CommentKind.Whiteout => 0xFFFFFF,
        CommentKind.Ink => 0x1F3A93,
        _ => DefaultColor,
    };

    public int PageIndex { get => _pageIndex; set => Set(ref _pageIndex, value); }

    /// <summary>Where the note's icon sits, in PDF user space.</summary>
    public PdfRect Rect { get => _rect; set => Set(ref _rect, value); }

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value))
            {
                Modified = DateTimeOffset.Now;
            }
        }
    }

    public string Author { get => _author; set => Set(ref _author, value); }

    /// <summary>When the text last changed. Not undone with it: it records when the edit happened.</summary>
    public DateTimeOffset Modified
    {
        get => _modified;
        set
        {
            if (_modified != value)
            {
                _modified = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Modified)));
            }
        }
    }

    /// <summary>The icon colour as 0xRRGGBB.</summary>
    public uint Color { get => _color; set => Set(ref _color, value & 0xFFFFFF); }

    /// <summary>Marked done (Acrobat's "Completed" review state). Only notes are resolved, not replies.</summary>
    public bool Resolved { get => _resolved; set => Set(ref _resolved, value); }

    internal CommentValues Values() => new(PageIndex, Rect, Text, Author, Color, Resolved, FontSize, LineWidth, Ends, Link, Opacity, Quads, Sizing, VAlign);

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        var old = field;
        field = value;
        Recorder?.Record(this, property, old, value, v => ApplyFromUndo(property, v));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        return true;
    }

    private void ApplyFromUndo(string property, object? value)
    {
        var recorder = Recorder;
        Recorder = null;
        try
        {
            typeof(Comment).GetProperty(property)!.SetValue(this, value);
        }
        finally
        {
            Recorder = recorder;
        }
    }
}

/// <summary>The parts of a comment PDFinium edits, compared to decide whether it changed.</summary>
internal sealed record CommentValues(int PageIndex, PdfRect Rect, string Text, string Author, uint Color, bool Resolved, double FontSize, double LineWidth, PdfRect Ends, LinkTarget? Link, double Opacity, IReadOnlyList<PdfRect> Quads, TextSizing Sizing, TextVAlign VAlign);
