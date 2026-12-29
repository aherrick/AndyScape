using System.Runtime.InteropServices;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace AndyScape.Services;

/// <summary>
/// Updates an installed copy from the GitHub releases, only when the user asks. A copy run from a build isn't installed,
/// so it never updates.
/// </summary>
public static partial class Updates
{
    /// <summary>The project on GitHub, where the releases are.</summary>
    public const string Repository = "https://github.com/aherrick/AndyScape";

    /// <summary>
    /// Looks for a newer version, offers it and downloads it. True once it's ready: the app then has to exit, since the
    /// installer waits for that. It starts the new version afterwards. The user asked, so whatever comes of it is a message
    /// box: "do not disturb" would hold back a notification, and it would look as if nothing happened.
    /// </summary>
    public static async Task<bool> TryUpdateAsync(Action<string> notify)
    {
        try
        {
            // Reads only the newest release, through GitHub's link to it. Velopack's own GitHub source reads the 10 newest.
            var manager = VelopackLocator.IsCurrentSet ? new UpdateManager(new SimpleWebSource($"{Repository}/releases/latest/download/")) : null;
            if (manager is not { IsInstalled: true, CurrentVersion: { } current })
            {
                Show("Only an installed copy updates itself. This one runs from a build.");
                return false;
            }

            if (await manager.CheckForUpdatesAsync() is not { TargetFullRelease: var release } found)
            {
                Show($"AndyScape {current} is up to date.");
                return false;
            }

            if (!Ask($"AndyScape {release.Version} is available. You have {current}.\n\nDownload and install it now? AndyScape restarts to finish."))
            {
                return false;
            }

            notify($"Downloading {release.Version}. AndyScape restarts when it’s done.");
            await manager.DownloadUpdatesAsync(found);
            manager.WaitExitThenApplyUpdates(release, silent: true, restart: true, ["--tray"]);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever went wrong, the version that's running still works.
            Log.Write($"The update failed: {e}");
            Show($"AndyScape couldn’t update. {e.Message}");
            return false;
        }
    }

    private static bool Ask(string question)
    {
        const uint yesNo = 0x4;
        const int yes = 6;
        return Show(question, yesNo) == yes;
    }

    private static int Show(string message, uint buttons = 0)
    {
        const uint information = 0x40, setForeground = 0x10000, topmost = 0x40000;
        return MessageBox(0, message, "AndyScape", buttons | information | setForeground | topmost);
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);
}
