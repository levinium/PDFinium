using PDFinium.Core.Annotations;

namespace PDFinium.Core.Signatures;

/// <summary>A signature kept on this computer.</summary>
public sealed record SavedSignature(string Path, ImageData Image);

/// <summary>
/// Signatures kept between runs, as PNG files in one folder on this computer (never in a
/// document until placed). Newest first.
/// </summary>
public sealed class SignatureStore(string folder)
{
    /// <summary>The most kept at once; saving another drops the oldest.</summary>
    public const int Max = 8;

    public string Folder { get; } = folder;

    public IReadOnlyList<SavedSignature> List()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        var list = new List<SavedSignature>();
        foreach (var file in new DirectoryInfo(Folder).GetFiles("signature-*.png").OrderByDescending(f => f.Name, StringComparer.Ordinal))
        {
            try
            {
                list.Add(new SavedSignature(file.FullName, SignatureArt.FromPng(File.ReadAllBytes(file.FullName))));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // A file that can't be read is skipped, not fatal.
            }
        }

        return list;
    }

    /// <summary>Keeps a signature; returns where.</summary>
    public string Save(ImageData image)
    {
        Directory.CreateDirectory(Folder);
        var path = System.IO.Path.Combine(Folder, $"signature-{DateTime.UtcNow:yyyyMMddHHmmssfff}.png");
        File.WriteAllBytes(path, SignatureArt.Png(image));
        foreach (var old in new DirectoryInfo(Folder).GetFiles("signature-*.png").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(Max))
        {
            old.Delete();
        }

        return path;
    }

    public void Delete(SavedSignature signature)
    {
        if (string.Equals(System.IO.Path.GetDirectoryName(signature.Path), System.IO.Path.GetFullPath(Folder).TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(signature.Path);
        }
    }
}
