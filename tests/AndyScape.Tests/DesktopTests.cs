using AndyScape.Services;
using Microsoft.Win32;

namespace AndyScape.Tests;

/// <summary>The real desktop, lock screen and startup entry. These change all of them, so they only run on GitHub's computers.</summary>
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
    public async Task DeletingThePicture_LeavesItOnTheDesktop()
    {
        SkipOnYourComputer();
        var file = Path.Combine(Path.GetTempPath(), "AndyScape-deleted.jpg");
        await File.WriteAllBytesAsync(file, await Jpeg.WallpaperAsync(), TestContext.Current.CancellationToken);
        var desktop = new WallpaperService();
        desktop.Apply(file);
        File.Delete(file);
        Assert.All(Enumerable.Range(0, 6), _ => Assert.Equal([file], desktop.GetPaths()));
    }

    [Fact]
    public async Task APhoto_GoesOnTheLockScreen_AndWindowsTellsWhenSomethingElseIsThere()
    {
        SkipOnYourComputer();
        var file = Path.Combine(Path.GetTempPath(), "AndyScape #1 100%.jpg");
        await File.WriteAllBytesAsync(file, await Jpeg.WallpaperAsync(), TestContext.Current.CancellationToken);
        using var spotlight = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager");
        using var slideshow = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lock Screen");

        // As on a new PC. Windows switches Spotlight off for a picture.
        spotlight.SetValue("RotatingLockScreenEnabled", 1);
        var desktop = new WallpaperService();
        Assert.Null(desktop.GetLockScreen());
        await desktop.SetLockScreenAsync(file);
        var ours = desktop.GetLockScreen();
        Assert.Equal(file, new Uri(ours!).LocalPath, ignoreCase: true);

        // What Windows' own settings write when one of the others is chosen there.
        spotlight.SetValue("RotatingLockScreenEnabled", 1);
        Assert.Null(desktop.GetLockScreen());
        spotlight.SetValue("RotatingLockScreenEnabled", 0);
        Assert.Equal(ours, desktop.GetLockScreen());
        slideshow.SetValue("SlideshowEnabled", 1);
        Assert.Null(desktop.GetLockScreen());
        slideshow.DeleteValue("SlideshowEnabled");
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
        Assert.True(startup.TrySet(false));
        Assert.False(startup.IsOn);
    }

    [Fact]
    public void ANewCopy_StartsWithWindows_AndLaterThatStaysAsTheUserLeftIt()
    {
        SkipOnYourComputer();
        var folder = Path.Combine(Path.GetTempPath(), "AndyScape-new-copy");
        var startup = new StartupService(dryRun: false);
        startup.Install(folder);
        Assert.True(startup.IsOn);

        // The folder comes with the first launch.
        Directory.CreateDirectory(folder);
        foreach (var isOn in new[] { true, false })
        {
            Assert.True(startup.TrySet(isOn));

            // The installer can replace the copy that's there.
            startup.Install(folder);
            Assert.Equal(isOn, startup.IsOn);

            // Or it's gone for a while, and with it the entry.
            startup.Uninstall(folder);
            Assert.False(startup.IsOn);
            startup.Install(folder);
            Assert.Equal(isOn, startup.IsOn);
            Assert.Empty(Directory.GetFiles(folder));
        }

        Directory.Delete(folder);
    }

    private static void SkipOnYourComputer() => Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "It would change your desktop.");
}
