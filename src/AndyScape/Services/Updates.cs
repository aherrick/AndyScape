using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace AndyScape.Services;

/// <summary>
/// Updates an installed copy from the GitHub releases. It finds out about a new version by itself, but only installs one when
/// the user asks. A copy run from a build isn't installed, so it does neither.
/// </summary>
/// <param name="store">Remembers which version the user didn't want.</param>
/// <param name="notify">Shows a notification with a title and a text.</param>
/// <param name="quit">Ends the app, which the installer waits for.</param>
public sealed partial class Updates(SettingsService store, Action<string, string> notify, Action quit) : ObservableObject
{
    /// <summary>The project on GitHub, where the releases are.</summary>
    public const string Repository = "https://github.com/aherrick/AndyScape";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromHours(1);
    private static readonly TimeSpan AfterSuccess = TimeSpan.FromDays(1);

    // Reads only the newest release, through GitHub's link to it. Velopack's own GitHub source reads the 10 newest.
    private readonly UpdateManager? _manager = VelopackLocator.IsCurrentSet ? new(new SimpleWebSource($"{Repository}/releases/latest/download/")) : null;

    /// <summary>The version that's running, such as 1.0.7.</summary>
    public string Version { get; } = typeof(Updates).Assembly.GetName().Version!.ToString(3);

    /// <summary>The newest version, once it's known that this copy is older.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNew), nameof(Name))]
    public partial string? NewVersion { get; private set; }

    public bool HasNew => NewVersion is not null;

    /// <summary>What to call the update in the tray menu and the window.</summary>
    public string Name => HasNew ? $"Update to {NewVersion}" : "Check for updates";

    /// <summary>
    /// Looks for a new version once a day, for as long as the app runs, and tells the user until they've said yes or no. One
    /// notification is easily missed: it's gone after a few seconds, and Windows drops it while "do not disturb" is on, as during
    /// games. For the same reason this waits until someone's there.
    /// </summary>
    public async Task WatchAsync()
    {
        // This goes by the clock, since a longer delay wouldn't count the time the PC sleeps.
        var next = DateTime.UtcNow;
        while (_manager?.IsInstalled == true)
        {
            await Task.Delay(Minute);
            if (DateTime.UtcNow < next || IsAway())
            {
                continue;
            }

            try
            {
                await LookAsync();
                next = DateTime.UtcNow + AfterSuccess;
                if (HasNew && NewVersion != store.Settings.DeclinedVersion)
                {
                    notify($"Version {NewVersion} is out", "Click here to install it.");
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Most likely there's no internet right now.
                Log.Write($"Couldn't look for a new version: {e.Message}");
                next = DateTime.UtcNow + AfterFailure;
            }
        }
    }

    /// <summary>
    /// Looks for a newer version, offers it, installs it and starts it. The user asked, so whatever comes of it is a message
    /// box: "do not disturb" would hold back a notification, and it would look as if nothing happened.
    /// </summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
        try
        {
            if (_manager is not { IsInstalled: true, CurrentVersion: { } current })
            {
                await ShowAsync("Only an installed copy updates itself. This one runs from a build.");
                return;
            }

            if (await LookAsync() is not { TargetFullRelease: var release } found)
            {
                await ShowAsync($"AndyScape {current} is up to date.");
                return;
            }

            if (!await AskAsync($"AndyScape {release.Version} is available. You have {current}.\n\nDownload and install it now? AndyScape restarts to finish."))
            {
                store.Settings.DeclinedVersion = NewVersion;
                store.SaveSettings();
                return;
            }

            notify($"Downloading {release.Version}", "AndyScape restarts when it’s done.");
            await Task.Run(() => _manager.DownloadUpdatesAsync(found));
            _manager.WaitExitThenApplyUpdates(release, silent: true, restart: true, ["--tray"]);
            quit();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever went wrong, the version that's running still works.
            Log.Write($"The update failed: {e}");
            await ShowAsync($"AndyScape couldn’t update. {e.Message}");
        }
    }

    private async Task<UpdateInfo?> LookAsync()
    {
        var found = await Task.Run(_manager!.CheckForUpdatesAsync);
        NewVersion = found?.TargetFullRelease.Version.ToString();
        return found;
    }

    /// <summary>Whether the mouse and keyboard weren't touched for a minute.</summary>
    private static bool IsAway()
    {
        var last = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref last) && Environment.TickCount - last.Time > Minute.TotalMilliseconds;
    }

    private static async Task<bool> AskAsync(string question)
    {
        const uint yesNo = 0x4;
        const int yes = 6;
        return await ShowAsync(question, yesNo) == yes;
    }

    /// <summary>Shows a message box, away from the UI thread since that would wait for an answer too.</summary>
    private static Task<int> ShowAsync(string message, uint buttons = 0)
    {
        const uint information = 0x40, setForeground = 0x10000, topmost = 0x40000;
        return Task.Run(() => MessageBox(0, message, "AndyScape", buttons | information | setForeground | topmost));
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInput last);

    /// <summary>When the mouse or keyboard was last used, in milliseconds since Windows started.</summary>
    private struct LastInput
    {
        public int Size;
        public int Time;
    }
}
