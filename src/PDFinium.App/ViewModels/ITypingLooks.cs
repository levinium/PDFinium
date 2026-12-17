using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>
/// Words being typed on the page, seen from the Properties panel: the look at the caret (or of
/// the first picked letter), and a way to change the look of the picked words, or of all of them.
/// </summary>
public interface ITypingLooks
{
    /// <summary>The text being edited; null for new text not on the page yet.</summary>
    PageItem? Item { get; }

    TextStyle Look { get; }

    void Restyle(Func<TextStyle, TextStyle> change);

    /// <summary>How the paragraph at the caret (or the first picked one) is set.</summary>
    ParagraphStyle Paragraph { get; }

    /// <summary>Changes how the paragraphs the picked words (or the caret) are in are set.</summary>
    void SetParagraphs(Func<ParagraphStyle, ParagraphStyle> change);

    /// <summary>The text's box changed (a new width, or none): lays the words out again.</summary>
    void Relayout();
}
