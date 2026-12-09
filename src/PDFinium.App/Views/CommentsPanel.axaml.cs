using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFinium.App.ViewModels;
using PDFinium.Core.Annotations;

namespace PDFinium.App.Views;

/// <summary>
/// The comments on the open document as cards, in page order. Clicking or typing in a card
/// selects its note on the page; the selected card offers a reply box.
/// </summary>
public partial class CommentsPanel : UserControl
{
    private DocumentViewModel? _doc;

    public CommentsPanel()
    {
        InitializeComponent();

        // Tunnel, so a click that lands in a text box still selects the card first.
        ThreadList.AddHandler(PointerPressedEvent, (_, e) => SelectFrom(e.Source), RoutingStrategies.Tunnel);
        ThreadList.AddHandler(GotFocusEvent, (_, e) => SelectFrom(e.Source), RoutingStrategies.Bubble);
        ThreadList.AddHandler(KeyDownEvent, OnThreadKeyDown, RoutingStrategies.Tunnel);

        AuthorBox.LostFocus += (_, _) => CommitAuthor();
        AuthorBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitAuthor();
                e.Handled = true;
            }
        };
    }

    /// <summary>The app's main view model, which keeps the author name in the settings.</summary>
    private MainViewModel? Main => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AuthorBox.Text = Main?.CommentAuthor ?? "";
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_doc != null)
        {
            _doc.EditCommentRequested -= FocusComment;
        }

        _doc = DataContext as DocumentViewModel;
        if (_doc != null)
        {
            _doc.EditCommentRequested += FocusComment;
        }
    }

    private void CommitAuthor()
    {
        if (Main is { } main && AuthorBox.Text is { } text && text.Trim().Length > 0)
        {
            main.CommentAuthor = text;
        }

        AuthorBox.Text = Main?.CommentAuthor ?? AuthorBox.Text;
    }

    private void SelectFrom(object? source)
    {
        for (var element = source as StyledElement; element != null; element = element.Parent)
        {
            if (element is Border { DataContext: CommentThread thread } border && border.Classes.Contains("card"))
            {
                if (!thread.IsSelected)
                {
                    thread.SelectCommand.Execute(null);
                }

                return;
            }
        }
    }

    private void OnThreadKeyDown(object? sender, KeyEventArgs e)
    {
        // Enter in the reply box sends the reply.
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && e.Source is TextBox { Name: "ReplyBox", DataContext: CommentThread thread })
        {
            thread.PostReplyCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Puts the cursor in a note's text, once its card exists.</summary>
    private void FocusComment(Comment comment)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var box = ThreadList.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.Name == "NoteText" && t.DataContext is CommentThread thread && ReferenceEquals(thread.Note, comment));
            if (box != null)
            {
                box.BringIntoView();
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            }
        }, DispatcherPriority.Background);
    }
}
