using PDFinium.Core.Pdf;

namespace PDFinium.Core;

/// <summary>
/// How much smaller a copy came out. For a target size: whether it fits, and the picture
/// resolution used (null when pictures were kept as they are).
/// </summary>
public sealed record ShrinkReport(long Before, long After, int Pictures, bool? Fits = null, int? PictureDpi = null);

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
        (byte[] Bytes, int Pictures) Attempt(ShrinkOptions o)
        {
            var shrunk = Compactor.Shrink(plain, o);
            using var source = PdfSource.Open(shrunk.Bytes);
            return (SecurityToWrite(source) is { } security ? PdfRewriter.Encrypted(source, security) : shrunk.Bytes, shrunk.Pictures);
        }

        ShrinkReport report;
        byte[] bytes;
        if (options.TargetBytes is { } target)
        {
            // Finest first. Sizes fall as the steps go down, so a binary search finds the finest
            // step that fits in a few tries; when none fits, the smallest is kept.
            var attempts = new Dictionary<int, (byte[] Bytes, int Pictures)>();
            async Task<(byte[] Bytes, int Pictures)> At(int step) =>
                attempts.TryGetValue(step, out var done) ? done : attempts[step] = await Task.Run(() => Attempt(TargetSteps[step]));
            var (low, high, best) = (0, TargetSteps.Length - 1, -1);
            while (low <= high)
            {
                var middle = (low + high) / 2;
                if ((await At(middle)).Bytes.LongLength <= target)
                {
                    (best, high) = (middle, middle - 1);
                }
                else
                {
                    low = middle + 1;
                }
            }

            var chosen = best >= 0 ? best : TargetSteps.Length - 1;
            var (picked, pictures) = await At(chosen);
            bytes = picked;
            report = new ShrinkReport(before, bytes.LongLength, pictures, best >= 0, TargetSteps[chosen].PictureDpi);
        }
        else
        {
            var (made, pictures) = await Task.Run(() => Attempt(options));
            bytes = made;
            report = new ShrinkReport(before, bytes.LongLength, pictures);
        }

        var temp = path + ".pdfinium-saving";
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return report;
    }

    /// <summary>The settings tried for a target size, finest first.</summary>
    private static readonly ShrinkOptions[] TargetSteps =
    [
        new(null), new(200, 80), new(150, 75), new(120, 70), new(100, 65), new(85, 60), new(72, 50), new(60, 40), new(50, 35),
    ];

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
