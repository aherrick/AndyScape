using System.Security;
using Microsoft.Win32;

namespace AndyScape.Services;

/// <summary>
/// Whether Windows starts AndyScape at sign-in: a value under this user's Run key, so it needs no administrator. After
/// the exe moves, turn it off and on again.
/// </summary>
/// <param name="dryRun">Changes nothing in Windows.</param>
public sealed class StartupService(bool dryRun)
{
    // Left with the settings when AndyScape is uninstalled while this is on.
    private const string Note = "starts-with-windows";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "AndyScape";

    // Where Task Manager and Settings note that the user switched an app off there. An odd first byte means off.
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private bool _dryRunValue = true;

    /// <summary>Raised after AndyScape tried to change it, in the window or in the tray menu.</summary>
    public event Action? Changed;

    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public bool IsOn
    {
        get
        {
            if (dryRun)
            {
                return _dryRunValue;
            }

            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return IsOurs && !(approved?.GetValue(Name) is byte[] and [var state, ..] && state % 2 == 1);
        }
    }

    /// <summary>The entry starts this copy, and not another one somewhere else.</summary>
    private static bool IsOurs
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Called by the installer. A new copy starts with Windows. The installer can also replace a copy that's there, and then
    /// this stays as the user left it.
    /// </summary>
    /// <param name="folder">Where the settings are, or would be.</param>
    public void Install(string folder)
    {
        var note = Path.Combine(folder, Note);
        var isBack = File.Exists(note);
        if (isBack || !Directory.Exists(folder))
        {
            TrySet(true);
        }

        if (isBack)
        {
            File.Delete(note);
        }
    }

    /// <summary>Takes this copy out again, when it's uninstalled. The settings stay, and with them whether this was on.</summary>
    /// <param name="folder">Where the settings are.</param>
    public void Uninstall(string folder)
    {
        var wasOn = IsOn;
        if (IsOurs)
        {
            TrySet(false);
        }

        if (wasOn && Directory.Exists(folder))
        {
            File.WriteAllText(Path.Combine(folder, Note), "");
        }
    }

    /// <summary>False if Windows doesn't allow it, as on some work computers.</summary>
    public bool TrySet(bool on)
    {
        var isDone = dryRun || TryWrite(on);
        _dryRunValue = on;
        Changed?.Invoke();
        return isDone;
    }

    private static bool TryWrite(bool on)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(Name, throwOnMissingValue: false);
            if (on)
            {
                run.SetValue(Name, Command);
            }
            else
            {
                run.DeleteValue(Name, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            Log.Write($"Starting with Windows couldn't be changed: {e.Message}");
            return false;
        }
    }
}
