using AndyScape.Services;
using Windows.System;

namespace AndyScape.ViewModels;

/// <summary>Runs things away from the UI thread. What fails goes to the log, since there's nobody left to catch it.</summary>
public static class Work
{
    public static Task Run(Func<Task> work) => Task.Run(async () =>
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Write(e.ToString());
        }
    });

    /// <summary>Opens a page in the browser, or a page of Windows Settings.</summary>
    public static void Open(Uri? page)
    {
        if (page is not null)
        {
            _ = Run(async () => await Launcher.LaunchUriAsync(page));
        }
    }

    /// <summary>Opens an address a photo source sent. It's only ever opened as a web page.</summary>
    public static void OpenPage(string? url) => Open(WebPage(url));

    public static Uri? WebPage(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? page : null;

    public static void OpenBackgroundSettings() => Open(new Uri("ms-settings:personalization-background"));
}
