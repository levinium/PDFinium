using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Flattening fields and comments into the pages.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Comments to flatten: notes and marks, not their replies.</summary>
    public int FlattenableComments => Session.Comments.Count(c => c.InReplyTo == null);

    public bool CanFlatten => (Session.Fields.Count > 0 || Session.Comments.Count > 0) && !IsChangingPages;

    /// <summary>The form has fields to fill and isn't protected (see <see cref="PDFinium.Core.DocumentSession.CantFillCopiesReason"/>).</summary>
    public bool CanFillCopies => Session.CantFillCopiesReason == null;

    private void InitOutput()
    {
        Session.Fields.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanFillCopies));
        Session.ProtectionChanged += (_, _) => OnPropertyChanged(nameof(CanFillCopies));
        Session.Fields.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanFlatten));
        Session.Comments.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanFlatten));
    }

    public async Task FlattenAsync(bool forms, bool comments)
    {
        IsChangingPages = true;
        try
        {
            SelectedItem = null;
            Selected.Clear();
            SelectComment(null);
            var result = await Session.FlattenAsync(forms, comments);
            Tool = EditorTool.Select;
            var parts = new List<string>();
            if (result.Fields > 0)
            {
                parts.Add(result.Fields == 1 ? "1 field" : $"{result.Fields} fields");
            }

            if (result.Comments > 0)
            {
                parts.Add(result.Comments == 1 ? "1 comment" : $"{result.Comments} comments");
            }

            Notice?.Invoke((parts.Count == 0 ? "Nothing was flattened." : "Flattened " + string.Join(" and ", parts) + " into the pages.")
                + (result.Kept > 0 ? $" {result.Kept} had nothing to draw and are kept as they are." : ""));
        }
        catch (Exception e) when (e is PdfiumException or InvalidDataException or InvalidOperationException)
        {
            Notice?.Invoke("PDFinium couldn't flatten this file: " + e.Message);
        }
        finally
        {
            IsChangingPages = false;
        }
    }
}
