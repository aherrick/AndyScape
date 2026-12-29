using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Windows.Storage;
using Windows.System.UserProfile;

namespace AndyScape.Services;

/// <summary>
/// The desktop background, and the lock screen's. With several virtual desktops it's the one in front, as each has a background
/// of its own.
/// </summary>
public interface IWallpaperService
{
    /// <summary>
    /// Raised when the background may have changed, whoever did it, also by switching virtual desktops. Can come from any
    /// thread.
    /// </summary>
    event Action? Changed;

    /// <summary>The background picture on each display, "" for none. Null when Windows can't say right now.</summary>
    IReadOnlyList<string>? GetPaths();

    /// <summary>The background picture of every virtual desktop, in front or not.</summary>
    IReadOnlyList<string> GetAllPaths();

    /// <summary>Shows a photo on every display. The user's own choice of fit is left alone.</summary>
    void Apply(string path);

    /// <summary>What Windows calls the picture on the lock screen. Null when there's something else, such as Spotlight.</summary>
    string? GetLockScreen();

    /// <summary>Puts a photo on the lock screen. Windows switches Spotlight off for that, but not a slideshow.</summary>
    Task SetLockScreenAsync(string path);
}

/// <summary>The real one. Blocks while Windows works, so call it off the UI thread.</summary>
public sealed partial class WallpaperService : IWallpaperService
{
    private const string Desktops = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops";
    private const string Spotlight = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Slideshow = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Lock Screen";

    // Windows sends no message when the background changes, but writes each change down here.
    private readonly RegistryKey? _notes = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
    private readonly AutoResetEvent _noted = new(false);

    public WallpaperService()
    {
        ThreadPool.RegisterWaitForSingleObject(_noted, (_, _) => Report(), null, Timeout.Infinite, executeOnlyOnce: false);
        Watch();
    }

    public event Action? Changed;

    public IReadOnlyList<string>? GetPaths()
    {
        try
        {
            var desktop = Create();
            List<string> paths = [];
            for (uint i = 0; i < desktop.GetMonitorDevicePathCount(); i++)
            {
                // Displays that were unplugged are still listed, but have no place on the desktop.
                var monitor = desktop.GetMonitorDevicePathAt(i);
                if (desktop.GetMonitorRect(monitor, out _) == 0)
                {
                    paths.Add(desktop.GetWallpaper(monitor) is { Length: > 0 } path ? path : GetDeleted());
                }
            }

            return paths.Count == 0 ? null : [.. paths.Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (COMException e)
        {
            Log.Write($"Windows couldn't say what the background is: {e.Message}");
            return null;
        }
    }

    public IReadOnlyList<string> GetAllPaths()
    {
        using var desktops = Registry.CurrentUser.OpenSubKey(Desktops);
        return [.. (desktops?.GetSubKeyNames() ?? []).Select(id => Registry.GetValue($@"{desktops!.Name}\{id}", "Wallpaper", null)).OfType<string>()];
    }

    public void Apply(string path)
    {
        Create().SetWallpaper(null, path);

        // Windows needs a moment, and reports the old picture until then.
        for (var tries = 0; tries < 100 && GetPaths()?.Contains(path, StringComparer.OrdinalIgnoreCase) == false; tries++)
        {
            Thread.Sleep(50);
        }
    }

    public string? GetLockScreen() =>
        Registry.GetValue(Spotlight, "RotatingLockScreenEnabled", null) is 1 || Registry.GetValue(Slideshow, "SlideshowEnabled", null) is 1
            ? null
            : $"{LockScreen.OriginalImageFile}";

    public async Task SetLockScreenAsync(string path) => await LockScreen.SetImageFileAsync(await StorageFile.GetFileFromPathAsync(path));

    /// <summary>
    /// The background picture if its file was deleted, or "" when there really is no picture. Without the file, some versions
    /// of Windows say every other time that there's none.
    /// </summary>
    private string GetDeleted() => _notes?.GetValue("WallPaper") is string { Length: > 0 } path && !File.Exists(path) ? path : "";

    private void Report()
    {
        Watch();
        Changed?.Invoke();
    }

    // Windows tells once, so it's asked again after every change.
    private void Watch()
    {
        const uint valueSet = 0x4, fromAnyThread = 0x10000000;
        if (_notes is not null && RegNotifyChangeKeyValue(_notes.Handle, false, valueSet | fromAnyThread, _noted.SafeWaitHandle, true) is not 0 and var error)
        {
            Log.Write($"The background can't be watched: error {error}");
        }
    }

    private static IDesktopWallpaper Create()
    {
        const uint localServerOrInProcess = 0x17;
        Marshal.ThrowExceptionForHR(CoCreateInstance(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"), 0, localServerOrInProcess, typeof(IDesktopWallpaper).GUID, out var desktop));
        return desktop;
    }

    [LibraryImport("advapi32.dll")]
    private static partial int RegNotifyChangeKeyValue(SafeRegistryHandle key, [MarshalAs(UnmanagedType.Bool)] bool subkeys, uint what, SafeWaitHandle changed, [MarshalAs(UnmanagedType.Bool)] bool returnAtOnce);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out IDesktopWallpaper instance);
}

// Windows calls these by position, so the order matters and unused ones before the last used must stay.
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
internal partial interface IDesktopWallpaper
{
    void SetWallpaper(string? monitor, string wallpaper);

    string? GetWallpaper(string? monitor);

    string GetMonitorDevicePathAt(uint index);

    uint GetMonitorDevicePathCount();

    [PreserveSig]
    int GetMonitorRect(string monitor, out Rect rect);

    internal struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

/// <summary>Stands in for the desktop with --dry-run: remembers the choice and changes nothing.</summary>
public sealed class DryRunWallpaper : IWallpaperService
{
    private string? _path;
    private string? _lockScreen;

    public event Action? Changed;

    public IReadOnlyList<string>? GetPaths() => _path is null ? null : [_path];

    public IReadOnlyList<string> GetAllPaths() => GetPaths() ?? [];

    public void Apply(string path)
    {
        _path = path;
        Log.Write($"Dry run: the desktop would now show {path}");
        Changed?.Invoke();
    }

    public string? GetLockScreen() => _lockScreen;

    public Task SetLockScreenAsync(string path)
    {
        _lockScreen = path;
        Log.Write($"Dry run: the lock screen would now show {path}");
        return Task.CompletedTask;
    }
}
