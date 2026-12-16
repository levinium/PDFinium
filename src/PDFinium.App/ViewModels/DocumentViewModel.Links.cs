using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Annotations;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Where a link goes and how linked words look: underlined, in a colour.</summary>
public sealed record LinkChoice(LinkTarget Target, bool Underline, uint Color);

/// <summary>The answer to the link popup: a choice, or Remove.</summary>
public sealed record LinkAnswer(LinkChoice? Choice, bool Remove);

/// <summary>
/// What the link popup asks about: the lines or area on a page it opens under, the link as it is
/// now (null for a new one), whether it is words (which can be underlined), and what to suggest.
/// </summary>
public sealed record LinkAsk(int Page, IReadOnlyList<PdfRect> Area, LinkChoice? Current, bool ForText, bool CanRemove, string? Suggested, int SuggestedPage);

/// <summary>
/// Links: words, objects or areas of a page that go to another page, a web address, an email
/// address or a phone number when clicked. Link (Ctrl+K) links whatever is picked.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Opens the link popup under an area of the page; set by the page view.</summary>
    public Func<LinkAsk, Task<LinkAnswer?>>? AskLink { get; set; }

    /// <summary>Opens a web address in the browser; set by the window.</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>
    /// Before Link acts, the page view finishes what only it knows about: words being typed are
    /// put on the page and picked (as <see cref="PickedText"/>), and a piece of the page picked
    /// with Edit is given back as its page and area. Set by the page view.
    /// </summary>
    public Func<Task<(int Page, PdfRect Area)?>>? PrepareLink { get; set; }

    /// <summary>
    /// Link: picked words or a picked picture, shape or text box get a link; a picked link is
    /// edited; with nothing picked, the Link tool lets you drag out an area.
    /// </summary>
    [RelayCommand]
    private async Task Link()
    {
        var area = PrepareLink != null ? await PrepareLink() : null;
        if (PickedText is { } words && LinkOn(words) is { } linked)
        {
            PickedText = null;
            await EditLinkAsync(linked);
        }
        else if (PickedText is { } words2)
        {
            await LinkWordsAsync(words2);
        }
        else if (SelectedComment is { IsLink: true } link)
        {
            await EditLinkAsync(link);
        }
        else if (SelectedComment is { } item && Linkable(item))
        {
            await LinkAreaAsync(item.PageIndex, item.Rect);
        }
        else if (area is { } piece)
        {
            await LinkAreaAsync(piece.Page, piece.Area);
        }
        else
        {
            // The button again, with nothing picked: back to Select.
            Tool = Tool == EditorTool.Link ? EditorTool.Select : EditorTool.Link;
        }
    }

    /// <summary>Pictures, shapes and text boxes can be linked as a whole; notes and marks can't.</summary>
    public static bool Linkable(Comment c) => !c.IsReply && (c.IsImage || c.IsShape || c.IsTextBox);

    /// <summary>A link over picked words: one area per line, underlined by default.</summary>
    public async Task<Comment?> LinkWordsAsync(PickedText words)
    {
        var suggested = Views.LinkPopup.Parse(words.Text) != null ? words.Text.Trim() : null;
        if (AskLink == null || await AskLink(new LinkAsk(words.Page, words.Lines, null, ForText: true, CanRemove: false, suggested, CurrentPage - 1)) is not { Choice: { } choice })
        {
            return null;
        }

        using (Session.Undo.Group("Add link"))
        {
            var link = NewLink(words.Page, words.Lines, choice);
            PickedText = null;
            return link;
        }
    }

    /// <summary>A link over a whole picture, shape or text box.</summary>
    public Task<Comment?> LinkObjectAsync(Comment item) => LinkAreaAsync(item.PageIndex, item.Rect);

    /// <summary>The link on picked words, if they are (partly) linked already.</summary>
    public Comment? LinkOn(PickedText words) => Session.Comments.LastOrDefault(c => c.IsLink && c.PageIndex == words.Page
        && (c.Quads.Count > 0 ? c.Quads : [c.Rect]).Any(q => words.Lines.Any(w => Overlaps(q, w))));

    private static bool Overlaps(PdfRect a, PdfRect b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return w > 1 && h > 0.5 * Math.Min(a.Top - a.Bottom, b.Top - b.Bottom);
    }

    /// <summary>The link covering just this area (an object's own link), if there is one.</summary>
    public Comment? LinkOver(int page, PdfRect area) => Session.Comments.FirstOrDefault(c => c.IsLink && c.Quads.Count == 0 && c.PageIndex == page
        && Math.Abs(c.Rect.Left - area.Left) < 1 && Math.Abs(c.Rect.Right - area.Right) < 1 && Math.Abs(c.Rect.Bottom - area.Bottom) < 1 && Math.Abs(c.Rect.Top - area.Top) < 1);

    /// <summary>A link over a whole object's area; an object that has one already has it edited.</summary>
    public async Task<Comment?> LinkAreaAsync(int page, PdfRect area)
    {
        if (LinkOver(page, area) is { } existing)
        {
            await EditLinkAsync(existing);
            return existing;
        }

        if (AskLink == null || await AskLink(new LinkAsk(page, [area], null, ForText: false, CanRemove: false, null, CurrentPage - 1)) is not { Choice: { } choice })
        {
            return null;
        }

        using (Session.Undo.Group("Add link"))
        {
            return NewLink(page, [area], choice, area: true);
        }
    }

    /// <summary>
    /// Words typed into the page's text, found where the page now draws them. The edit box's
    /// letters are close to the page's, not exactly on them, so the link follows the page's.
    /// </summary>
    public async Task<PickedText> FindOnPageAsync(PickedText typed)
    {
        PDFinium.Pdfium.PageContent content;
        try
        {
            content = await PageTextAsync(typed.Page);
        }
        catch (Exception)
        {
            return typed;
        }

        var want = new string([.. typed.Text.Where(ch => !char.IsWhiteSpace(ch))]);
        if (want.Length == 0 || typed.Lines.Count == 0)
        {
            return typed;
        }

        var chars = content.Chars;
        var at = new List<int>();
        var letters = new System.Text.StringBuilder();
        for (var i = 0; i < chars.Count; i++)
        {
            var b = chars[i].Box;
            var middle = (b.Bottom + b.Top) / 2;
            var code = chars[i].CodePoint;
            if (code is > 32 and < 0xD800 && !char.IsWhiteSpace((char)code) && typed.Lines.Any(l => middle >= l.Bottom - 2 && middle <= l.Top + 2))
            {
                at.Add(i);
                letters.Append((char)code);
            }
        }

        var all = letters.ToString();
        var (best, distance) = (-1, double.MaxValue);
        var first = typed.Lines[0];
        for (var found = all.IndexOf(want, StringComparison.Ordinal); found >= 0; found = all.IndexOf(want, found + 1, StringComparison.Ordinal))
        {
            var b = chars[at[found]].Box;
            var d = Math.Abs(b.Left - first.Left) + Math.Abs(b.Top - first.Top);
            if (d < distance)
            {
                (best, distance) = (found, d);
            }
        }

        return best < 0 ? typed : typed with { Lines = TextSelection.Lines(chars, at[best], at[best + want.Length - 1]) };
    }

    /// <summary>Asks where it goes, then adds a link over a drawn <paramref name="area"/>; nothing if the popup is closed.</summary>
    public async Task<Comment?> AddLinkAsync(int pageIndex, PdfRect area)
    {
        var upright = new PdfRect(Math.Min(area.Left, area.Right), Math.Min(area.Bottom, area.Top), Math.Max(area.Left, area.Right), Math.Max(area.Bottom, area.Top));
        if (AskLink == null || await AskLink(new LinkAsk(pageIndex, [upright], null, ForText: false, CanRemove: false, null, CurrentPage - 1)) is not { Choice: { } choice })
        {
            return null;
        }

        using (Session.Undo.Group("Add link"))
        {
            var link = NewLink(pageIndex, [upright], choice, area: true);
            SelectComment(link);
            return link;
        }
    }

    private Comment NewLink(int page, IReadOnlyList<PdfRect> lines, LinkChoice choice, bool area = false)
    {
        var link = new Comment
        {
            Kind = CommentKind.Link,
            PageIndex = page,
            Rect = Bounds(lines),
            Quads = area ? [] : lines,
            Link = choice.Target,
            Color = choice.Color,
            Author = AuthorSource(),
        };
        Session.Comments.Add(link);
        if (!area && choice.Underline)
        {
            AddLinkMark(link, choice.Color);
        }

        return link;
    }

    /// <summary>
    /// A link's underline, if it has one on the page now. The link keeps its mark when the mark is
    /// taken off, so undo (which puts the same mark back) needs nothing more.
    /// </summary>
    public Comment? UnderlineOf(Comment link) => link.LinkMark is { } mark && Session.Comments.Contains(mark) ? mark : null;

    /// <summary>The link's underline: an Underline mark under its words, in its colour.</summary>
    private void AddLinkMark(Comment link, uint color)
    {
        if (link.LinkMark is { } kept)
        {
            kept.Quads = link.Quads;
            kept.Rect = link.Rect;
            kept.Color = color;
            Session.Comments.Add(kept);
            return;
        }

        var mark = new Comment
        {
            Kind = CommentKind.Underline,
            PageIndex = link.PageIndex,
            Rect = link.Rect,
            Quads = link.Quads,
            Color = color,
            Author = link.Author,
            MarkOf = link,
        };
        link.LinkMark = mark;
        Session.Comments.Add(mark);
    }

    /// <summary>Asks again where a link goes and how it looks; Remove takes it away.</summary>
    public async Task EditLinkAsync(Comment link)
    {
        if (link.Link is not { } target || AskLink == null)
        {
            return;
        }

        var words = link.Quads.Count > 0;
        var underline = UnderlineOf(link);
        var current = new LinkChoice(target, underline != null, underline?.Color ?? (words ? link.Color : Comment.LinkBlue));
        var area = words ? link.Quads : [link.Rect];
        if (await AskLink(new LinkAsk(link.PageIndex, area, current, ForText: words, CanRemove: true, null, target.Page >= 0 ? target.Page : CurrentPage - 1)) is not { } answer)
        {
            return;
        }

        if (answer.Remove)
        {
            RemoveLink(link);
            return;
        }

        if (answer.Choice is not { } choice || choice == current)
        {
            return;
        }

        using (Session.Undo.Group("Change link"))
        {
            link.Link = choice.Target;
            link.Color = choice.Color;
            if (!words)
            {
                return;
            }

            if (choice.Underline && underline != null)
            {
                underline.Color = choice.Color;
            }
            else if (choice.Underline)
            {
                AddLinkMark(link, choice.Color);
            }
            else if (underline != null)
            {
                Session.Comments.Remove(underline);
            }
        }
    }

    /// <summary>Takes a link away, with its underline: the words or object stay.</summary>
    public void RemoveLink(Comment link)
    {
        using (Session.Undo.Group("Remove link"))
        {
            if (UnderlineOf(link) is { } mark)
            {
                Session.Comments.Remove(mark);
            }

            Session.Comments.Remove(link);
            if (ReferenceEquals(SelectedComment, link))
            {
                SelectComment(null);
            }
        }
    }

    /// <summary>Puts a link's address (or "Page 3") on the clipboard.</summary>
    public void CopyLinkAddress(Comment link)
    {
        if (link.Link is { } target)
        {
            CopyText?.Invoke(target.Uri is { } uri
                ? uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(uri[(uri.IndexOf(':') + 1)..]) : uri
                : target.Text);
        }
    }

    /// <summary>Where each picture, shape and text box was, so its links can follow it.</summary>
    private readonly Dictionary<Comment, PdfRect> _objectPlaces = new(ReferenceEqualityComparer.Instance);

    private void KeepPlace(Comment c)
    {
        if (Linkable(c))
        {
            _objectPlaces[c] = c.Rect;
        }
    }

    /// <summary>The links lying on an object: on its page and inside where it is (or was).</summary>
    private List<Comment> LinksOn(Comment item, PdfRect area) => Linkable(item) ? LinksIn(item.PageIndex, area) : [];

    /// <summary>
    /// A picture, shape or text box moved or changed size: the links on it go with it, stretched
    /// as it was. Undo puts the links back itself, so nothing is carried while undoing.
    /// </summary>
    private void CarryLinks(Comment item)
    {
        if (!_objectPlaces.TryGetValue(item, out var was))
        {
            return;
        }

        var now = item.Rect;
        _objectPlaces[item] = now;
        if (!Session.Undo.IsReplaying)
        {
            CarryLinks(item.PageIndex, was, now);
        }
    }

    /// <summary>The links lying inside an area of a page.</summary>
    private List<Comment> LinksIn(int page, PdfRect area) =>
        [.. Session.Comments.Where(c => c.IsLink && c.PageIndex == page
            && c.Rect.Left >= area.Left - 1 && c.Rect.Right <= area.Right + 1 && c.Rect.Bottom >= area.Bottom - 1 && c.Rect.Top <= area.Top + 1)];

    /// <summary>A link lying inside an area of a page (on some of a text's words, say), if there is one.</summary>
    public Comment? LinkIn(int page, PdfRect area) => LinksIn(page, area).LastOrDefault();

    /// <summary>A piece of the page was deleted: the links on it go too.</summary>
    public void DropLinks(int page, PdfRect area)
    {
        foreach (var link in LinksIn(page, area))
        {
            RemoveLink(link);
        }
    }

    /// <summary>Something on a page moved from one area to another: the links on it go with it, stretched as it was.</summary>
    public void CarryLinks(int page, PdfRect was, PdfRect now)
    {
        if (was == now)
        {
            return;
        }

        var sx = was.Right - was.Left is > 0.01 and var w ? (now.Right - now.Left) / w : 1;
        var sy = was.Top - was.Bottom is > 0.01 and var h ? (now.Top - now.Bottom) / h : 1;
        PdfRect Map(PdfRect r) => new(
            now.Left + (r.Left - was.Left) * sx, now.Bottom + (r.Bottom - was.Bottom) * sy,
            now.Left + (r.Right - was.Left) * sx, now.Bottom + (r.Top - was.Bottom) * sy);

        foreach (var link in LinksIn(page, was))
        {
            link.Rect = Map(link.Rect);
            if (link.Quads.Count > 0)
            {
                link.Quads = [.. link.Quads.Select(Map)];
            }

            if (UnderlineOf(link) is { } mark)
            {
                mark.Rect = link.Rect;
                mark.Quads = link.Quads;
            }
        }
    }

    private static PdfRect Bounds(IReadOnlyList<PdfRect> lines) => new(
        lines.Min(q => q.Left), lines.Min(q => q.Bottom), lines.Max(q => q.Right), lines.Max(q => q.Top));

    /// <summary>Goes where a link points: its page, or its address in the browser, mail or phone app.</summary>
    public void FollowLink(Comment link)
    {
        switch (link.Link)
        {
            case { Uri: { } uri }:
                if (LinkTarget.IsSafeUri(uri))
                {
                    OpenUrl?.Invoke(uri);
                }

                break;
            case { Page: >= 0 } target when target.Page < PageCount:
                CurrentPage = target.Page + 1;
                ScrollToTopRequested?.Invoke(target.Page, target.Top);
                break;
        }
    }
}
