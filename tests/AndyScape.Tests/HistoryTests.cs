using System.Net;
using AndyScape.Models;
using AndyScape.Services;
using Windows.Graphics.Imaging;
using static AndyScape.Models.PhotoCategory;

namespace AndyScape.Tests;

/// <summary>The photos shown lately, and the way back to one of them.</summary>
public class HistoryTests
{
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task PhotosShown_AreKeptWithASmallCopy_TheLatestFirst()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();
        List<ShownPhoto> shown = [new(app.Rotation.Current!, app.Clock.GetUtcNow())];
        for (var i = 0; i < 3; i++)
        {
            await app.PassAsync(HalfHour);
            shown.Insert(0, new(app.Rotation.Current!, app.Clock.GetUtcNow()));
        }

        Assert.Equal(shown, app.History.Photos);
        await app.LaunchAsync();
        Assert.Equal(shown, app.History.Photos);

        Directory.Delete(app.Images, recursive: true);
        foreach (var (photo, _) in shown)
        {
            Assert.Equal((320, 180), await SizeAsync(app.History.PictureOf(photo)!));
        }
    }

    [Fact]
    public async Task ManyPhotosInARow_AllGetTheirSmallCopy()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        for (var i = 0; i < 8; i++)
        {
            await app.Rotation.NextAsync();
        }

        await app.Rotation.Filling;
        Assert.Equal(9, app.History.Photos.Count);
        Assert.All(app.History.Photos, s => Assert.NotNull(app.History.PictureOf(s.Photo with { FilePath = null })));
    }

    [Fact]
    public async Task OnlyTheLastHundredAreKept_AndNoCopyOfTheRest()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        var first = app.History.Photos[^1];
        var copy = app.History.PictureOf(first.Photo with { FilePath = null })!;
        app.Store.Shown = [.. Enumerable.Range(0, 98).Select(i => new ShownPhoto(first.Photo with { Id = $"b:{i}" }, first.ShownUtc)), .. app.Store.Shown];
        await app.PassAsync(HalfHour);
        Assert.Equal(PhotoHistory.Length, app.History.Photos.Count);
        Assert.DoesNotContain(first, app.History.Photos);
        Assert.False(File.Exists(copy));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(copy)!).Length);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task AnEarlierPhoto_ComesBackForAFullInterval(bool isStillHere, int downloads)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);
        var earlier = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        await app.PassAsync(TimeSpan.FromMinutes(20));
        var upcoming = app.Store.State.Upcoming;
        if (!isStillHere)
        {
            File.Delete(earlier.FilePath!);
        }

        var before = app.Internet.Downloads;
        Assert.True(await app.Rotation.ShowAgainAsync(earlier));
        await app.Rotation.Filling;
        Assert.Equal((earlier.Id, earlier.FilePath, before + downloads), (app.CurrentId, app.Desktop.Path, app.Internet.Downloads));
        Assert.Equal(app.Desktop.Applied, app.Desktop.OnLockScreen);
        Assert.Equal(app.Clock.GetUtcNow() + HalfHour, app.Rotation.NextChange);
        Assert.Equal(upcoming, app.Store.State.Upcoming);

        // It moved up rather than being there twice, and won't come again soon.
        Assert.Equal((3, earlier.Id), (app.History.Photos.Count, app.History.Photos[0].Photo.Id));
        Assert.Equal(earlier.Id, app.Store.History[^1]);
        await app.PassAsync(HalfHour);
        Assert.Equal(upcoming[0].Id, app.CurrentId);
    }

    [Fact]
    public async Task AnEarlierPhotoThatIsNextInLine_ComesOnlyOnce()
    {
        await using var app = new TestApp(new FakeSource("a", 4, Space));
        await app.LaunchAsync();
        for (var i = 0; i < 4; i++)
        {
            await app.PassAsync(HalfHour);
        }

        var next = app.Store.State.Upcoming[0];
        Assert.Contains(next.Id, app.History.Photos.Select(s => s.Photo.Id));
        Assert.True(await app.Rotation.ShowAgainAsync(next));
        await app.Rotation.Filling;
        await app.PassAsync(HalfHour);
        Assert.NotEqual(next.Id, app.CurrentId);
    }

    [Theory]
    [InlineData("it was taken off the web")]
    [InlineData("there's no internet")]
    [InlineData("Windows refuses it")]
    public async Task APhotoThatCannotComeBack_LeavesEverythingAsItIs(string why)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var earlier = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        await app.PassAsync(TimeSpan.FromMinutes(20));
        var (current, next, upcoming, history) = (app.Rotation.Current, app.Rotation.NextChange, app.Store.State.Upcoming, app.History.Photos);
        File.Delete(earlier.FilePath!);
        app.Internet.Answer = _ => why.Contains("web") ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        app.Internet.IsDown = why.Contains("internet");
        app.Desktop.Failure = why.Contains("Windows") ? new UnauthorizedAccessException("Not allowed.") : null;

        Assert.False(await app.Rotation.ShowAgainAsync(earlier));
        Assert.Equal((current, next, false), (app.Rotation.Current, app.Rotation.NextChange, app.Rotation.IsBusy));
        Assert.Equal((upcoming, history), (app.Store.State.Upcoming, app.History.Photos));
        Assert.Equal((current!.FilePath, 2), (app.Desktop.Path, app.Desktop.Applied.Count));

        app.Desktop.Failure = null;
        await app.PassAsync(TimeSpan.FromMinutes(10));
        Assert.Equal(upcoming[0].Id, app.CurrentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhilePaused_AnEarlierPhotoComesBackAndStays(bool hasOther)
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var earlier = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        if (hasOther)
        {
            app.Desktop.Path = @"C:\Users\me\Pictures\dog.jpg";
            await app.Rotation.DesktopChangedAsync();
        }
        else
        {
            await app.Rotation.PauseAsync();
        }

        Assert.True(await app.Rotation.ShowAgainAsync(earlier));
        await app.PassAsync(TimeSpan.FromHours(3));
        Assert.Equal((earlier.FilePath, PauseReason.User, null), (app.Desktop.Path, app.Rotation.Pause, app.Rotation.NextChange));
    }

    [Fact]
    public async Task PausingWhileAnEarlierPhotoLoads_LeavesTheDesktopAlone()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        await app.LaunchAsync();
        var earlier = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        File.Delete(earlier.FilePath!);
        var answer = new TaskCompletionSource();
        app.Internet.Hold = answer.Task;
        var back = app.Rotation.ShowAgainAsync(earlier);
        await TestApp.Until(() => app.Internet.Held == 1);
        var pause = app.Rotation.PauseAsync();
        answer.SetResult();
        await pause;
        Assert.False(await back);
        Assert.Equal((2, PauseReason.User, false), (app.Desktop.Applied.Count, app.Rotation.Pause, app.Rotation.IsBusy));
    }

    [Fact]
    public async Task MyPhotos_ComeBackFromWhereTheyAre()
    {
        await using var app = new TestApp();
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "mine")).FullName;
        foreach (var name in new[] { "dog.jpg", "cat.jpg" })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), await Jpeg.WallpaperAsync(), TestContext.Current.CancellationToken);
        }

        app.Settings.Categories = [];
        app.Settings.Folders = [new PhotoFolder(folder)];
        await app.LaunchAsync();
        var earlier = app.Rotation.Current!;
        await app.PassAsync(HalfHour);
        Assert.NotEqual(earlier.Id, app.CurrentId);
        Assert.Equal(earlier.FilePath, app.History.PictureOf(earlier));
        Assert.True(await app.Rotation.ShowAgainAsync(earlier));
        Assert.Equal(earlier.FilePath, app.Desktop.Path);

        var other = app.History.Photos[1].Photo;
        File.Delete(other.FilePath!);
        Assert.Null(app.History.PictureOf(other));
        Assert.False(await app.Rotation.ShowAgainAsync(other));
        Assert.Equal(earlier.FilePath, app.Desktop.Path);
    }

    [Fact]
    public async Task AfterAnUpdate_TheHistoryStartsWithThePhotoThatIsShowing()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        await app.LaunchAsync();
        await app.PassAsync(HalfHour);

        // Up to version 1.0.11 there was none.
        File.Delete(Path.Combine(app.Folder, "data", "shown.json"));
        Directory.Delete(Path.Combine(app.Folder, "data", "Cache", "Small"), recursive: true);
        await app.LaunchAsync();
        Assert.Equal(app.Rotation.Current, Assert.Single(app.History.Photos).Photo);
        Assert.Equal((320, 180), await SizeAsync(app.History.PictureOf(app.Rotation.Current! with { FilePath = null })!));
    }

    [Fact]
    public async Task APhotoStoredOnItsSide_IsUprightInItsSmallCopy()
    {
        await using var app = new TestApp(new FakeSource("a", 20, Space));
        app.Store.History.Add("not the very first launch");
        var lying = await Jpeg.CreateAsync(1080, 1920, orientation: 6);
        app.Internet.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(lying) };
        await app.LaunchAsync();
        Assert.Equal((320, 180), await SizeAsync(app.History.PictureOf(app.Rotation.Current! with { FilePath = null })!));
    }

    private static async Task<(int Width, int Height)> SizeAsync(string path)
    {
        await using var file = File.OpenRead(path);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        return ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
    }
}
