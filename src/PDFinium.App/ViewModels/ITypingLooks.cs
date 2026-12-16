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
}
