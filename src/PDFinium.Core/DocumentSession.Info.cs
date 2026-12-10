using PDFinium.Core.Document;
using PDFinium.Core.Pdf;

namespace PDFinium.Core;

/// <summary>The document's description (title, author, subject, keywords) and its attached files, each replaced whole for undo.</summary>
public sealed partial class DocumentSession
{
    private DocumentInfo _infoRead = new();
    private IReadOnlyList<Attachment> _attachmentsRead = [];

    public DocumentInfo Info { get; private set; } = new();

    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];

    public bool HasInfoChanges => !ReferenceEquals(Info, _infoRead) && !Info.SameText(_infoRead);

    public bool HasAttachmentChanges => !ReferenceEquals(Attachments, _attachmentsRead);

    /// <summary>After the description or the attached files change.</summary>
    public event EventHandler? DocumentInfoChanged;

    private void ReadDocumentInfo(PdfSource source)
    {
        _infoRead = Info = DocumentInfoIO.Read(source);
        _attachmentsRead = Attachments = AttachmentIO.Read(source);
        DocumentInfoChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Changes the typed entries of the description, as one undo step.</summary>
    public void SetInfo(DocumentInfo info)
    {
        var before = Info;
        if (before.SameText(info))
        {
            return;
        }

        void Show(DocumentInfo value)
        {
            Info = value;
            DocumentInfoChanged?.Invoke(this, EventArgs.Empty);
        }

        Show(info);
        Undo.Push(new UndoStep("Change document properties", () => Show(before), () => Show(info)));
    }

    /// <summary>Makes <paramref name="attachments"/> the attached files, as one undo step.</summary>
    public void SetAttachments(IReadOnlyList<Attachment> attachments, string description)
    {
        var before = Attachments;
        void Show(IReadOnlyList<Attachment> value)
        {
            Attachments = value;
            DocumentInfoChanged?.Invoke(this, EventArgs.Empty);
        }

        Show(attachments);
        Undo.Push(new UndoStep(description, () => Show(before), () => Show(attachments)));
    }

    /// <summary>Attaches a file, renamed if its name is taken.</summary>
    public Attachment Attach(string name, byte[] data)
    {
        var added = AttachmentIO.New(AttachmentIO.Unique(System.IO.Path.GetFileName(name), Attachments.Select(a => a.Name)), data);
        SetAttachments([.. Attachments, added], "Attach file");
        return added;
    }

    /// <summary>Takes a file out of the document's own list; a page's files stay with their pin.</summary>
    public void Detach(Attachment attachment)
    {
        if (attachment.Page == null)
        {
            SetAttachments([.. Attachments.Where(a => !ReferenceEquals(a, attachment))], "Delete attachment");
        }
    }

    /// <summary>An attached file's bytes.</summary>
    /// <exception cref="InvalidDataException">The file can't be read out of the PDF.</exception>
    public byte[] AttachmentBytes(Attachment attachment) => AttachmentIO.Bytes(_source, attachment);
}
