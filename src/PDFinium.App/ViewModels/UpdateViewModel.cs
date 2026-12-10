using System.Reflection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.App.Services;
using Velopack;

namespace PDFinium.App.ViewModels;

/// <summary>
/// Updates: checks when the app opens, every few hours and on File, Check for updates; downloads
/// in the background and then offers a restart. Only installed copies update: a development build
/// or an unpacked folder says so and does nothing.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private const string Repository = "https://github.com/levinium/PDFinium";
    private const string Feed = "https://raw.githubusercontent.com/levinium/PDFinium/updates/";
    private static readonly TimeSpan Every = TimeSpan.FromHours(4);

    private readonly Func<Task<bool>> _closeAll;
    private UpdateManager? _manager;
    private UpdateInfo? _ready;
    private Task? _running;

    /// <param name="closeAll">Closes every document, asking about unsaved changes; false if the user cancelled.</param>
    public UpdateViewModel(Func<Task<bool>> closeAll)
    {
        _closeAll = closeAll;
        Version = RunningVersion();
    }

    public string Version { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsInstalled { get; private set; }

    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsReady { get; private set; }

    /// <summary>The downloaded version, for the button that installs it ("" until one is ready).</summary>
    [ObservableProperty]
    public partial string ReadyVersion { get; private set; } = "";

    /// <summary>Exposed for the UI check: as if a download had finished.</summary>
    internal void ShowReadyForCheck(string version)
    {
        Text = $"Version {version} is ready.";
        ReadyVersion = version;
        IsReady = true;
    }

    public void Start()
    {
        try
        {
            var manager = new UpdateManager(new ReleaseFeedSource(Repository, Feed));
            if (!manager.IsInstalled)
            {
                Text = "Updates work in installed copies only.";
                return;
            }

            _manager = manager;
            IsInstalled = true;
        }
        catch (Exception)
        {
            Text = "Updates work in installed copies only.";
            return;
        }

        _ = LoopAsync();
    }

    [RelayCommand(CanExecute = nameof(IsInstalled))]
    private Task Check() => CheckNowAsync();

    [RelayCommand]
    private async Task Restart()
    {
        if (_manager is { } manager && _ready is { } update && await _closeAll())
        {
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
        }
    }

    /// <summary>The version this build was given (a release's tag), without the commit suffix.</summary>
    private static string RunningVersion()
    {
        var version = typeof(UpdateViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+');
        return plus < 0 ? version : version[..plus];
    }

    private async Task LoopAsync()
    {
        while (!IsReady)
        {
            await CheckNowAsync();
            await Task.Delay(Every);
        }
    }

    private Task CheckNowAsync()
    {
        if (_running is { IsCompleted: false })
        {
            return _running;
        }

        return _running = CheckAsync();
    }

    private async Task CheckAsync()
    {
        if (_manager is not { } manager || IsReady)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => Text = "Checking for updates…");
        try
        {
            if (await manager.CheckForUpdatesAsync() is not { } update)
            {
                Dispatcher.UIThread.Post(() => Text = $"Up to date (checked {DateTime.Now:t}).");
                return;
            }

            var version = update.TargetFullRelease.Version.ToString();
            Dispatcher.UIThread.Post(() => Text = $"Downloading version {version}…");
            await manager.DownloadUpdatesAsync(update);
            Dispatcher.UIThread.Post(() =>
            {
                _ready = update;
                Text = $"Version {version} is ready.";
                ReadyVersion = version;
                IsReady = true;
            });
        }
        catch (Exception)
        {
            // Offline, rate-limited or GitHub unreachable: say so; the timer tries again later.
            Dispatcher.UIThread.Post(() => Text = $"Couldn't check for updates (tried {DateTime.Now:t}).");
        }
    }
}
