using System.Drawing;
using AndyScape.Providers;
using AndyScape.Services;
using AndyScape.ViewModels;
using AndyScape.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Windows.Networking.Connectivity;

namespace AndyScape;

/// <summary>Puts the parts together and passes on what Windows reports. The windows only open when asked for.</summary>
public partial class App : Application
{
    private const int WindowImageWidth = 740;
    private const int FlyoutImageWidth = 340;

    private readonly EventWaitHandle _show;
    private readonly bool _tray;
    private readonly bool _dryRun;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private RotationService? _rotation;
    private IWallpaperService? _wallpaper;
    private LocalPhotos? _own;
    private SourceLists? _sources;
    private SourceChecker? _checker;
    private PhotoHistory? _history;
    private StartupService? _startup;
    private Updates? _updates;
    private TrayService? _trayIcon;
    private MainWindow? _window;
    private FlyoutWindow? _flyout;
    private bool _isQuitting;

    public App(EventWaitHandle show, bool tray, bool dryRun)
    {
        _show = show;
        _tray = tray;
        _dryRun = dryRun;
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) => Log.Write($"Unhandled: {e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var folder = _dryRun ? Path.Combine(Path.GetTempPath(), "AndyScape-dry-run") : Program.Folder;
        Log.Open(folder);
        var store = new SettingsService(folder);
        var http = Web.CreateClient();
        IPhotoProvider[] providers = [new CommonsProvider(http), new NasaProvider(http), new LibraryOfCongressProvider(http), new WordPressProvider(http), new FeedProvider(http)];
        _own = new LocalPhotos();
        _startup = new StartupService(_dryRun);
        _sources = new SourceLists(store.Settings, ShippedSources.All, providers, Path.Combine(folder, "Cache", "Sources"), TimeProvider.System);
        var picker = new PhotoPicker(store.Settings, _sources, _own);
        var cache = new ImageCacheService(http, Path.Combine(folder, "Cache", "Images"));
        _checker = new SourceChecker(_sources, cache);
        _wallpaper = _dryRun ? new DryRunWallpaper() : new WallpaperService();
        _history = new PhotoHistory(store, TimeProvider.System);
        _rotation = new RotationService(store, picker, cache, _own, _history, _wallpaper, TimeProvider.System);

        _updates = new Updates(store, (title, text) => _trayIcon!.Notify(title, text), Quit);
        _trayIcon = new TrayService(new RotationViewModel(_rotation), _startup, _updates, ToggleFlyout, ShowWindow, ShowSources, ShowHistory, Quit);
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => _dispatcher.TryEnqueue(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        _wallpaper.Changed += OnDesktopChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.TimeChanged += OnTimeChanged;
        NetworkInformation.NetworkStatusChanged += OnNetworkChanged;

        if (!_tray)
        {
            ShowWindow();
        }

        Work.Run(_rotation.InitializeAsync);
        if (!_dryRun)
        {
            _ = _updates.WatchAsync();
        }
    }

    private void ShowWindow() => OpenWindow(_ => { });

    private void ShowSources() => OpenWindow(w => w.ShowSources());

    private void ShowHistory() => OpenWindow(w => w.ShowHistory());

    private void OpenWindow(Action<MainWindow> turnTo)
    {
        // The window wouldn't close while there's a menu.
        _trayIcon!.CloseMenu();
        _flyout?.Hide();
        _window ??= new MainWindow(
            new RotationViewModel(_rotation!, WindowImageWidth),
            new SettingsViewModel(_rotation!, _sources!, _own!, _startup!),
            _updates!,
            () => new SourcesViewModel(_rotation!, _sources!, _checker!),
            () => new HistoryViewModel(_rotation!, _history!));
        turnTo(_window);
        _window.Open();
    }

    private void ToggleFlyout(Point icon)
    {
        _flyout ??= new FlyoutWindow(new RotationViewModel(_rotation!, FlyoutImageWidth), ShowWindow, ShowHistory, Quit);
        _flyout.Toggle(icon);
    }

    /// <summary>
    /// Ends the app once the click that asked for it is over. With several windows left, WinUI often crashes on its way out,
    /// so they're closed first.
    /// </summary>
    private void Quit()
    {
        if (_isQuitting)
        {
            return;
        }

        _isQuitting = true;
        _dispatcher.TryEnqueue(() =>
        {
            _wallpaper?.Changed -= OnDesktopChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.TimeChanged -= OnTimeChanged;
            NetworkInformation.NetworkStatusChanged -= OnNetworkChanged;
            _trayIcon?.Dispose();
            _rotation?.Dispose();
            _own?.Dispose();
            _flyout?.Close();
            _window?.Close();
            Exit();
        });
    }

    private void OnDesktopChanged() => Work.Run(_rotation!.DesktopChangedAsync);

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            Work.Run(_rotation!.WakeAsync);
        }
    }

    // Many laptops wake without saying so, but everyone unlocks.
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            Work.Run(_rotation!.WakeAsync);
        }
    }

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        // The time zone may be another one now.
        TimeZoneInfo.ClearCachedData();
        Work.Run(_rotation!.WakeAsync);
    }

    private void OnNetworkChanged(object sender)
    {
        if (Network.IsOnline)
        {
            // Windows says so a moment before addresses can be looked up.
            Work.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                await _rotation!.ReconnectedAsync();
            });
        }
    }
}
