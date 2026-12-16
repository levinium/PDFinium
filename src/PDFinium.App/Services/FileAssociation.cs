using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PDFinium.App.Services;

/// <summary>
/// Windows: offers PDFinium for .pdf files ("Open with", and a choice under Settings, Default
/// apps) for the current user. Written by the installer's hooks and removed on uninstall.
/// Windows does not let an app make itself the default; the user picks it. macOS gets the same
/// from the app bundle's Info.plist (see the Packages workflow).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class FileAssociation
{
    private const string ProgId = "PDFinium.Document";
    private const string Classes = @"Software\Classes\";
    private const string Capabilities = @"Software\PDFinium\Capabilities";

    public static void Register()
    {
        var exe = LauncherPath();
        var open = $"\"{exe}\" \"%1\"";

        using (var prog = Registry.CurrentUser.CreateSubKey(Classes + ProgId))
        {
            prog.SetValue("", "PDF Document");
            using var icon = prog.CreateSubKey("DefaultIcon");
            icon.SetValue("", exe + ",0");
            using var command = prog.CreateSubKey(@"shell\open\command");
            command.SetValue("", open);
        }

        using (var openWith = Registry.CurrentUser.CreateSubKey(Classes + @".pdf\OpenWithProgids"))
        {
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        using (var app = Registry.CurrentUser.CreateSubKey(Classes + @"Applications\PDFinium.exe"))
        {
            app.SetValue("FriendlyAppName", "PDFinium");
            using var types = app.CreateSubKey("SupportedTypes");
            types.SetValue(".pdf", "");
            using var command = app.CreateSubKey(@"shell\open\command");
            command.SetValue("", open);
        }

        using (var caps = Registry.CurrentUser.CreateSubKey(Capabilities))
        {
            caps.SetValue("ApplicationName", "PDFinium");
            caps.SetValue("ApplicationDescription", "View PDFs and build fillable forms.");
            using var assoc = caps.CreateSubKey("FileAssociations");
            assoc.SetValue(".pdf", ProgId);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
        {
            registered.SetValue("PDFinium", Capabilities);
        }

        Notify();
    }

    /// <summary>Whether a file type's program is PDFinium: its own type, or chosen as an app under Open with.</summary>
    public static bool IsOurs(string progId) =>
        progId.Equals(ProgId, StringComparison.OrdinalIgnoreCase) || progId.Equals(@"Applications\PDFinium.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>An installed copy: the launcher sits beside the updater, a folder above this version.</summary>
    public static bool IsInstalled()
    {
        var launcher = LauncherPath();
        return File.Exists(Path.Combine(Path.GetDirectoryName(launcher) ?? "", "Update.exe"));
    }

    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(Classes + @"Applications\PDFinium.exe", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\PDFinium", throwOnMissingSubKey: false);
        using (var openWith = Registry.CurrentUser.OpenSubKey(Classes + @".pdf\OpenWithProgids", writable: true))
        {
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        }

        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
        {
            registered?.DeleteValue("PDFinium", throwOnMissingValue: false);
        }

        Notify();
    }

    /// <summary>
    /// The installed launcher, which stays put across updates (each version lives in its own
    /// folder beside it); the running program when there is none.
    /// </summary>
    private static string LauncherPath()
    {
        var running = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PDFinium.exe");
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(running.TrimEnd(Path.DirectorySeparatorChar)));
        var launcher = folder == null ? null : Path.Combine(folder, "PDFinium.exe");
        return launcher != null && File.Exists(launcher) ? launcher : running;
    }

    /// <summary>Tells Explorer the associations changed, so icons and menus refresh now.</summary>
    private static void Notify() => SHChangeNotify(0x08000000, 0, 0, 0);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
