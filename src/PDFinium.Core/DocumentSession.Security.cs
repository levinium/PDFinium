using System.Security.Cryptography;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>
/// New protection for the file. An empty <see cref="OpenPassword"/> opens without asking; limits
/// on what others may do need a <see cref="PermissionsPassword"/> to lift them.
/// </summary>
public sealed record Protection(string OpenPassword, string PermissionsPassword, PdfPermissions Allowed)
{
    /// <summary>The password that lifts the limits: the permissions password, else the open password.</summary>
    public string OwnerPassword => PermissionsPassword.Length > 0 ? PermissionsPassword : OpenPassword;
}

/// <summary>How the file is protected, for the Protect tab.</summary>
/// <param name="CanChange">Whether the protection can be changed now (no limits, or the permissions password was given).</param>
/// <param name="Limited">Whether the owner's limits apply to this session (the permissions password wasn't given).</param>
public sealed record ProtectionStatus(bool IsProtected, bool HasOpenPassword, PdfPermissions Allowed, string Method, bool CanChange, bool Limited, bool Pending);

/// <summary>Password protection: the file is edited unprotected in memory and protected again when written.</summary>
public sealed partial class DocumentSession
{
    /// <summary>The file's protection as last read or saved; null when it has none.</summary>
    private StandardSecurity? _security;

    /// <summary>The protected bytes the passwords are checked against.</summary>
    private byte[]? _lockedBytes;

    /// <summary>Why the file can't be saved (protection PDFinium can't write back); null when it can.</summary>
    private string? _securityProblem;

    /// <summary>A change of protection not saved yet: Value null removes it.</summary>
    private (bool Changed, Protection? Value) _protection;

    /// <summary>After the protection changes (set, saved or unlocked).</summary>
    public event EventHandler? ProtectionChanged;

    public string? CantSaveReason => _securityProblem;

    public bool HasProtectionChanges => _protection.Changed;

    /// <summary>New protection set but not saved yet.</summary>
    public Protection? PendingProtection => _protection.Changed ? _protection.Value : null;

    public ProtectionStatus Protection
    {
        get
        {
            var canChange = _securityProblem == null && (_security == null || _security.IsOwner);
            if (_protection.Changed)
            {
                var p = _protection.Value;
                return new ProtectionStatus(p != null, p?.OpenPassword.Length > 0, p?.Allowed ?? PdfPermissions.All, p == null ? "" : "AES-256", canChange, false, true);
            }

            return _security == null
                ? new ProtectionStatus(false, false, PdfPermissions.All, "", canChange, false, false)
                : new ProtectionStatus(true, _security.HasOpenPassword, _security.Allowed, _security.Description, canChange, !_security.IsOwner && _security.Allowed != PdfPermissions.All, false);
        }
    }

    /// <summary>Whether the owner's limits stop changes to the pages and content (forms and comments may still be allowed).</summary>
    public bool IsChangeLimited => !_protection.Changed && _security is { IsOwner: false } s && !s.Allowed.HasFlag(PdfPermissions.Change);

    public PdfPermissions Allowed => _security is { IsOwner: false } s && !_protection.Changed ? s.Allowed : PdfPermissions.All;

    /// <summary>Sets new protection (null removes it) to write at the next save, as one undo step.</summary>
    public void SetProtection(Protection? protection)
    {
        if (!Protection.CanChange)
        {
            throw new InvalidOperationException("Enter the permissions password first.");
        }

        var before = _protection;
        var after = (true, protection);
        void Show((bool, Protection?) value)
        {
            _protection = value;
            ProtectionChanged?.Invoke(this, EventArgs.Empty);
        }

        Show(after);
        Undo.Push(new UndoStep(protection == null ? "Remove password" : "Change password", () => Show(before), () => Show(after)));
    }

    /// <summary>Lifts the owner's limits for this session when <paramref name="password"/> is the permissions password.</summary>
    public bool UnlockPermissions(string password)
    {
        if (_lockedBytes == null || _security == null)
        {
            return true;
        }

        try
        {
            using var source = PdfSource.Open(_lockedBytes, password);
            if (StandardSecurity.Read(source, password) is { IsOwner: true } owner)
            {
                _security = owner;
                ProtectionChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Not the password: the file opens with the open password only.
        }

        return false;
    }

    /// <summary>The protection the next save writes, or null for none.</summary>
    private StandardSecurity? SecurityToWrite(PdfSource plain)
    {
        if (!_protection.Changed)
        {
            return _security;
        }

        if (_protection.Value is not { } p)
        {
            return null;
        }

        var id = plain.Trailer.Identifier is { Count: > 0 } ids && PdfValue.From(ids[0]) is PdfRawString first && first.Bytes.Length > 0
            ? first.Bytes
            : RandomNumberGenerator.GetBytes(16);
        return StandardSecurity.Create(p.OpenPassword, p.OwnerPassword, p.Allowed, id);
    }

    /// <summary>The file as it would be written now, protected as it will be saved (for recovery copies).</summary>
    public byte[] BuildForDisk()
    {
        var plain = Build();
        using var source = PdfSource.Open(plain);
        return SecurityToWrite(source) is { } security ? PdfRewriter.Encrypted(source, security) : plain;
    }

    /// <summary>Stops a save the owner's limits don't allow.</summary>
    private void CheckAllowed()
    {
        if (_securityProblem != null)
        {
            throw new InvalidOperationException(_securityProblem);
        }

        if (!IsChangeLimited)
        {
            return;
        }

        var allowed = Allowed;
        var structure = HasContentChanges || _pagesChanged || HasOutlineChanges || HasInfoChanges || HasAttachmentChanges
            || Fields.Count != _fieldsSaved.Count
            || Fields.Any(f => !_fieldsSaved.TryGetValue(f, out var was) || was.Shape != (f.Name, f.Kind, f.PageIndex, f.Rect));
        var comments = Comments.Count != _comments.Comments.Count || Comments.Any(c => c.Saved != c.Values());
        if (structure || (comments && !allowed.HasFlag(PdfPermissions.Comment)) || (!allowed.HasFlag(PdfPermissions.FillForms) && FieldValuesChanged()))
        {
            throw new InvalidOperationException(
                "The owner of this file limits what can be changed in it"
                + (allowed.HasFlag(PdfPermissions.FillForms) ? ", to filling in its fields" + (allowed.HasFlag(PdfPermissions.Comment) ? " and adding comments" : "") : "")
                + ". Enter its permissions password on the Protect tab to save other changes.");
        }
    }

    private bool FieldValuesChanged() => Fields.Any(f => !_fieldsSaved.TryGetValue(f, out var was) || was.Value != f.Value);

    /// <summary>Each field as last read or saved, to tell filling in from other changes.</summary>
    private Dictionary<Forms.FormField, ((string, Forms.FieldKind, int, PdfRect) Shape, string Value)> _fieldsSaved = new(ReferenceEqualityComparer.Instance);

    private void SnapshotFields() =>
        _fieldsSaved = Fields.ToDictionary<Forms.FormField, Forms.FormField, ((string, Forms.FieldKind, int, PdfRect), string)>(f => f, f => ((f.Name, f.Kind, f.PageIndex, f.Rect), f.Value), ReferenceEqualityComparer.Instance);
}
