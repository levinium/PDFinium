using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PDFinium.App.Services;

/// <summary>
/// Whether PDFinium opens PDFs when they are double-clicked, and making it so. Windows doesn't
/// let an app make itself the default: it opens PDFinium's page in Settings, Default apps, where
/// one click does it. macOS asks the user to confirm; Linux does it straight away.
/// </summary>
public static partial class DefaultPdfApp
{
    /// <summary>Whether this copy can offer it: an installed copy (Windows, Linux) or an app bundle (macOS).</summary>
    public static bool CanOffer()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return FileAssociation.IsInstalled();
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacBundleId() != null;
            }

            return OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } && RunXdgMime("--version") != null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>Whether PDFs open in PDFinium now. False when it can't tell.</summary>
    public static bool IsDefault()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsIsDefault();
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacIsDefault();
            }

            return OperatingSystem.IsLinux() && RunXdgMime("query", "default", "application/pdf")?.Trim() == LinuxDesktopFile;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes PDFinium the default, or opens the place where the user does: true if it is the
    /// default now (Windows always answers false: the user finishes it in Settings).
    /// </summary>
    public static bool MakeDefault()
    {
        if (OperatingSystem.IsWindows())
        {
            FileAssociation.Register();
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=PDFinium") { UseShellExecute = true })?.Dispose();
            return false;
        }

        if (OperatingSystem.IsMacOS())
        {
            MacMakeDefault();
            return MacIsDefault();
        }

        if (OperatingSystem.IsLinux())
        {
            LinuxRegister();
            RunXdgMime("default", LinuxDesktopFile, "application/pdf");
            return IsDefault();
        }

        return false;
    }

    // ---- Windows --------------------------------------------------------------------------

    /// <summary>Asks Windows which program opens a .pdf, as Explorer does: the keys it keeps the choice under differ between versions.</summary>
    [SupportedOSPlatform("windows")]
    private static bool WindowsIsDefault()
    {
        const int ProgIdString = 20; // ASSOCSTR_PROGID
        var buffer = new char[512];
        var size = (uint)buffer.Length;
        return AssocQueryStringW(0, ProgIdString, ".pdf", "open", buffer, ref size) == 0
            && FileAssociation.IsOurs(new string(buffer, 0, Math.Max(0, (int)size - 1)));
    }

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AssocQueryStringW(int flags, int kind, string assoc, string extra, [Out] char[] output, ref uint size);

    // ---- macOS ----------------------------------------------------------------------------

    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint RolesAll = 0xFFFFFFFF;
    private const uint Utf8 = 0x08000100;

    [LibraryImport(CoreServices)]
    private static partial IntPtr LSCopyDefaultRoleHandlerForContentType(IntPtr contentType, uint role);

    [LibraryImport(CoreServices)]
    private static partial int LSSetDefaultRoleHandlerForContentType(IntPtr contentType, uint role, IntPtr handler);

    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);

    [LibraryImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr value);

    [LibraryImport(CoreFoundation)]
    private static partial IntPtr CFBundleGetMainBundle();

    [LibraryImport(CoreFoundation)]
    private static partial IntPtr CFBundleGetIdentifier(IntPtr bundle);

    /// <summary>The app bundle's identifier; null when not running from a bundle (a development build).</summary>
    private static string? MacBundleId()
    {
        var bundle = CFBundleGetMainBundle();
        return bundle == IntPtr.Zero ? null : MacText(CFBundleGetIdentifier(bundle)) is { Length: > 0 } id && id.Contains('.') ? id : null;
    }

    private static string? MacText(IntPtr text)
    {
        if (text == IntPtr.Zero)
        {
            return null;
        }

        var buffer = new byte[512];
        return CFStringGetCString(text, buffer, buffer.Length, Utf8) ? System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0) is var end and >= 0 ? end : buffer.Length) : null;
    }

    private static bool MacIsDefault()
    {
        var pdf = CFStringCreateWithCString(IntPtr.Zero, "com.adobe.pdf", Utf8);
        try
        {
            var handler = LSCopyDefaultRoleHandlerForContentType(pdf, RolesAll);
            try
            {
                return MacText(handler) is { } id && string.Equals(id, MacBundleId(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                if (handler != IntPtr.Zero)
                {
                    CFRelease(handler);
                }
            }
        }
        finally
        {
            CFRelease(pdf);
        }
    }

    private static void MacMakeDefault()
    {
        if (MacBundleId() is not { } id)
        {
            return;
        }

        var pdf = CFStringCreateWithCString(IntPtr.Zero, "com.adobe.pdf", Utf8);
        var handler = CFStringCreateWithCString(IntPtr.Zero, id, Utf8);
        try
        {
            LSSetDefaultRoleHandlerForContentType(pdf, RolesAll, handler);
        }
        finally
        {
            CFRelease(handler);
            CFRelease(pdf);
        }
    }

    // ---- Linux ----------------------------------------------------------------------------

    private const string LinuxDesktopFile = "pdfinium.desktop";

    /// <summary>A menu entry for the AppImage that opens PDFs, so the desktop can offer it.</summary>
    private static void LinuxRegister()
    {
        var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (string.IsNullOrEmpty(appImage))
        {
            return;
        }

        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var folder = Path.Combine(data, "applications");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, LinuxDesktopFile), string.Join('\n',
            "[Desktop Entry]",
            "Type=Application",
            "Name=PDFinium",
            "Comment=View PDFs and build fillable forms",
            $"Exec=\"{appImage.Replace("\"", "\\\"")}\" %f",
            "Icon=pdfinium",
            "Terminal=false",
            "Categories=Office;Viewer;",
            "MimeType=application/pdf;",
            ""));
        Run("update-desktop-database", folder);
    }

    private static string? RunXdgMime(params string[] args) => Run("xdg-mime", args);

    /// <summary>Runs a helper and returns what it printed; null if it isn't there or failed.</summary>
    private static string? Run(string program, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start);
            if (process == null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill();
                return null;
            }

            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
