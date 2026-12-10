using PDFinium.Core.Forms;
using PDFinium.Core.Signatures;

namespace PDFinium.Core;

/// <summary>Certificate signatures: signing the saved file, and checking the signatures in it.</summary>
public sealed partial class DocumentSession
{
    /// <summary>Why the file can't be signed now, or null. Unsaved changes are saved first by the caller.</summary>
    public string? CantSignReason =>
        !CanSave ? CantSaveReason ?? "This file can't be changed."
        : _security != null || _protection.Changed ? "PDFinium can't sign a password-protected file. Remove its password (Protect > Password) and save, then sign."
        : null;

    /// <summary>The form's signature fields that aren't signed yet, by name.</summary>
    public IReadOnlyList<string> EmptySignatureFields =>
        [.. Fields.Where(f => f.Kind == FieldKind.Signature).Select(f => f.Name.Trim()).Distinct(StringComparer.Ordinal)];

    /// <summary>The signatures in the file as saved, checked.</summary>
    public Task<IReadOnlyList<SignatureCheck>> CheckSignaturesAsync()
    {
        var source = _source;
        return Task.Run(() => SignatureChecker.Check(source));
    }

    /// <summary>
    /// Signs the file on disk with a certificate, as an update added to its end. The document must
    /// be saved first; open it again afterwards to work on the signed file.
    /// </summary>
    /// <exception cref="InvalidOperationException">It can't be signed (the message says why).</exception>
    public async Task SignWithCertificateAsync(SignRequest request)
    {
        if (CantSignReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        if (Path == null || Undo.IsDirty)
        {
            throw new InvalidOperationException("Save the file before signing it.");
        }

        var (source, read, path) = (_source, _read, Path);
        var signed = await Task.Run(() => CertificateSigner.Sign(source, read, request));
        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, signed);
        File.Move(temp, path, overwrite: true);
    }
}
