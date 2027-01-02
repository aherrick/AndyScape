using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using AndyScape.Models;
using AndyScape.Services;
using static AndyScape.Models.PhotoCategory;

namespace AndyScape.Tests;

public class RotationTests
{
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task AFirstLaunch_StartsRightAway_AndARestartCarriesOn()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space, Water));
        await app.LaunchAsync();
        Assert.Equal(("nasa:carina_nebula", PauseReason.None, false), (app.CurrentId, app.Rotation.Pause, app.Rotation.IsBusy));
        Assert.Equal([app.Rotation.Current!.FilePath!], app.Desktop.Applied);
        Assert.Equal(app.Desktop.Applied, app.Desktop.OnLockScreen);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);

        await app.PassAsync(TimeSpan.FromMinutes(10));
        await app.LaunchAsync();
        Assert.Single(app.Desktop.Applied);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(20), app.Rotation.NextChange);
        await app.PassAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(app.Desktop.Applied, app.Desktop.OnLockScreen);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public async Task AfterAnUpdate_WhatWasOnlyAPreviewStarts_AndARotationCarriesOn(bool wasStarted, int count)
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();

        // Up to version 1.0.9 it waited for "Start rotation", and until then knew nothing about the desktop.
        var file = Path.Combine(app.Folder, "data", "state.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        state["started"] = wasStarted;
        if (!wasStarted)
        {
            state["baseline"] = new JsonArray();
            state["allDesktops"] = new JsonArray();
            Assert.True(state.Remove("nextChangeUtc"));
        }

        File.WriteAllText(file, state.ToJsonString());
        app.Clock.Advance(TimeSpan.FromMinutes(10));
        app.Desktop.Path = wasStarted ? app.Desktop.Path : @"C:\Users\me\Pictures\dog.jpg";
        await app.LaunchAsync();
        Assert.Equal((count, PauseReason.None), (app.Desktop.Applied.Count, app.Rotation.Pause));
        Assert.Equal(app.Rotation.Current!.FilePath, app.Desktop.Path);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(wasStarted ? 20 : 30), app.Rotation.NextChange);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackgroundChosenBeforeTheFirstPhotoComes_StaysUntilTheUserResumes(bool isOffline)
    {
        const string theirs = @"C:\Users\me\Pictures\dog.jpg";
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        if (isOffline)
        {
            app.Internet.IsDown = true;
            await app.LaunchAsync();
            app.Desktop.Path = theirs;
            app.Internet.IsDown = false;
            await app.PassAsync(TimeSpan.FromMinutes(5));
        }
        else
        {
            var answer = new TaskCompletionSource();
            app.Internet.Hold = answer.Task;
            var launch = app.LaunchAsync();
            await TestApp.Until(() => app.Internet.Held == 1);
            app.Desktop.Path = theirs;
            answer.SetResult();
            await launch;
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal((theirs, PauseReason.DesktopChanged, false), (app.Desktop.Path, app.Rotation.Pause, app.Rotation.IsBusy));
            Assert.Empty(app.Desktop.Applied);
            Assert.Empty(app.Desktop.OnLockScreen);
            await app.LaunchAsync();
        }

        // There's no photo to go back to, so the first one comes.
        await app.Rotation.ResumeAsync();
        await app.Rotation.Filling;
        Assert.Equal([app.Rotation.Current!.FilePath!], app.Desktop.Applied);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    [Fact]
    public async Task Timer_ChangesOncePerInterval_AndStaysTwoAhead()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();

        await app.PassAsync(HalfHour - TimeSpan.FromSeconds(1));
        Assert.Single(app.Desktop.Applied);
        await app.PassAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
        Assert.Equal(2, app.Store.State.Upcoming.Count);
    }

    [Fact]
    public async Task ATimerThatIsEarly_WaitsForTheRest()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();

        // Windows' timers don't go by the clock on the taskbar, and are often a few milliseconds ahead of it.
        app.Clock.AdjustTime(app.Clock.GetUtcNow() - TimeSpan.FromMilliseconds(5));
        await app.PassAsync(HalfHour);
        Assert.Single(app.Desktop.Applied);
        await app.PassAsync(TimeSpan.FromMilliseconds(5));
        Assert.Equal(2, app.Desktop.Applied.Count);
    }

    [Fact]
    public async Task AFullQueue_MeansNoDownloadsBetweenChanges_AndOneListLastsADay()
    {
        var source = new FakeSource("a", 60, Space);
        await using var app = new TestApp(source);
        await app.LaunchAsync();
        var before = app.Internet.Downloads;

        for (var i = 0; i < 47; i++)
        {
            await app.PassAsync(HalfHour);
        }

        Assert.Equal(before + 47, app.Internet.Downloads);
        Assert.Equal(1, source.Requests);
        await app.PassAsync(HalfHour);
        Assert.Equal(2, source.Requests);
    }

    [Fact]
    public async Task Next_ChangesNowAndRestartsTheInterval()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.PassAsync(TimeSpan.FromMinutes(20));

        await app.Rotation.NextAsync();
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    [Fact]
    public async Task AHiddenPhoto_GoesAtOnce_AndStaysAwayUntilItIsBroughtBack()
    {
        await using var app = new TestApp(new FakeSource("a", 5, Space));
        app.Store.History.Add("not the very first launch");
        await app.LaunchAsync();
        var other = app.Store.State.Upcoming[1];
        await app.Rotation.HideAsync(other);
        var hidden = app.Rotation.Current!;

        await app.Rotation.HideAsync(hidden);
        await app.Rotation.Filling;
        Assert.NotEqual(hidden.Id, app.CurrentId);
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);

        // The other three take turns, also after a restart.
        await app.LaunchAsync();
        Assert.Equal([other, hidden], app.Settings.HiddenPhotos);
        Assert.Equal(3, (await ShowAsync(app, 9)).Distinct().Count());
        Assert.DoesNotContain(hidden.FilePath, app.Desktop.Applied.Skip(1));

        await app.Rotation.UnhideAsync(hidden);
        await app.Rotation.Filling;
        Assert.Contains(hidden.Id, await ShowAsync(app, 9));
        Assert.Equal([other], app.Settings.HiddenPhotos);
        Assert.DoesNotContain(other.FilePath, app.Desktop.Applied);
    }

    [Fact]
    public async Task HidingAPhotoThatJustChanged_KeepsTheNewOne()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();

        // The menu was open when the next photo came.
        var meant = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        var next = app.CurrentId;
        var told = 0;
        app.Rotation.Changed += () => told++;
        await app.Rotation.HideAsync(meant);
        Assert.Equal((next, 1), (app.CurrentId, told));
        Assert.Equal([meant], app.Settings.HiddenPhotos);
    }

    [Fact]
    public async Task HidingPhotosOffline_BringsThoseStillOnDisk_ButNoneThatIsHidden()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();
        app.Internet.IsDown = true;
        await ShowAsync(app, 2);
        for (var left = 2; left >= 0; left--)
        {
            var hidden = app.Rotation.Current!;
            await app.Rotation.HideAsync(hidden);
            Assert.Equal((left == 0, left == 0 ? Trouble.NoPhoto : null), (app.CurrentId == hidden.Id, app.Rotation.Problem));
        }
    }

    [Fact]
    public async Task HidingTheOnlyPhotoOffline_KeepsItUntilThereIsAnother()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.IsDown = true;

        var hidden = app.Rotation.Current!;
        await app.Rotation.HideAsync(hidden);
        await app.Rotation.HideAsync(hidden);
        Assert.Equal(hidden.Id, app.CurrentId);
        Assert.Equal(Trouble.NoPhoto, app.Rotation.Problem);
        Assert.Equal([hidden], app.Settings.HiddenPhotos);

        app.Internet.IsDown = false;
        await app.Rotation.ReconnectedAsync();
        await TestApp.Until(() => app.CurrentId != hidden.Id);
    }

    [Fact]
    public async Task Next_DoesNotWaitForWhatLoadsInTheBackground()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();

        // The two that were ready are used up, and the site doesn't answer.
        app.Internet.Hold = new TaskCompletionSource().Task;
        await app.Rotation.NextAsync();
        await app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held == 1);

        app.Internet.Hold = Task.CompletedTask;
        await app.Rotation.NextAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((4, null), (app.Desktop.Applied.Count, app.Rotation.Problem));
        await app.Rotation.Filling;
        Assert.Equal(2, app.Store.State.Upcoming.Count);
    }

    [Fact]
    public async Task ASiteThatDoesNotAnswer_EndsAChangeAfter45Seconds()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.Hold = new TaskCompletionSource().Task;
        var next = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held == 1);
        app.Clock.Advance(TimeSpan.FromSeconds(45));
        await next.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((1, Trouble.NoPhoto), (app.Desktop.Applied.Count, app.Rotation.Problem));
    }

    [Fact]
    public async Task InTheBackground_ASlowSiteHasMoreTime()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var answer = new TaskCompletionSource();
        app.Internet.Hold = answer.Task;
        await app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held == 1);
        app.Clock.Advance(TimeSpan.FromMinutes(4));
        app.Internet.Hold = Task.CompletedTask;
        answer.SetResult();
        await app.Rotation.Filling;
        Assert.Equal(2, app.Store.State.Upcoming.Count);
    }

    [Fact]
    public async Task ClickingNextRepeatedlyDuringADownload_ChangesOnce()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.Rotation.PauseAsync();
        app.DropReadyPhotos();
        var release = new TaskCompletionSource();
        app.Internet.Hold = release.Task;

        var first = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Rotation.IsBusy);
        await Task.WhenAll(app.Rotation.NextAsync(), app.Rotation.NextAsync());
        release.SetResult();
        await first;
        Assert.Equal(2, app.Desktop.Applied.Count);
    }

    [Fact]
    public async Task Pause_StopsEverything_SurvivesARestart_AndResumeWaitsAFullInterval()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.Rotation.PauseAsync();
        await app.PassAsync(TimeSpan.FromHours(5));
        Assert.Single(app.Desktop.Applied);

        await app.LaunchAsync();
        Assert.Equal(PauseReason.User, app.Rotation.Pause);
        await app.Rotation.NextAsync();
        Assert.Equal(PauseReason.User, app.Rotation.Pause);
        Assert.Null(app.Rotation.NextChange);
        Assert.Equal(2, app.Desktop.Applied.Count);

        await app.Rotation.ResumeAsync();
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    [Fact]
    public async Task PausingDuringASlowDownload_LeavesTheDesktopAlone()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.Hold = new TaskCompletionSource().Task;

        var next = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Rotation.IsBusy);
        await app.Rotation.PauseAsync();
        await next;
        Assert.Single(app.Desktop.Applied);
        Assert.Equal(PauseReason.User, app.Rotation.Pause);
    }

    [Fact]
    public async Task SleepingThroughManyChanges_ChangesOnceOnWaking()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();

        // The app was closed, as timers don't run while Windows sleeps either.
        app.Rotation.Dispose();
        app.Clock.Advance(TimeSpan.FromHours(3));
        await app.LaunchAsync();
        await app.PassAsync(TimeSpan.FromMilliseconds(1));
        await app.Rotation.WakeAsync();
        await app.Rotation.Filling;
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.InRange(app.Rotation.NextChange!.Value - app.Clock.GetUtcNow(), HalfHour - TimeSpan.FromSeconds(1), HalfHour);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClockThatWasFarAhead_KeepsNoPhotoForLongerThanTheInterval(bool restarts)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Clock.Advance(TimeSpan.FromDays(1000));
        await app.LaunchAsync();

        app.Clock.AdjustTime(app.Clock.GetUtcNow() - TimeSpan.FromDays(1000));
        await (restarts ? app.LaunchAsync() : app.Rotation.WakeAsync());
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
        await app.PassAsync(HalfHour);
        Assert.Equal(2, app.Desktop.Applied.Count);
    }

    [Fact]
    public async Task Offline_TheTwoReadyPhotosCome_ThenThoseStillOnDisk_EachInTurn()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await ShowAsync(app, 11);
        app.Internet.IsDown = true;
        string[] ready = [.. app.Store.State.Upcoming.Select(p => p.Id)];
        string[] onDisk = [.. app.History.Photos.Reverse().Select(s => s.Photo).Where(p => File.Exists(p.FilePath)).Select(p => p.Id), .. ready];
        Assert.Equal((2, 10), (ready.Length, onDisk.Length));

        // The one shown longest ago is always next, and that's true of the two that were ready as well.
        foreach (var id in ready.Concat(onDisk).Concat(onDisk[..3]))
        {
            await app.PassAsync(HalfHour);
            Assert.Equal((id, null), (app.CurrentId, app.Rotation.Problem));
            Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
        }

        // Once it's back, that one stays for its time. Then there are new ones again.
        string[] shown = [.. app.Store.History];
        app.Internet.IsDown = false;
        await app.Rotation.ReconnectedAsync();
        await app.Rotation.Filling;
        Assert.Equal(onDisk[2], app.CurrentId);
        await app.PassAsync(HalfHour);
        Assert.DoesNotContain(app.CurrentId, shown);
    }

    [Fact]
    public async Task Offline_WithNothingElseOnDisk_TheDesktopStays_AndTheNextTryComesSoon()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.IsDown = true;

        foreach (var minutes in new[] { 5, 15, 30, 30 })
        {
            await app.PassAsync(app.Rotation.NextChange!.Value - app.Clock.GetUtcNow());
            Assert.NotNull(app.Rotation.Problem);
            Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(minutes), app.Rotation.NextChange);
        }

        Assert.Single(app.Desktop.Applied);
        app.Internet.IsDown = false;
        await app.Rotation.ReconnectedAsync();
        await app.PassAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal((2, null), (app.Desktop.Applied.Count, app.Rotation.Problem));
    }

    [Fact]
    public async Task WhenWindowsCannotSayWhatIsOnTheDesktop_TheFirstPhotoComesAnyway()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        var answer = new TaskCompletionSource();
        app.Internet.Hold = answer.Task;
        app.Desktop.IsSilent = true;
        var launch = app.LaunchAsync();
        await TestApp.Until(() => app.Internet.Held == 1);
        app.Desktop.IsSilent = false;
        answer.SetResult();
        await launch;
        Assert.Equal((PauseReason.None, 1), (app.Rotation.Pause, app.Desktop.Applied.Count));
    }

    [Theory]
    [InlineData("Windows says so")]
    [InlineData("the PC wakes up")]
    [InlineData("the app starts again")]
    [InlineData("it's time to try again")]
    public async Task AFirstLaunchOffline_FindsAPhotoOnceTheInternetIsBack(string when)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Internet.IsDown = true;
        await app.LaunchAsync();
        Assert.Equal((null, Trouble.NoPhoto, false), (app.Rotation.Current, app.Rotation.Problem, app.Rotation.IsBusy));

        // Until then, other settings don't put off the next try.
        await app.Rotation.SetIntervalAsync(24 * 60);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(5), app.Rotation.NextChange);
        await app.Rotation.SetIntervalAsync(30);

        app.Internet.IsDown = false;
        await (when switch
        {
            "Windows says so" => app.Rotation.ReconnectedAsync(),
            "the PC wakes up" => app.Rotation.WakeAsync(),
            "the app starts again" => app.LaunchAsync(),
            _ => app.PassAsync(TimeSpan.FromMinutes(5)),
        });
        await app.PassAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal([app.Rotation.Current!.FilePath!], app.Desktop.Applied);
        Assert.Null(app.Rotation.Problem);
    }

    [Fact]
    public async Task WhenNoPhotoCouldBeHad_AnotherCategoryBringsTheFirst()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        app.Settings.Categories = [Mountains];
        await app.LaunchAsync();
        Assert.Null(app.Rotation.Current);

        await app.Rotation.SetMixAsync(s => s.Categories = [Mountains, Water]);
        Assert.Equal(Water, app.Rotation.Current?.Category);
        Assert.Single(app.Desktop.Applied);
    }

    [Fact]
    public async Task TurningACategoryOff_DropsItsWaitingPhotosAndKeepsTheCurrentOne()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space, Water));
        app.Settings.Categories = [Space];
        await app.LaunchAsync();
        var current = app.CurrentId;

        await app.Rotation.SetMixAsync(s => s.Categories = [Water]);
        await app.Rotation.Filling;
        Assert.Equal(current, app.CurrentId);
        Assert.Equal(2, app.Store.State.Upcoming.Count);
        Assert.All(app.Store.State.Upcoming, p => Assert.Equal(Water, p.Category));
    }

    [Fact]
    public async Task TurningACategoryOffWhileItDownloads_NeverShowsIt()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space, Water));
        app.Settings.Categories = [Space];
        await app.LaunchAsync();
        await app.Rotation.PauseAsync();
        app.DropReadyPhotos();
        var release = new TaskCompletionSource();
        app.Internet.Hold = release.Task;

        var next = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Rotation.IsBusy);
        var change = app.Rotation.SetMixAsync(s => s.Categories = [Water]);
        release.SetResult();
        await Task.WhenAll(next, change);
        Assert.Equal(Water, app.Rotation.Current!.Category);
    }

    [Fact]
    public async Task WhatLoadsInTheBackground_KeepsNobodyWaiting_EvenIfItIsNextInLine()
    {
        await using var app = new TestApp(new FakeSource("fast", 200, Space, Water), new FakeSource("slow", 200, Water) { Kind = SourceKind.LibraryOfCongress });
        await app.LaunchAsync();
        for (var i = 0; i < 8; i++)
        {
            await app.Rotation.SetMixAsync(s => s.Categories = [Space]);
            await app.Rotation.Filling;
            app.DropReadyPhotos();
            TaskCompletionSource first = new(), slow = new();
            (app.Internet.Hold, app.Internet.IsHeld) = (first.Task, _ => true);
            var held = app.Internet.Held;
            List<Task> work = [app.Rotation.NextAsync()];
            await TestApp.Until(() => app.Internet.Held > held);

            // While that one loads, its category is switched off, so it takes another. By then the background is next in line.
            work.Add(app.Rotation.ReconnectedAsync());
            work.Add(app.Rotation.SetMixAsync(s => s.Categories = [Water]));
            await Task.Delay(50, TestContext.Current.CancellationToken);

            // The background may ask the slow site, which doesn't answer.
            (app.Internet.Hold, app.Internet.IsHeld) = (slow.Task, url => url.AbsolutePath.Contains("slow"));
            first.SetResult();
            await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(Water, app.Rotation.Current!.Category);

            app.Internet.Hold = Task.CompletedTask;
            slow.SetResult();
            await app.Rotation.Filling;
        }
    }

    [Fact]
    public async Task ChangingTheBackgroundInWindows_Pauses_SurvivesARestart_AndIsKeptOnResume()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.Rotation.DesktopChangedAsync();
        Assert.Equal(PauseReason.None, app.Rotation.Pause);

        app.Desktop.Path = @"C:\Users\me\Pictures\dog.jpg";
        await app.Rotation.DesktopChangedAsync();
        Assert.Equal(PauseReason.DesktopChanged, app.Rotation.Pause);
        await app.LaunchAsync();
        await app.PassAsync(TimeSpan.FromHours(2));
        Assert.Equal(PauseReason.DesktopChanged, app.Rotation.Pause);
        Assert.Single(app.Desktop.Applied);

        // They change their mind, and the window shows that.
        var tells = 0;
        app.Rotation.Changed += () => tells++;
        app.Desktop.Path = @"C:\Users\me\Pictures\cat.jpg";
        await app.Rotation.DesktopChangedAsync();
        Assert.Equal(1, tells);
        Assert.Equal(app.Desktop.Path, app.Rotation.DesktopPath);

        await app.Rotation.ResumeAsync();
        await app.Rotation.DesktopChangedAsync();
        Assert.Equal(PauseReason.None, app.Rotation.Pause);
        Assert.Equal(@"C:\Users\me\Pictures\cat.jpg", app.Desktop.Path);
        await app.PassAsync(HalfHour);
        Assert.Equal(2, app.Desktop.Applied.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackgroundChangedWithoutNotice_IsFoundBeforeTheNextChange_AndAtStartup(bool restarts)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.Desktop.Path = "";
        await (restarts ? app.LaunchAsync() : app.PassAsync(HalfHour));
        Assert.Equal(PauseReason.DesktopChanged, app.Rotation.Pause);
        Assert.Single(app.Desktop.Applied);
    }

    [Fact]
    public async Task AnotherVirtualDesktop_GetsTheCurrentPhotoOnceItIsInFront()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Desktop.SwitchTo(1);
        app.Desktop.SwitchTo(0);
        await app.LaunchAsync();

        // Back and forth, with a change on each.
        foreach (var desktop in new[] { 1, 0, 1 })
        {
            app.Desktop.SwitchTo(desktop);
            Assert.NotEqual(app.Rotation.Current!.FilePath, app.Desktop.Path);
            await app.Rotation.DesktopChangedAsync();
            Assert.Equal(PauseReason.None, app.Rotation.Pause);
            Assert.Equal(app.Rotation.Current!.FilePath, app.Desktop.Path);
            await app.PassAsync(HalfHour);
        }

        // A background the user chooses on one of them still counts as theirs.
        app.Desktop.Path = @"C:\Users\me\Pictures\dog.jpg";
        await app.Rotation.DesktopChangedAsync();
        Assert.Equal(PauseReason.DesktopChanged, app.Rotation.Pause);
    }

    [Fact]
    public async Task AfterResuming_TheUsersBackgroundStays_WhileTheyVisitOtherVirtualDesktops()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.Desktop.SwitchTo(1);
        await app.PassAsync(HalfHour);
        app.Desktop.Path = @"C:\Users\me\Pictures\dog.jpg";
        await app.Rotation.DesktopChangedAsync();
        await app.Rotation.ResumeAsync();

        foreach (var desktop in new[] { 0, 1 })
        {
            app.Desktop.SwitchTo(desktop);
            await app.Rotation.DesktopChangedAsync();
            Assert.Equal(PauseReason.None, app.Rotation.Pause);
        }

        Assert.Equal(@"C:\Users\me\Pictures\dog.jpg", app.Desktop.Path);
        await app.PassAsync(HalfHour);
        Assert.Equal(app.Rotation.Current!.FilePath, app.Desktop.Path);
    }

    [Fact]
    public async Task APhotoOnAnotherVirtualDesktop_IsNotDeleted()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var left = app.Rotation.Current!.FilePath!;
        app.Desktop.SwitchTo(1);
        for (var i = 0; i < 15; i++)
        {
            await app.PassAsync(HalfHour);
        }

        Assert.True(File.Exists(left));
        Assert.Equal(10, Directory.GetFiles(app.Images).Length);
    }

    [Fact]
    public async Task WhenWindowsRefusesAPhoto_TheOldOneStaysAndTheReasonIsShown()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var current = app.CurrentId;
        app.Desktop.Failure = new UnauthorizedAccessException("policy");

        await app.PassAsync(HalfHour);
        Assert.Equal(current, app.CurrentId);
        Assert.NotNull(app.Rotation.Problem);
        app.Desktop.Failure = null;
        await app.PassAsync(HalfHour);
        Assert.NotEqual(current, app.CurrentId);
        Assert.Null(app.Rotation.Problem);
    }

    [Fact]
    public async Task TheLockScreen_GetsThePhotosToo_UnlessTheUserDoesNotWantThat()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        Assert.Equal(3, app.Desktop.OnLockScreen.Count);
        Assert.Equal(app.Desktop.Applied, app.Desktop.OnLockScreen);

        // Switched off, it stays off, also after a restart.
        Assert.True(await app.Rotation.UseLockScreenAsync(false));
        await app.PassAsync(HalfHour);
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        Assert.Equal(3, app.Desktop.OnLockScreen.Count);
        Assert.False(app.Rotation.UsesLockScreen);

        // Switched on again, it gets the one on the desktop right away.
        Assert.True(await app.Rotation.UseLockScreenAsync(true));
        Assert.Equal(app.Desktop.Applied[^1], app.Desktop.OnLockScreen[^1]);
        Assert.Equal(4, app.Desktop.OnLockScreen.Count);
    }

    [Theory]
    [InlineData(PauseReason.None, 1)]
    [InlineData(PauseReason.User, 1)]
    [InlineData(PauseReason.DesktopChanged, 0)]
    public async Task TheLockScreen_GetsThePhotoRightAfterAnUpdate_IfItIsOnTheDesktop(PauseReason pause, int count)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.Store.State.Pause = pause;
        app.Store.SaveState();

        // Up to version 1.0.4 there was nothing about the lock screen in it.
        var file = Path.Combine(app.Folder, "data", "state.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.True(state.Remove("lockScreen"));
        File.WriteAllText(file, state.ToJsonString());
        app.Desktop.OnLockScreen.Clear();
        await app.LaunchAsync();
        Assert.Equal(app.Desktop.Applied.Take(count), app.Desktop.OnLockScreen);
        Assert.True(app.Rotation.UsesLockScreen);
    }

    [Theory]
    [InlineData("file:///C:/theirs.jpg")]
    [InlineData(null)]
    public async Task AnotherLockScreenChosenInWindows_Stays(string? theirs)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();

        app.Desktop.LockScreen = theirs;
        await app.PassAsync(HalfHour);
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        Assert.Equal((theirs, 1, 3), (app.Desktop.LockScreen, app.Desktop.OnLockScreen.Count, app.Desktop.Applied.Count));
        Assert.False(app.Rotation.UsesLockScreen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALockScreenThatCannotBeChanged_IsLeftAlone_AndTheDesktopGoesOn(bool hasSlideshow)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.Rotation.UseLockScreenAsync(false);
        app.Desktop.OnLockScreen.Clear();
        app.Desktop.HasSlideshow = hasSlideshow;
        app.Desktop.LockScreenFailure = hasSlideshow ? null : new UnauthorizedAccessException();
        Assert.False(await app.Rotation.UseLockScreenAsync(true));
        Assert.False(app.Rotation.UsesLockScreen);

        app.Desktop.LockScreenFailure = null;
        await app.PassAsync(HalfHour);
        Assert.Equal(2, app.Desktop.Applied.Count);
        Assert.Equal(hasSlideshow ? 1 : 0, app.Desktop.OnLockScreen.Count);
    }

    [Fact]
    public async Task ASlideshowOnTheLockScreen_Stays()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Desktop.HasSlideshow = true;
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        Assert.Single(app.Desktop.OnLockScreen);
        Assert.False(app.Rotation.UsesLockScreen);
    }

    [Fact]
    public async Task ALockScreenThatFailsOnce_GetsTheNextPhoto()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Desktop.LockScreenFailure = new COMException();
        await app.LaunchAsync();
        app.Desktop.LockScreenFailure = null;
        await app.PassAsync(HalfHour);
        app.Desktop.LockScreenFailure = new COMException();
        await app.PassAsync(HalfHour);
        app.Desktop.LockScreenFailure = null;
        await app.PassAsync(HalfHour);
        Assert.Equal([app.Desktop.Applied[1], app.Desktop.Applied[3]], app.Desktop.OnLockScreen);
        Assert.True(app.Rotation.UsesLockScreen);
    }

    [Fact]
    public async Task TheLockScreen_SwitchedOffWhileWindowsIsBusyWithIt_IsLeftAlone()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        app.Desktop.OnLockScreen.Clear();
        var busy = new TaskCompletionSource();
        app.Desktop.LockScreenHold = busy.Task;
        var on = app.Rotation.UseLockScreenAsync(true);
        Assert.True(await app.Rotation.UseLockScreenAsync(false));
        busy.SetResult();

        // It wasn't Windows that turned it down.
        Assert.True(await on);
        Assert.False(app.Rotation.UsesLockScreen);
        await app.PassAsync(HalfHour);
        Assert.Single(app.Desktop.OnLockScreen);
    }

    [Fact]
    public async Task ChangingTheInterval_StartsANewCountdown()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.PassAsync(TimeSpan.FromMinutes(10));
        await app.Rotation.SetIntervalAsync(60);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(1), app.Rotation.NextChange);
        Assert.Single(app.Desktop.Applied);
    }

    [Fact]
    public async Task ASmallCategory_KeepsItsShare_OnceAllItsPhotosWereShown()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space), new FakeSource("b", 3, Water));
        await app.LaunchAsync();
        var water = 0;
        for (var i = 0; i < 30; i++)
        {
            await app.PassAsync(HalfHour);
            water += app.Rotation.Current!.Category == Water ? 1 : 0;
        }

        Assert.InRange(water, 12, 18);
    }

    [Fact]
    public async Task PhotosDoNotRepeat_UntilAllWereShown_ThenTheOldestComesFirst()
    {
        var source = new FakeSource("a", 8, Water);
        await using var app = new TestApp(source);
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        List<string> shown = [app.CurrentId!];
        for (var i = 0; i < 15; i++)
        {
            await app.PassAsync(HalfHour);
            shown.Add(app.CurrentId!);
        }

        Assert.Equal(8, shown.Take(8).Distinct().Count());
        Assert.Equal(shown.Take(8), shown.Skip(8));

        // Having shown them all is no reason to ask again on the same day.
        Assert.Equal(1, source.Requests);
    }

    /// <summary>Clicks Next a number of times and tells which photos came.</summary>
    private static async Task<List<string>> ShowAsync(TestApp app, int times)
    {
        List<string> shown = [];
        for (var i = 0; i < times; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
            shown.Add(app.CurrentId!);
        }

        return shown;
    }
}
