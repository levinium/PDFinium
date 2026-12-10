using PDFinium.Core.Annotations;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Links: areas of a page that go to another page or a web address when clicked.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Asks where a link goes (the current target, the page to suggest); set by the window.</summary>
    public Func<LinkTarget?, int, Task<LinkTarget?>>? AskLink { get; set; }

    /// <summary>Opens a web address in the browser; set by the window.</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>Asks where it goes, then adds a link over <paramref name="area"/>; nothing if the question is cancelled.</summary>
    public async Task<Comment?> AddLinkAsync(int pageIndex, PdfRect area)
    {
        if (AskLink == null || await AskLink(null, CurrentPage - 1) is not { } target)
        {
            return null;
        }

        var link = new Comment
        {
            Kind = CommentKind.Link,
            PageIndex = pageIndex,
            Rect = new PdfRect(Math.Min(area.Left, area.Right), Math.Min(area.Bottom, area.Top), Math.Max(area.Left, area.Right), Math.Max(area.Bottom, area.Top)),
            Link = target,
            Author = AuthorSource(),
        };
        Session.Comments.Add(link);
        SelectComment(link);
        return link;
    }

    /// <summary>Asks again where a link goes.</summary>
    public async Task ChangeLinkAsync(Comment link)
    {
        if (AskLink != null && await AskLink(link.Link, link.Link?.Page ?? CurrentPage - 1) is { } target)
        {
            link.Link = target;
        }
    }

    /// <summary>Goes where a link points: its page, or its web address in the browser.</summary>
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
