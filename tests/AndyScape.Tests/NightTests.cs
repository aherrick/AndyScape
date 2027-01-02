using System.Globalization;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using AndyScape.Models;
using AndyScape.Providers;
using AndyScape.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static AndyScape.Models.PhotoCategory;

namespace AndyScape.Tests;

/// <summary>Only dark photos, at night or always.</summary>
public class NightTests
{
    private const int IsDark = 20, IsLight = 60;
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);
    private static readonly string Backup = NasaProvider.DarkPhoto.Id;

    [Fact]
    public async Task AtNight_OnlyDarkPhotosAreShown_AndOfTheOthersOnlySmallCopiesAreLoaded()
    {
        await using var app = CreateApp();
        await app.LaunchAsync();
        for (var i = 0; i < 9; i++)
        {
            Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
            await app.PassAsync(HalfHour);
        }

        Assert.Equal(10, app.Desktop.Applied.Count);
        Assert.Equal(10 + 2, app.Internet.Downloads - app.Internet.SmallDownloads);
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(21, false)]
    public async Task ByDayOrSwitchedOff_AnyPhotoWillDo_SoSmallCopiesAreNotNeeded(int hour, bool isOn)
    {
        await using var app = CreateApp(hour);
        app.Settings.DarkAtNight = isOn;
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        Assert.Equal((4, 0), (app.Internet.Downloads, app.Internet.SmallDownloads));
    }

    [Fact]
    public async Task AtNight_TheSwitchChangesThePhotoOnlyIfItIsTooLight_AndIsKept()
    {
        await using var app = await CreateWithLightPhotoAsync();
        await app.PassAsync(TimeSpan.FromMinutes(10));
        foreach (var isOn in new[] { true, false, true })
        {
            await app.Rotation.SetDarkAsync(atNight: isOn, byDay: false);
            await app.Rotation.Filling;
            Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
            Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
        }

        await app.LaunchAsync();
        Assert.Equal((true, 2), (app.Settings.DarkAtNight, app.Desktop.Applied.Count));
    }

    [Fact]
    public async Task Always_ByDayTheyAreDarkToo_AndSevenIsATimeLikeAnyOther()
    {
        await using var app = CreateApp(15);
        app.Settings.DarkByDay = true;
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(6 * 60);
        for (var changes = 1; changes <= 8; changes++)
        {
            Assert.Equal((changes, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
            Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(6), app.Rotation.NextChange);
            await app.PassAsync(TimeSpan.FromHours(6));
        }
    }

    [Fact]
    public async Task ByDay_OnlyAlwaysReplacesAPhotoThatIsTooLight_AndIsKept()
    {
        await using var app = await CreateWithLightPhotoAsync(15);
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        await app.Rotation.Filling;
        Assert.Equal((1, IsLight), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));

        await app.Rotation.SetDarkAsync(atNight: true, byDay: true);
        await app.Rotation.Filling;
        await app.LaunchAsync();
        Assert.Equal((true, 2, IsDark), (app.Settings.DarkByDay, app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));

        // With only the night dark again, it stays for its time. After that, any photo will do.
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        await app.Rotation.Filling;
        Assert.Equal(2, app.Desktop.Applied.Count);
        await app.PassAsync(HalfHour);
        Assert.Equal((3, false), (app.Desktop.Applied.Count, app.Rotation.Current!.IsForNight));
    }

    [Theory]
    [InlineData(21, false)]
    [InlineData(15, true)]
    public async Task ALightPhotoBroughtBack_StaysUntilTheNextChange(int hour, bool isAlways)
    {
        await using var app = CreateApp(hour);
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        while (app.Rotation.Current!.Brightness != IsLight)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        var light = app.Rotation.Current!;
        await app.Rotation.SetDarkAsync(atNight: true, byDay: isAlways);
        await app.Rotation.Filling;
        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);

        Assert.True(await app.Rotation.ShowAgainAsync(light));
        await app.PassAsync(TimeSpan.FromMinutes(10));
        await app.Rotation.WakeAsync();
        await app.Rotation.Filling;
        Assert.Equal((light.Id, IsLight), (app.CurrentId, app.Rotation.Current!.Brightness));
        await app.PassAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSwitch_PressedManyTimesAtOnce_EndsWithADarkPhoto(bool alwaysOn)
    {
        await using var app = await CreateWithLightPhotoAsync();
        await Task.WhenAll(Enumerable.Range(0, 7).Select(i => app.Rotation.SetDarkAsync(atNight: alwaysOn || i % 2 == 0, byDay: false)));
        await app.Rotation.Filling;
        Assert.Equal((IsDark, null), (app.Rotation.Current!.Brightness, app.Rotation.Problem));
        Assert.InRange(app.Store.State.Upcoming.Count(p => p.Brightness == IsDark), 2, 4);

        // While it's off for a moment, a light photo may come, which then has to go again.
        Assert.InRange(app.Desktop.Applied.Count, 2, alwaysOn ? 2 : 5);
    }

    [Fact]
    public async Task AWaitingPhotoThatIsDark_ComesFirst()
    {
        await using var app = CreateApp();
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        while (app.Store.State.Upcoming is not [{ Brightness: IsLight }, { Brightness: IsDark }])
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        // Only one that's too light makes way for it.
        app.Store.State.Current = app.Rotation.Current! with { Brightness = IsLight };
        var dark = app.Store.State.Upcoming[1].Id;
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        Assert.Equal(dark, app.CurrentId);
    }

    [Fact]
    public async Task SwitchedOn_TheNextTwoAreDarkToo()
    {
        await using var app = await CreateWithLightPhotoAsync();
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        await app.Rotation.Filling;
        app.Internet.IsDown = true;
        for (var count = 2; count <= 4; count++)
        {
            Assert.Equal((count, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
            await app.PassAsync(HalfHour);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchedOnWhileAPhotoLoads_ItCountsForThatOneToo(bool allAreDark)
    {
        await using var app = CreateApp(source: allAreDark ? [new FakeSource("a", 100, Water) { Brightness = _ => IsDark }] : []);
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        app.DropReadyPhotos();
        Task? choice = null;
        app.Internet.Answer = _ =>
        {
            choice ??= app.Rotation.SetDarkAsync(atNight: true, byDay: false);
            return null;
        };
        await app.Rotation.NextAsync();
        Assert.Null(app.Rotation.Problem);
        await choice!;
        Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
    }

    [Fact]
    public async Task SwitchedOnWhileTheVeryFirstPhotoLoads_ItCountsToo()
    {
        await using var app = CreateApp(source: new FakeSource("a", 80, Space) { Brightness = i => i % 2 == 0 ? IsDark : IsLight });
        app.Settings.Categories = [Space];
        app.Settings.DarkAtNight = false;
        var answer = new TaskCompletionSource();
        app.Internet.Hold = answer.Task;
        var launch = app.LaunchAsync();
        await TestApp.Until(() => app.Internet.Held == 1);
        var choice = app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        app.Internet.Hold = Task.CompletedTask;
        answer.SetResult();
        await Task.WhenAll(launch, choice).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Null(app.Rotation.Problem);
        Assert.Equal((1, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
    }

    [Fact]
    public async Task PhotosAreDark_FromSevenToSeven()
    {
        await using var app = CreateApp(15);
        app.Settings.DarkAtNight = false;

        // 10 in the morning.
        app.Clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(24 * 60);

        // Switched on, the next change doesn't wait until tomorrow.
        foreach (var (isOn, hours) in new[] { (true, 9), (false, 24), (true, 9) })
        {
            await app.Rotation.SetDarkAsync(atNight: isOn, byDay: false);
            Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(hours), app.Rotation.NextChange);
        }

        app.Clock.Advance(TimeSpan.FromHours(9) - TimeSpan.FromMilliseconds(1));
        await app.Rotation.Filling;
        Assert.Single(app.Desktop.Applied);
        app.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestApp.Until(() => app.Desktop.Applied.Count == 2 && !app.Rotation.IsBusy);
        await app.Rotation.Filling;
        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);

        await app.Rotation.SetIntervalAsync(30);
        for (var i = 0; i < 23; i++)
        {
            await app.PassAsync(HalfHour);
            Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
        }

        // From 7 in the morning on, any photo will do, not only the dark ones that were waiting.
        var small = app.Internet.SmallDownloads;
        for (var i = 0; i < 10; i++)
        {
            await app.PassAsync(HalfHour);
            Assert.False(app.Rotation.Current!.IsForNight);
        }

        Assert.Equal((35, small), (app.Desktop.Applied.Count, app.Internet.SmallDownloads));
    }

    [Fact]
    public async Task WhenNightFalls_WhatLoadsInTheBackgroundMakesWay()
    {
        await using var app = CreateApp(18);
        app.Clock.Advance(new TimeSpan(0, 59, 40));
        await app.LaunchAsync();
        app.Internet.Hold = new TaskCompletionSource().Task;
        await app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held > 0);

        // Dark ones are wanted from 7 PM on, and none is ready.
        app.DropReadyPhotos();
        app.Internet.Hold = Task.CompletedTask;
        app.Clock.Advance(TimeSpan.FromSeconds(20));
        await TestApp.Until(() => app.Desktop.Applied.Count == 3 && !app.Rotation.IsBusy);
        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
    }

    [Fact]
    public async Task APhotoThatArrivesAfterNightfall_HasToBeRightForTheNight()
    {
        await using var app = CreateApp(18, LightAndDark);
        app.Clock.Advance(new TimeSpan(0, 59, 50));
        await app.LaunchAsync();
        app.DropReadyPhotos();
        var answer = new TaskCompletionSource();
        app.Internet.Hold = answer.Task;
        var next = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held == 1);
        app.Settings.Categories = [Water, NightSky];
        app.Clock.Advance(TimeSpan.FromSeconds(20));
        app.Internet.Hold = Task.CompletedTask;
        answer.SetResult();
        await next;

        // The one that was loading is light, so it looked for another.
        Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
    }

    [Theory]
    [InlineData("2027-03-13 19:00 -5", 11)]
    [InlineData("2027-11-06 19:00 -4", 13)]
    public async Task InANightWhenTheClocksChange_TheDayStillBeginsAtSeven(string evening, int hours)
    {
        await using var app = CreateApp();
        app.Clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
        app.Clock.SetUtcNow(DateTimeOffset.Parse(evening, CultureInfo.InvariantCulture).ToUniversalTime());
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(24 * 60);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(hours), app.Rotation.NextChange);
        await app.PassAsync(TimeSpan.FromHours(hours));
        Assert.Equal((2, 7, false), (app.Desktop.Applied.Count, app.Clock.GetLocalNow().Hour, app.Rotation.Current!.IsForNight));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(24)]
    public async Task PhotosForTheNight_DoNotStayForTheDay_HoweverRarelyTheyChange(int hours)
    {
        await using var app = CreateApp(15);
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(hours * 60);

        // From 3 PM on, for four days.
        for (var hour = 15; hour < 15 + (4 * 24); hour++)
        {
            await TestApp.Until(() => app.Rotation.NextChange > app.Clock.GetUtcNow() && !app.Rotation.IsBusy);
            await app.Rotation.Filling;
            if (hour % 24 is >= 7 and < 19)
            {
                Assert.False(app.Rotation.Current!.IsForNight);
            }
            else
            {
                Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
            }

            app.Clock.Advance(TimeSpan.FromHours(1));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANightThatFellMeanwhile_IsNoticed(bool restarts)
    {
        await using var app = CreateApp(15);
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(24 * 60);

        // The PC slept from 3 PM to 9 PM.
        app.Clock.AdjustTime(app.Clock.GetUtcNow() + TimeSpan.FromHours(6));
        await (restarts ? app.LaunchAsync() : app.Rotation.WakeAsync());
        await TestApp.Until(() => app.Desktop.Applied.Count == 2 && !app.Rotation.IsBusy);
        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(10), app.Rotation.NextChange);
    }

    [Theory]
    [InlineData(2, 2, 1)]
    [InlineData(8, 8, 2)]
    public async Task InAnotherTimeZone_NightFallsByTheClocksThere(int zone, int hours, int photos)
    {
        await using var app = CreateApp(15, LightAndDark);
        await app.LaunchAsync();
        await app.Rotation.SetIntervalAsync(24 * 60);
        app.Settings.Categories = [Water, NightSky];
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(4), app.Rotation.NextChange);

        // It was 3 PM. There it's 5 PM, or 11 PM and time for a dark one. Windows says so more than once.
        app.Clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("There", TimeSpan.FromHours(zone), "There", "There"));
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(app.Rotation.WakeAsync, TestContext.Current.CancellationToken)));
        Assert.Equal((photos, photos == 2), (app.Desktop.Applied.Count, app.Rotation.Current!.IsForNight));
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromHours(hours), app.Rotation.NextChange);
    }

    [Fact]
    public async Task WhenNoneIsDark_TheOneThatComesWithTheAppShows_UntilThereIsAnother()
    {
        int[] all = [70, 25, 29];
        await using var app = CreateApp(21, new FakeSource("a", 3, Water) { Brightness = i => all[i] }, new FakeSource("b", 3, NightSky) { Brightness = _ => IsDark });
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        await app.Rotation.SetDarkAsync(atNight: true, byDay: true);
        await app.Rotation.Filling;
        Assert.InRange(app.Rotation.Current!.Brightness!.Value, 0, 10);
        Assert.StartsWith(app.Images, app.Desktop.Path);
        foreach (var minutes in new[] { 5, 15, 30 })
        {
            Assert.Equal((Backup, 2, Trouble.NoDarkPhoto), (app.CurrentId, app.Desktop.Applied.Count, app.Rotation.Problem));
            Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(minutes), app.Rotation.NextChange);
            await app.PassAsync(TimeSpan.FromMinutes(minutes));
        }

        await app.Rotation.SetMixAsync(s => s.Categories = [Water, NightSky]);
        await app.PassAsync(HalfHour);
        Assert.Equal((3, IsDark, null), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness, app.Rotation.Problem));
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    [Fact]
    public async Task WhenNoneIsDark_AndAnyWillDoAgain_AllIsWell()
    {
        await using var app = CreateApp(21, new FakeSource("a", 3, Water) { Brightness = _ => IsLight });
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        Assert.Equal((Backup, Trouble.NoDarkPhoto), (app.CurrentId, app.Rotation.Problem));

        await app.Rotation.SetDarkAsync(atNight: false, byDay: false);
        Assert.Equal((Backup, null), (app.CurrentId, app.Rotation.Problem));
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    /// <summary>What was shown last comes last. With many categories, the tries must not run out before that.</summary>
    [Fact]
    public async Task TheOnlyDarkCategory_GetsItsTurn_RightAfterItWasShown()
    {
        string[] light = [Mountains, Water, Cities, Nature, Tropical, Earth, "Castles"];
        await using var app = CreateApp(21, [.. new[] { "a", "b" }.Select(name => new FakeSource(name, 100, light) { Brightness = _ => IsLight }), new FakeSource("dark", 100, Space) { Brightness = _ => IsDark }]);
        app.Settings.Categories = [.. light, Space];
        await app.LaunchAsync();
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal((i + 1, IsDark, null), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness, app.Rotation.Problem));
            await app.PassAsync(HalfHour);
        }
    }

    [Fact]
    public async Task LightPhotosMadeReadyByAnEarlierVersion_DoNotCome()
    {
        await using var app = CreateApp();
        await app.LaunchAsync();
        app.Store.State.Upcoming = [.. app.Store.State.Upcoming.Select(p => p with { Brightness = 29, IsForNight = true })];
        await app.Rotation.NextAsync();
        Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
    }

    [Fact]
    public async Task ARareOne_IsFoundAmongMany()
    {
        await using var app = CreateApp(source: new FakeSource("a", 60, Water) { Brightness = i => i < 58 ? IsLight : IsDark });
        await app.LaunchAsync();
        for (var i = 0; i < 4 && app.Rotation.Current?.Brightness != IsDark; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
    }

    [Fact]
    public async Task WhenNoneIsDark_ThirtyAreTriedAtATime()
    {
        await using var app = CreateApp(source: new FakeSource("a", 100, Water) { Brightness = _ => IsLight });

        // First for the change, then to have one ready for the next.
        await app.LaunchAsync();
        Assert.Equal((60, Backup), (app.Internet.SmallDownloads, app.CurrentId));
        await app.PassAsync(TimeSpan.FromMinutes(5));
        Assert.Equal((90, 1), (app.Internet.SmallDownloads, app.Desktop.Applied.Count));
    }

    [Fact]
    public async Task EachPhotoIsMeasuredOnlyOnce_HoweverOftenTheAppStarts()
    {
        await using var app = CreateApp(source: new FakeSource("a", 100, Water) { Brightness = i => i < 4 ? IsDark : IsLight });
        app.Store.SaveSettings();
        List<string> measured = [];
        app.Internet.Answer = url =>
        {
            if (url.AbsolutePath.StartsWith("/small/"))
            {
                measured.Add(url.AbsolutePath);
            }

            return null;
        };
        for (var i = 0; i < 6; i++)
        {
            await app.LaunchAsync();
            await app.PassAsync(HalfHour);
        }

        // By then all are known, so the dark ones come without a search.
        Assert.Equal((100, 100), (measured.Count, measured.Distinct().Count()));
        Assert.Equal((IsDark, null), (app.Rotation.Current!.Brightness, app.Rotation.Problem));
    }

    [Fact]
    public async Task TheUsersOwnPhotos_MayChangeUntilTheNextStart()
    {
        await using var app = CreateApp();
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "Trip")).FullName;
        async Task WriteAsync(string name, int brightness) =>
            await File.WriteAllBytesAsync(Path.Combine(folder, name), await Jpeg.PlainAsync(brightness), TestContext.Current.CancellationToken);
        await WriteAsync("first.jpg", IsDark);
        await WriteAsync("second.jpg", IsLight);
        app.Settings.Categories = [];
        app.Settings.Folders = [new(folder)];
        app.Store.SaveSettings();
        await app.LaunchAsync();
        Assert.Equal("first.jpg", Path.GetFileName(app.Desktop.Path));

        await WriteAsync("second.jpg", IsDark);
        await app.LaunchAsync();
        await app.Rotation.NextAsync();
        Assert.Equal("second.jpg", Path.GetFileName(app.Desktop.Path));
    }

    /// <summary>In time, every dark one was shown. All that's new is too light, which isn't known yet.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenNoNewOneIsDark_EarlierOnesComeAgain_TheOldestFirst(bool isDown)
    {
        await using var app = await CreateWithAllDarkOnesShownAsync();
        string[] shown = [.. app.History.Photos.Reverse().Select(s => s.Photo.Id)];
        Assert.Equal(5, shown.Length);
        app.Internet.Answer = url => isDown && url.AbsolutePath.Contains("light") ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        await app.LaunchAsync();
        for (var i = 0; i < 12; i++)
        {
            await app.PassAsync(HalfHour);
            Assert.Equal((shown[i % 5], IsDark, null), (app.CurrentId, app.Rotation.Current!.Brightness, app.Rotation.Problem));
        }
    }

    [Fact]
    public async Task WhenNewOnesTakeTooLong_AnEarlierOneComesAgain()
    {
        await using var app = await CreateWithAllDarkOnesShownAsync();
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.IsHeld = url => url.AbsolutePath.Contains("light");
        app.Internet.Hold = new TaskCompletionSource().Task;
        var next = app.Rotation.NextAsync();
        await TestApp.Until(() => app.Internet.Held > 0);
        app.Clock.Advance(TimeSpan.FromSeconds(45));
        await next.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((6, IsDark, null), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness, app.Rotation.Problem));
    }

    /// <summary>One category of two has no dark ones, or one source of two.</summary>
    [Theory]
    [InlineData(Tropical, 3, 6)]
    [InlineData(NightSky, 1, 3)]
    public async Task WhereNoneIsDark_OnlyAFewAreTried(string category, int sources, int few)
    {
        var light = Enumerable.Range(0, sources).Select(i => new FakeSource($"light{i}", 100, category) { Brightness = _ => IsLight });
        await using var app = CreateApp(source: [.. light, new FakeSource("dark", 100, NightSky) { Brightness = _ => IsDark }]);
        app.Settings.Categories = [Tropical, NightSky];
        await app.LaunchAsync();
        for (var i = 0; i < 10; i++)
        {
            var before = app.Internet.SmallDownloads;
            await app.PassAsync(HalfHour);
            Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
            Assert.InRange(app.Internet.SmallDownloads - before, 1, few + 1);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutASmallCopy_ThePhotoItselfIsMeasured_AndLoadedOnlyOnce(bool isListed)
    {
        await using var app = CreateApp(source: new FakeSource("a", 12, Water) { Brightness = i => i % 2 == 0 ? IsDark : IsLight, HasSmallCopies = isListed });
        List<string> asked = [];
        app.Internet.Answer = url =>
        {
            asked.Add(url.AbsolutePath);
            return url.AbsolutePath.StartsWith("/small/") ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        };
        await app.LaunchAsync();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(IsDark, app.Rotation.Current!.Brightness);
            await app.PassAsync(HalfHour);
        }

        Assert.Equal(asked.Count, asked.Distinct().Count());
    }

    [Fact]
    public async Task APhotoOfTheWrongShape_IsLoadedOnlyOnce()
    {
        await using var app = CreateApp(source: new FakeSource("a", 6, Water) { Brightness = i => i < 3 ? IsDark : IsLight });
        var upright = await Jpeg.CreateAsync(1080, 1920);
        List<string> asked = [];
        app.Internet.Answer = url =>
        {
            asked.Add(url.AbsolutePath);
            return url.AbsolutePath is "/a-Water-0.jpg" or "/a-Water-1.jpg" ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(upright) } : null;
        };
        await app.LaunchAsync();
        Assert.Equal((1, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
        Assert.Equal(asked.Count, asked.Distinct().Count());
    }

    [Fact]
    public async Task TheUsersOwnPhotos_AreMeasuredToo()
    {
        await using var app = CreateApp();
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "Trip")).FullName;
        for (var i = 0; i < 8; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, i < 4 ? $"night {i}.jpg" : $"day {i}.jpg"), await Jpeg.PlainAsync(i < 4 ? IsDark : IsLight), TestContext.Current.CancellationToken);
        }

        app.Settings.Categories = [];
        app.Settings.Folders = [new(folder)];
        await app.LaunchAsync();
        for (var i = 0; i < 7; i++)
        {
            await app.PassAsync(HalfHour);
        }

        Assert.Equal(8, app.Desktop.Applied.Count);
        Assert.Equal(4, app.Desktop.Applied.Distinct().Count());
        Assert.All(app.Desktop.Applied, path => Assert.StartsWith("night", Path.GetFileName(path)));
        Assert.Equal(0, app.Internet.Downloads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheUsersOwnPhotosThatCannotBeOpened_AreSkipped(bool isOn)
    {
        await using var app = CreateApp();
        app.Settings.DarkAtNight = isOn;
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "Trip")).FullName;

        // Blue counts for little, so without the other colors it's dark.
        var others = isOn ? 0 : 1;
        var picture = await PngAsync((x, y) => ((x * 255 / 1920 ^ y) * others, (x * 255 / 1920 ^ y) * others, x * 255 / 1920 ^ y));
        var whole = Path.Combine(folder, "whole.png");
        await File.WriteAllBytesAsync(whole, picture, TestContext.Current.CancellationToken);

        // The second half is empty, as after a copy that broke off. They still have a size, so only opening them tells. Windows
        // opens smaller ones in spite of that.
        Assert.InRange(picture.Length, 200_000, 300_000);
        Array.Clear(picture, picture.Length / 2, picture.Length - (picture.Length / 2));
        for (var i = 0; i < 8; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, $"damaged {i}.png"), picture, TestContext.Current.CancellationToken);
        }

        // The good one was shown already, so it comes last.
        app.Store.History.Add(LocalPhotos.IdFor(whole));
        app.Settings.Categories = [];
        app.Settings.Folders = [new(folder)];
        await app.LaunchAsync();
        Assert.Equal(whole, app.Desktop.Path);
        Assert.Null(app.Rotation.Problem);
    }

    [Fact]
    public async Task WhilePaused_ThePhotoStays_AndOneThatIsTooLightGoesOnResuming()
    {
        await using var app = await CreateWithLightPhotoAsync();
        await app.Rotation.PauseAsync();
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        await app.PassAsync(TimeSpan.FromHours(5));
        Assert.Equal((1, null), (app.Desktop.Applied.Count, app.Rotation.NextChange));

        await app.Rotation.ResumeAsync();
        Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
    }

    [Fact]
    public async Task ABackgroundTheUserChose_Stays_HoweverBrightItIs()
    {
        await using var app = await CreateWithLightPhotoAsync();
        const string theirs = @"C:\Users\me\Pictures\beach.jpg";
        app.Desktop.Path = theirs;
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        Assert.Equal(PauseReason.DesktopChanged, app.Rotation.Pause);

        // They keep it for one more interval.
        await app.Rotation.ResumeAsync();
        await app.Rotation.WakeAsync();
        Assert.Equal((theirs, PauseReason.None), (app.Desktop.Path, app.Rotation.Pause));
        await app.PassAsync(HalfHour);
        Assert.Equal((2, IsDark), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness));
    }

    [Theory]
    [InlineData("there's no photo yet")]
    [InlineData("the one showing is too light")]
    [InlineData("the time is up for a light one that was brought back")]
    [InlineData("the time is up for a background of their own")]
    public async Task Offline_TheOneThatComesWithTheAppShows_UntilThereIsAnother(string when)
    {
        var isFirst = when.Contains("no photo");
        await using var app = isFirst ? CreateApp() : await CreateWithLightPhotoAsync();
        app.Internet.IsDown = true;
        if (isFirst)
        {
            await app.LaunchAsync();
        }
        else if (when.Contains("showing"))
        {
            app.DropReadyPhotos();
            await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        }
        else
        {
            if (when.Contains("brought back"))
            {
                app.Store.State.Current = app.Rotation.Current! with { IsForNight = true };
            }
            else
            {
                app.Desktop.Path = @"C:\Users\me\Pictures\beach.jpg";
                await app.Rotation.DesktopChangedAsync();
                await app.Rotation.ResumeAsync();
            }

            app.DropReadyPhotos();
            await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
            Assert.Single(app.Desktop.Applied);
            await app.PassAsync(HalfHour);
        }

        await app.Rotation.Filling;
        var count = isFirst ? 1 : 2;
        Assert.Equal((Backup, count, Trouble.NoDarkPhoto), (app.CurrentId, app.Desktop.Applied.Count, app.Rotation.Problem));
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(5), app.Rotation.NextChange);

        app.Internet.IsDown = false;
        await app.Rotation.ReconnectedAsync();
        await app.PassAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal((count + 1, IsDark, null), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness, app.Rotation.Problem));
    }

    [Fact]
    public async Task Offline_ADarkPhotoStays_UntilTheUserHidesIt()
    {
        await using var app = CreateApp();
        await app.LaunchAsync();
        app.DropReadyPhotos();
        app.Internet.IsDown = true;
        await app.Rotation.NextAsync();
        Assert.Equal((1, Trouble.NoDarkPhoto), (app.Desktop.Applied.Count, app.Rotation.Problem));

        // The one that comes with the app can be hidden too, but it stays until there's another.
        for (var i = 0; i < 2; i++)
        {
            await app.Rotation.HideAsync(app.Rotation.Current!);
            await app.Rotation.Filling;
            Assert.Equal((Backup, 2, Trouble.NoDarkPhoto), (app.CurrentId, app.Desktop.Applied.Count, app.Rotation.Problem));
        }
    }

    /// <summary>After a day of light photos, none of the last ten will do. So ten dark ones are kept on top of those.</summary>
    [Fact]
    public async Task ANightOffline_BringsTheDarkPhotosOfTheLastOne_EachInTurn()
    {
        await using var app = CreateApp(source: new FakeSource("a", 150, Water) { Brightness = i => i < 16 ? IsDark : IsLight });
        await app.LaunchAsync();
        async Task PassUntilAsync(int hour, int brightness)
        {
            while (app.Clock.GetLocalNow().Hour != hour)
            {
                await app.PassAsync(HalfHour);
                if (app.Clock.GetLocalNow().Hour != hour)
                {
                    Assert.Equal((brightness, null), (app.Rotation.Current!.Brightness, app.Rotation.Problem));
                }
            }
        }

        await PassUntilAsync(7, IsDark);
        await PassUntilAsync(18, IsLight);
        Assert.Equal(20, Directory.GetFiles(app.Images).Length);
        app.Internet.IsDown = true;
        await PassUntilAsync(19, IsLight);

        var before = app.Desktop.Applied.Count - 1;
        await PassUntilAsync(7, IsDark);
        string[] night = [.. app.Desktop.Applied[before..^1]];
        Assert.Equal((24, 10), (night.Length, night.Distinct().Count()));
        Assert.Equal(night[..10], night[10..20]);

        // By day, any photo will do again.
        Assert.Equal(IsLight, app.Rotation.Current!.Brightness);
    }

    /// <summary>Tropical has a single dark photo. Online it comes whenever it's the category's turn, and it needs no internet.</summary>
    [Fact]
    public async Task Offline_ACategoryWithFewDarkPhotos_DoesNotJumpTheQueue()
    {
        await using var app = CreateApp(source: [
            new FakeSource("dark", 60, NightSky) { Brightness = _ => IsDark },
            new FakeSource("few", 12, Tropical) { Brightness = i => i == 0 ? IsDark : IsLight }]);
        app.Settings.Categories = [NightSky, Tropical];
        app.Settings.DarkByDay = true;
        await app.LaunchAsync();
        for (var i = 0; i < 16; i++)
        {
            await app.PassAsync(HalfHour);
        }

        // That there's no internet only shows once the search has failed, so what's ready by then still comes.
        app.Internet.IsDown = true;
        for (var i = 0; i < 4; i++)
        {
            await app.PassAsync(HalfHour);
        }

        for (var i = 0; i < 24; i++)
        {
            var next = app.History.Photos.Select(s => s.Photo).Last(p => File.Exists(p.FilePath));
            await app.PassAsync(HalfHour);
            Assert.Equal((next.Id, null), (app.CurrentId, app.Rotation.Problem));
        }
    }

    [Fact]
    public async Task OnceHidden_TheOneThatComesWithTheAppStaysAway()
    {
        await using var app = await CreateWithLightPhotoAsync();
        app.DropReadyPhotos();
        app.Internet.IsDown = true;
        app.Settings.HiddenPhotos = [NasaProvider.DarkPhoto];
        await app.Rotation.SetDarkAsync(atNight: true, byDay: false);
        Assert.Equal((1, IsLight, Trouble.NoDarkPhoto), (app.Desktop.Applied.Count, app.Rotation.Current!.Brightness, app.Rotation.Problem));
    }

    [Fact]
    public async Task Offline_TheOneThatComesWithTheAppCanBeBroughtBack()
    {
        await using var app = CreateApp();
        app.Internet.IsDown = true;
        await app.LaunchAsync();
        var ours = app.Rotation.Current!;
        app.Internet.IsDown = false;
        await app.Rotation.NextAsync();
        await app.Rotation.Filling;
        Assert.NotEqual(ours.Id, app.CurrentId);

        // Its copy is among those that are deleted before long.
        File.Delete(ours.FilePath!);
        app.Internet.IsDown = true;
        Assert.True(await app.Rotation.ShowAgainAsync(ours));
        Assert.Equal((ours.FilePath, true), (app.Desktop.Path, File.Exists(ours.FilePath)));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(255, 255, 255, 100)]
    [InlineData(128, 128, 128, 50)]
    [InlineData(255, 0, 0, 30)]
    [InlineData(0, 255, 0, 59)]
    [InlineData(0, 0, 255, 11)]
    public async Task Brightness_IsWhatPeopleSee(byte red, byte green, byte blue, int brightness)
    {
        var picture = await PngAsync((_, _) => (red, green, blue));
        Assert.Equal(brightness, await Brightness.MeasureAsync(await BitmapDecoder.CreateAsync(new MemoryStream(picture).AsRandomAccessStream())));
    }

    /// <summary>The skyline of Denver at noon, loc:2011635036, measures 29 for all its blue sky.</summary>
    [Theory]
    [InlineData(24, true)]
    [InlineData(25, false)]
    [InlineData(29, false)]
    [InlineData(null, false)]
    public void APhotoIsDark_Below25(int? brightness, bool isDark) => Assert.Equal(isDark, Brightness.IsDark(brightness));

    private static async Task<byte[]> PngAsync(Func<int, int, (int Red, int Green, int Blue)> color)
    {
        var pixels = new byte[1920 * 1080 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var (red, green, blue) = color(i / 4 % 1920, i / 4 / 1920);
            (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)blue, (byte)green, (byte)red);
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 1920, 1080, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        await stream.AsStreamForRead().ReadExactlyAsync(bytes);
        return bytes;
    }

    /// <summary>Water has no dark ones and NightSky no others. Only Water is switched on at first.</summary>
    private static FakeSource[] LightAndDark => [new("light", 80, Water) { Brightness = _ => IsLight }, new("dark", 80, NightSky) { Brightness = _ => IsDark }];

    /// <summary>A photo that isn't dark is showing, since any will do so far.</summary>
    private static async Task<TestApp> CreateWithLightPhotoAsync(int hour = 21)
    {
        var app = CreateApp(hour);
        app.Settings.DarkAtNight = false;
        await app.LaunchAsync();
        app.Store.State.Current = app.Rotation.Current! with { Brightness = IsLight };
        return app;
    }

    /// <summary>Five dark ones were shown, and a source of 200 light ones was switched on after that.</summary>
    private static async Task<TestApp> CreateWithAllDarkOnesShownAsync()
    {
        var light = new FakeSource("light", 200, Water) { Brightness = _ => IsLight };
        var app = CreateApp(source: [new FakeSource("dark", 5, Water) { Brightness = _ => IsDark }, light]);
        app.Settings.SourcesOff = [light.All.Single().Id];
        await app.LaunchAsync();
        for (var i = 0; i < 4; i++)
        {
            await app.PassAsync(HalfHour);
        }

        await app.Rotation.SetMixAsync(s => s.SourcesOff = []);
        return app;
    }

    /// <summary>Dark photos are wanted at night, and it's 9 PM. Half of the photos are dark, unless there are other sources.</summary>
    private static TestApp CreateApp(int hour = 21, params FakeSource[] source)
    {
        var app = new TestApp(source.Length > 0 ? source : [new FakeSource("a", 80, Water) { Brightness = i => i % 2 == 0 ? IsDark : IsLight }]);
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, hour, 0, 0, TimeSpan.Zero));
        app.Settings.Categories = [Water];
        app.Settings.DarkAtNight = true;
        return app;
    }
}
