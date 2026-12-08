using System.Text.Json;

namespace PDFinium.App.Services;

/// <summary>What a recovery copy is a copy of.</summary>
public sealed class RecoveryInfo
{
    public string Id { get; set; } = "";

    /// <summary>The file the user was editing; null when it had never been saved.</summary>
    public string? OriginalPath { get; set; }

    public DateTime SavedAt { get; set; }
}

/// <summary>
/// Autosave: while a document has unsaved changes, a full copy of it as it would be saved is
/// kept in the app's Recovery folder. A clean save or close deletes it; after a crash the next
/// start offers what is left.
/// </summary>
public static class RecoveryStore
{
    public static void Write(string id, string? originalPath, byte[] bytes)
    {
        Directory.CreateDirectory(AppPaths.Recovery);
        var pdf = Path.Combine(AppPaths.Recovery, id + ".pdf");
        File.WriteAllBytes(pdf + ".tmp", bytes);
        File.Move(pdf + ".tmp", pdf, overwrite: true);
        var info = new RecoveryInfo { Id = id, OriginalPath = originalPath, SavedAt = DateTime.Now };
        File.WriteAllText(Path.Combine(AppPaths.Recovery, id + ".json"), JsonSerializer.Serialize(info, SettingsJson.Default.RecoveryInfo));
    }

    public static void Delete(string id)
    {
        foreach (var ext in new[] { ".pdf", ".json", ".pdf.tmp" })
        {
            var path = Path.Combine(AppPaths.Recovery, id + ext);
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // Tried again on the next save or close.
            }
        }
    }

    public static List<(RecoveryInfo Info, string PdfPath)> List()
    {
        var result = new List<(RecoveryInfo, string)>();
        if (!Directory.Exists(AppPaths.Recovery))
        {
            return result;
        }

        foreach (var json in Directory.GetFiles(AppPaths.Recovery, "*.json"))
        {
            try
            {
                var info = JsonSerializer.Deserialize(File.ReadAllText(json), SettingsJson.Default.RecoveryInfo);
                var pdf = Path.ChangeExtension(json, ".pdf");
                if (info != null && File.Exists(pdf))
                {
                    result.Add((info, pdf));
                }
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                // A copy that can't be read is skipped.
            }
        }

        return [.. result.OrderByDescending(r => r.Item1.SavedAt)];
    }
}
