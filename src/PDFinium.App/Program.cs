using Avalonia;
using PDFinium.App.Services;
using Velopack;

namespace PDFinium.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // First: the installer runs the app briefly with its own arguments for these hooks.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            AddWindowsHooks(velopack);
        }

        velopack.Run();

        // The release jobs' check of a package: no window, no single-instance hand-off.
        if (args is ["--self-check", var report])
        {
            Environment.Exit(SelfCheck.Run(report));
        }

        // The update test's check of an installed copy, against a test server named here only.
        if (args is ["--self-check-update", var repository, var feed, var updateReport])
        {
            Environment.Exit(SelfCheck.RunUpdate(repository, feed, updateReport));
        }

        // A second launch hands its files to the window already open.
        if (SingleInstance.TryForward(args))
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Install and update offer PDFinium for .pdf files; uninstall takes that back.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AddWindowsHooks(VelopackApp velopack) => velopack
        .OnAfterInstallFastCallback(_ => FileAssociation.Register())
        .OnAfterUpdateFastCallback(_ => FileAssociation.Register())
        .OnBeforeUninstallFastCallback(_ => FileAssociation.Unregister());

    // Named exactly this because Avalonia's XAML previewer looks it up by convention.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>Keeps a crash's stack trace under the app-data folder so it can be diagnosed. No document content.</summary>
    internal static void WriteCrashLog(object exception)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            File.WriteAllText(Path.Combine(AppPaths.Logs, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt"),
                $"PDFinium {typeof(Program).Assembly.GetName().Version} on {Environment.OSVersion}{Environment.NewLine}{exception}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Crashing anyway; nothing more to do.
        }
    }
}
