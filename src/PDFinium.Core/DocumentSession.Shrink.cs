using PDFinium.Core.Pdf;

namespace PDFinium.Core;

/// <summary>How much smaller a copy came out.</summary>
public sealed record ShrinkReport(long Before, long After, int Pictures);

/// <summary>Smaller copies: the document as it is now, written compactly to another file.</summary>
public sealed partial class DocumentSession
{
    /// <summary>
    /// Writes the document as it is now, made smaller, to <paramref name="path"/> (protected as it
    /// would be saved). This document stays on its own file.
    /// </summary>
    public async Task<ShrinkReport> SaveSmallerCopyAsync(string path, ShrinkOptions options)
    {
        if (_securityProblem != null)
        {
            throw new InvalidOperationException(_securityProblem);
        }

        if (IsChangeLimited)
        {
            throw new InvalidOperationException("The owner of this file doesn't allow it to be changed. Enter its permissions password on the Protect tab first.");
        }

        var plain = await Task.Run(Build);
        var before = Path != null && File.Exists(Path) && !Undo.IsDirty ? new FileInfo(Path).Length : plain.LongLength;
        var shrunk = await Task.Run(() => Compactor.Shrink(plain, options));
        var bytes = shrunk.Bytes;
        using (var source = PdfSource.Open(bytes))
        {
            if (SecurityToWrite(source) is { } security)
            {
                bytes = await Task.Run(() => PdfRewriter.Encrypted(source, security));
            }
        }

        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return new ShrinkReport(before, bytes.LongLength, shrunk.Pictures);
    }

    /// <summary>
    /// Writes the document as it is now to <paramref name="path"/> without what it carries out of
    /// sight (see <see cref="Sanitizer"/>), protected as it would be saved. This document stays on
    /// its own file. Returns what was found and taken out.
    /// </summary>
    public async Task<IReadOnlyList<string>> SaveSanitizedCopyAsync(string path, SanitizeParts parts)
    {
        if (_securityProblem != null)
        {
            throw new InvalidOperationException(_securityProblem);
        }

        if (IsChangeLimited)
        {
            throw new InvalidOperationException("The owner of this file doesn't allow it to be changed. Enter its permissions password on the Protect tab first.");
        }

        var plain = await Task.Run(Build);
        var cleaned = await Task.Run(() => Sanitizer.Clean(plain, parts));
        var removed = cleaned.Removed.ToList();
        if (Versions(plain) > 1)
        {
            removed.Add("Earlier saved versions");
        }

        var bytes = cleaned.Bytes;
        using (var source = PdfSource.Open(bytes))
        {
            if (SecurityToWrite(source) is { } security)
            {
                bytes = await Task.Run(() => PdfRewriter.Encrypted(source, security));
            }
        }

        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return removed;
    }

    /// <summary>How many times the file was saved: each save ends with its own %%EOF.</summary>
    private static int Versions(byte[] bytes)
    {
        var (count, from) = (0, 0);
        for (int found; (found = bytes.AsSpan(from).IndexOf("%%EOF"u8)) >= 0; from += found + 5)
        {
            count++;
        }

        return count;
    }
}
