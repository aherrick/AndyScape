using System.Runtime.InteropServices;
using AndyScape.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace AndyScape;

public static partial class Program
{
    /// <summary>Where the settings and photos are.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndyScape");

    /// <summary>
    /// Runs one AndyScape per sign-in; starting it again shows the one already running. "--tray" starts without a window,
    /// as Windows does at sign-in. "--dry-run" keeps its own data and never touches the desktop or the startup entry.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        // First, as Velopack requires: its installer runs the app to install, update and uninstall it.
        var startup = new StartupService(dryRun: false);
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => startup.Install(Folder))
            .OnBeforeUninstallFastCallback(_ => startup.Uninstall(Folder))
            .Run();

        var tray = args.Contains("--tray");
        var dryRun = args.Contains("--dry-run");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, dryRun ? @"Local\AndyScape-dry-run" : @"Local\AndyScape", out var isFirst);
        if (!isFirst)
        {
            if (!tray)
            {
                // The user just started this process, so it may put a window in front. It passes that on.
                AllowSetForegroundWindow(-1);
                show.Set();
            }

            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(show, tray, dryRun);
        });
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
