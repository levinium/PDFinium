using PDFinium.Core.Navigation;

namespace PDFinium.Core;

/// <summary>The document's bookmarks: a tree that each edit replaces, so undo puts back the one before.</summary>
public sealed partial class DocumentSession
{
    private IReadOnlyList<Bookmark> _outlineRead = [];

    /// <summary>The bookmarks as they are now.</summary>
    public IReadOnlyList<Bookmark> Outline { get; private set; } = [];

    /// <summary>The bookmarks differ from the file's: the next save writes them.</summary>
    public bool HasOutlineChanges => !ReferenceEquals(Outline, _outlineRead);

    public event EventHandler? OutlineChanged;

    /// <summary>Makes <paramref name="outline"/> the bookmarks, as one step undo takes back.</summary>
    public void SetOutline(IReadOnlyList<Bookmark> outline, string description)
    {
        var before = Outline;
        if (ReferenceEquals(before, outline))
        {
            return;
        }

        ShowOutline(outline);
        Undo.Push(new UndoStep(description, () => ShowOutline(before), () => ShowOutline(outline)));
    }

    private void ShowOutline(IReadOnlyList<Bookmark> outline)
    {
        Outline = outline;
        OutlineChanged?.Invoke(this, EventArgs.Empty);
    }
}
