using AndyScape.Services;
using Microsoft.Win32;

namespace AndyScape.Tests;

/// <summary>The real desktop and startup entry. These change both, so they only run on GitHub's computers.</summary>
public class DesktopTests
{
    [Fact]
    public async Task APhoto_BecomesTheBackground_AndWindowsSaysSo()
    {
        SkipOnYourComputer();
        var file = Path.Combine(Path.GetTempPath(), "AndyScape-test.jpg");
        await File.WriteAllBytesAsync(file, await Jpeg.WallpaperAsync(), TestContext.Current.CancellationToken);
        var desktop = new WallpaperService();
        var told = new TaskCompletionSource();
        desktop.Changed += () => told.TrySetResult();
        desktop.Apply(file);
        Assert.Equal([file], desktop.GetPaths());
        Assert.Equal([file], desktop.GetAllPaths());
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void StartingWithWindows_FollowsTaskManager()
    {
        SkipOnYourComputer();
        var startup = new StartupService(dryRun: false);
        Assert.False(startup.IsOn);
        Assert.True(startup.TrySet(true));
        Assert.True(startup.IsOn);

        // What Task Manager writes when an app is switched off there.
        using (var approved = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
        {
            approved.SetValue("AndyScape", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        }

        Assert.False(startup.IsOn);
        Assert.True(startup.TrySet(true));
        Assert.True(startup.IsOn);
        startup.Forget();
        Assert.False(startup.IsOn);
    }

    private static void SkipOnYourComputer() => Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "It would change your desktop.");
}
