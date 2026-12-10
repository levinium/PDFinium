using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core;
using PDFinium.Pdfium;

namespace PDFinium.App.ViewModels;

/// <summary>Redaction: areas marked (text, any area, or everything Find found), then applied together.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Asks a yes or no question (title, message, yes, no); set by the window.</summary>
    public Func<string, string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>The marked area picked with a redaction tool, for Delete.</summary>
    [ObservableProperty]
    public partial RedactionMark? SelectedRedaction { get; set; }

    public bool HasRedactionMarks => Session.RedactionMarks.Count > 0;

    public bool IsRedactTool => Tool is EditorTool.RedactText or EditorTool.RedactArea;

    /// <summary>How the file is protected, for the Protect tab.</summary>
    public PDFinium.Core.ProtectionStatus Protection => Session.Protection;

    private void InitRedaction()
    {
        Session.ProtectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Protection));
            Changed?.Invoke(this, EventArgs.Empty);
        };
        Session.RedactionMarksChanged += (_, _) =>
        {
            if (SelectedRedaction is { } picked && !Session.RedactionMarks.Contains(picked))
            {
                SelectedRedaction = null;
            }

            OnPropertyChanged(nameof(HasRedactionMarks));
            ApplyRedactionsCommand.NotifyCanExecuteChanged();
            ClearRedactionMarksCommand.NotifyCanExecuteChanged();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        Hits.CollectionChanged += (_, _) => MarkSearchResultsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Marks areas of a page to redact, as one undo step.</summary>
    public void AddRedactionMarks(int page, IEnumerable<PdfRect> areas)
    {
        var added = areas.Where(a => Math.Abs(a.Width) > 0.5 && Math.Abs(a.Height) > 0.5).Select(a => new RedactionMark(page, a)).ToList();
        if (added.Count > 0)
        {
            Session.SetRedactionMarks([.. Session.RedactionMarks, .. added], "Mark for redaction");
        }
    }

    partial void OnSelectedRedactionChanged(RedactionMark? value) => Changed?.Invoke(this, EventArgs.Empty);

    public void RemoveRedactionMark(RedactionMark mark) =>
        Session.SetRedactionMarks([.. Session.RedactionMarks.Where(m => m != mark)], "Unmark");

    /// <summary>Marks every place Find found.</summary>
    [RelayCommand(CanExecute = nameof(HasSearchResults))]
    private void MarkSearchResults()
    {
        var marks = Hits.SelectMany(h => h.Rects.Select(r => new RedactionMark(h.Page, Pad(r)))).Where(m => !Session.RedactionMarks.Contains(m)).ToList();
        if (marks.Count > 0)
        {
            Session.SetRedactionMarks([.. Session.RedactionMarks, .. marks], "Mark search results");
            Notice?.Invoke(marks.Count == 1 ? "Marked 1 place for redaction." : $"Marked {marks.Count} places for redaction.");
        }
    }

    private bool HasSearchResults() => Hits.Count > 0;

    /// <summary>A found word's box, a little larger so the letters' edges are covered too.</summary>
    private static PdfRect Pad(PdfRect r) => new(Math.Min(r.Left, r.Right) - 1, Math.Min(r.Bottom, r.Top) - 1, Math.Max(r.Left, r.Right) + 1, Math.Max(r.Bottom, r.Top) + 1);

    [RelayCommand(CanExecute = nameof(HasRedactionMarks))]
    private void ClearRedactionMarks() => Session.SetRedactionMarks([], "Clear redaction marks");

    /// <summary>
    /// Takes everything under the marks out, after saying what goes: the marked areas and pages,
    /// and the fields and comments touching them.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApplyRedactions))]
    private async Task ApplyRedactions()
    {
        var marks = Session.RedactionMarks;
        var pages = marks.Select(m => m.PageIndex).Distinct().Count();
        var (fields, comments) = Session.UnderRedactionMarks();
        var also = new List<string>();
        if (fields.Count > 0)
        {
            also.Add(fields.Count == 1 ? "1 form field" : $"{fields.Count} form fields");
        }

        if (comments.Count > 0)
        {
            also.Add(comments.Count == 1 ? "1 comment" : $"{comments.Count} comments");
        }

        var message = $"{(marks.Count == 1 ? "1 marked area" : $"{marks.Count} marked areas")} on {(pages == 1 ? "1 page" : $"{pages} pages")}: "
            + "the words, pictures and drawings under them are taken out and covered in black"
            + (also.Count > 0 ? $", and {string.Join(" and ", also)} touching them are deleted." : ".")
            + "\n\nUndo puts them back until you save. Once saved, they are gone from the file for good.";
        if (Confirm != null && !await Confirm("Apply Redactions", message, "Redact", "Cancel"))
        {
            return;
        }

        IsChangingPages = true;
        try
        {
            SelectedItem = null;
            Selected.Clear();
            SelectComment(null);
            var done = await Session.ApplyRedactionsAsync();
            Tool = EditorTool.Select;
            Notice?.Invoke(done == 1 ? "Redacted 1 page. Save to take it out of the file." : $"Redacted {done} pages. Save to take them out of the file.");
        }
        catch (Exception e) when (e is PdfiumException or InvalidDataException or InvalidOperationException)
        {
            Notice?.Invoke("PDFinium couldn't redact this file: " + e.Message);
        }
        finally
        {
            IsChangingPages = false;
        }
    }

    private bool CanApplyRedactions() => HasRedactionMarks && !IsChangingPages && Session.CanSave;
}
