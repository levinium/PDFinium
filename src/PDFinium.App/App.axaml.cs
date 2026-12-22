using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PDFinium.App.Services;
using PDFinium.App.ViewModels;

namespace PDFinium.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        AccessibleNames.Install();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = AppSettings.Load();
            var window = new MainWindow();
            var model = new MainViewModel(window, settings);
            window.DataContext = model;
            window.ApplyTheme(settings.Theme);
            WindowFit.Start();
            WindowFit.BeforeOpen(window);
            desktop.MainWindow = window;

            // Last chance for an error no screen caught: it's logged and said in the status bar,
            // and the app keeps running with the user's work intact.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Program.WriteCrashLog(e.Exception);
                model.Status = "Something went wrong: " + e.Exception.Message;
                e.Handled = true;
            };

            var files = desktop.Args ?? [];
            window.Opened += async (_, _) =>
            {
                await model.OfferRecoveryAsync();
                foreach (var file in files.Where(f => !f.StartsWith('-')))
                {
                    await model.OpenPathAsync(file);
                }

                model.Update.Start();

                // Files from later launches (double-clicking another PDF) open here as tabs.
                SingleInstance.Listen(paths => Dispatcher.UIThread.Post(async () =>
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }

                    window.Activate();
                    foreach (var path in paths)
                    {
                        await model.OpenPathAsync(path);
                    }
                }));
            };

            // macOS hands files over through activation rather than the command line.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += async (_, e) =>
                {
                    if (e is FileActivatedEventArgs opened)
                    {
                        foreach (var item in opened.Files)
                        {
                            if (item.TryGetLocalPath() is { } path)
                            {
                                await model.OpenPathAsync(path);
                            }
                        }
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
