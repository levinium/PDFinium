using System.Text.Json;
using System.Text.Json.Serialization;

namespace PDFinium.App.Services;

/// <summary>Where PDFinium keeps its own files: settings, recovery copies, crash logs.</summary>
internal static class AppPaths
{
    public static string Root { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "PDFinium");

    public static string Recovery => Path.Combine(Root, "Recovery");

    public static string Logs => Path.Combine(Root, "logs");
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>Preferences that last between runs. Small, so it is read once and written on change.</summary>
public sealed class AppSettings
{
    public const int MaxRecent = 12;

    public List<string> RecentFiles { get; set; } = [];

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    public bool ShowThumbnails { get; set; } = true;

    public bool ShowProperties { get; set; } = true;

    public bool SnapToFields { get; set; } = true;

    /// <summary>The name new comments carry; empty means the computer's user name.</summary>
    public string CommentAuthor { get; set; } = "";

    /// <summary>Fillable areas tinted, as Acrobat does.</summary>
    public bool HighlightFields { get; set; } = true;

    private static string FilePath => Path.Combine(AppPaths.Root, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Preferences are a convenience; failing to keep them never stops the user.
        }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecent)
        {
            RecentFiles.RemoveRange(MaxRecent, RecentFiles.Count - MaxRecent);
        }

        Save();
    }
}

[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(RecoveryInfo))]
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
internal sealed partial class SettingsJson : JsonSerializerContext;
