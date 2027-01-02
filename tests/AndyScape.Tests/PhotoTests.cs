using System.Net;
using System.Runtime.InteropServices;
using AndyScape.Models;
using AndyScape.Providers;
using AndyScape.Services;
using Windows.Graphics.Imaging;
using static AndyScape.Models.PhotoCategory;

namespace AndyScape.Tests;

public class PhotoTests
{
    [Fact]
    public async Task AFolderOfThree_Cycles_AsksNoSource_AndLeavesTheFilesAlone()
    {
        var source = new FakeSource("a", 40, Space);
        await using var app = new TestApp(source);
        var files = await AddPhotosAsync(app, "Trip", "one.jpg", "two.jpg", "three.jpg");
        var before = files.Select(f => (File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)).ToArray();
        app.Settings.Categories = [];
        app.Settings.Folders = [new(Path.GetDirectoryName(files[0])!)];
        await app.LaunchAsync();
        for (var i = 0; i < 8; i++)
        {
            await app.PassAsync(TimeSpan.FromMinutes(30));
        }

        Assert.Equal(9, app.Desktop.Applied.Count);
        Assert.All(app.Desktop.Applied.Zip(app.Desktop.Applied.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
        Assert.Equal(files.Order(), app.Desktop.Applied.Distinct().Order());
        Assert.Equal((0, 0), (source.Requests, app.Internet.Downloads));
        Assert.Equal(before, files.Select(f => (File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)));
    }

    [Fact]
    public async Task AFolderOfOne_StaysWithoutAnError()
    {
        await using var app = new TestApp();
        var files = await AddPhotosAsync(app, "Trip", "only.jpg");
        app.Settings.Categories = [];
        app.Settings.Folders = [new(Path.GetDirectoryName(files[0])!)];
        await app.LaunchAsync();
        await app.PassAsync(TimeSpan.FromMinutes(30));
        Assert.Single(app.Desktop.Applied);
        Assert.Null(app.Rotation.Problem);
        Assert.Equal(app.Clock.GetUtcNow() + TimeSpan.FromMinutes(30), app.Rotation.NextChange);
    }

    [Fact]
    public async Task HidingPhotosOfYourOwn_LeavesTheFilesAlone_AndSaysWhenNoneIsLeft()
    {
        await using var app = new TestApp();
        var files = await AddPhotosAsync(app, "mine", "one.jpg", "two.jpg");
        app.Settings.Categories = [];
        app.Settings.Folders = [new PhotoFolder(Path.Combine(app.Folder, "mine"))];
        await app.LaunchAsync();

        var first = app.Rotation.Current!;
        await app.Rotation.HideAsync(first);
        Assert.NotEqual(first.Id, app.CurrentId);
        await app.PassAsync(TimeSpan.FromMinutes(30));
        Assert.NotEqual(first.Id, app.CurrentId);
        Assert.Null(app.Rotation.Problem);

        await app.Rotation.HideAsync(app.Rotation.Current!);
        Assert.Equal(Trouble.NoPhoto, app.Rotation.Problem);
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public async Task NewPhotosInAFolder_AreFound_AndSubfoldersAreOptional()
    {
        await using var app = new TestApp();
        var files = await AddPhotosAsync(app, "Trip", "one.jpg", @"Day 2\two.jpg");
        var folder = new PhotoFolder(Path.GetDirectoryName(files[0])!);
        var flat = folder with { IncludeSubfolders = false };
        using var own = new LocalPhotos();
        await own.SetFoldersAsync([folder, flat]);
        Assert.Equal((2, 1), (own.Contents(folder)!.Photos, own.Contents(flat)!.Photos));

        await AddPhotosAsync(app, "Trip", "three.jpg");
        await TestApp.Until(() => own.Contents(folder)!.Photos == 3);
    }

    [Fact]
    public async Task AnIPhonesPhotos_AreUsed_WhereWindowsCanOpenThem()
    {
        await using var app = new TestApp();
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "Trip")).FullName;
        var file = Path.Combine(folder, "IMG_E0123.HEIC");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "iphone.heic"), file);
        app.Settings.Categories = [];
        app.Settings.Folders = [new(folder)];
        await app.LaunchAsync();

        // Windows 11 comes with the codec for them, but GitHub's Windows Server doesn't.
        if (await OpensAsync(file))
        {
            Assert.Equal([file], app.Desktop.Applied);
            Assert.Equal(("Trip", 1920, 1080), (app.Rotation.Current!.Title, app.Rotation.Current.Width, app.Rotation.Current.Height));
        }
        else
        {
            Assert.Empty(app.Desktop.Applied);
            Assert.Null(app.Rotation.Current);
        }
    }

    [Fact]
    public async Task AMissingFolder_IsSkipped_AndUsedOnceItReturns()
    {
        await using var app = new TestApp();
        var folder = new PhotoFolder(Path.Combine(app.Folder, "Trip"));
        using var own = new LocalPhotos();
        await own.SetFoldersAsync([folder]);
        Assert.True(own.Contents(folder)!.IsMissing);
        Assert.Null(await own.PickAsync(_ => false, [], TestContext.Current.CancellationToken));

        await AddPhotosAsync(app, "Trip", "one.jpg");
        Assert.NotNull(await own.PickAsync(_ => false, [], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LandscapePhotosAreChosenBeforeUprightOnes()
    {
        await using var app = new TestApp();
        var folder = Directory.CreateDirectory(Path.Combine(app.Folder, "Phone")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "IMG_0001.jpg"), await Jpeg.CreateAsync(1080, 1920), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(folder, "IMG_0002.jpg"), await Jpeg.CreateAsync(1920, 1080), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "broken.jpg"), "not a photo", TestContext.Current.CancellationToken);
        using var own = new LocalPhotos();
        await own.SetFoldersAsync([new(folder)]);
        var photo = await own.PickAsync(_ => false, [], TestContext.Current.CancellationToken);
        Assert.EndsWith("IMG_0002.jpg", photo!.FilePath);
        Assert.Equal("Phone", photo.Title);
        photo = await own.PickAsync(id => id.EndsWith("img_0002.jpg"), [], TestContext.Current.CancellationToken);
        Assert.EndsWith("IMG_0001.jpg", photo!.FilePath);
    }

    [Fact]
    public async Task TheCacheKeepsTenFiles_IncludingTheOnesInUse()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        for (var i = 0; i < 14; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        Assert.Equal(10, Directory.GetFiles(app.Images).Length);
        Assert.True(File.Exists(app.Rotation.Current!.FilePath));
        Assert.All(app.Store.State.Upcoming, p => Assert.True(File.Exists(p.FilePath)));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("not an image")]
    [InlineData("too small")]
    [InlineData("too large")]
    [InlineData("not secure")]
    [InlineData("missing")]
    public async Task ABadDownload_IsNeverUsed_AndLeavesNothingBehind(string problem)
    {
        await using var app = new TestApp();
        var good = await Jpeg.WallpaperAsync();
        var small = await Jpeg.CreateAsync(1280, 720);
        app.Internet.Answer = _ => problem switch
        {
            "truncated" => Bytes(good[..(good.Length / 2)]),
            "not an image" => Bytes("<html>Sign in to this Wi-Fi network</html>"u8.ToArray()),
            "too small" => Bytes(small),
            "too large" => Bytes([.. good, .. new byte[PhotoRules.MaxBytes]]),
            "not secure" => new HttpResponseMessage { Content = new ByteArrayContent(good), RequestMessage = new(HttpMethod.Get, "http://example.com/a.jpg") },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        var cache = new ImageCacheService(new HttpClient(app.Internet), app.Store);
        var photo = new Photo { Id = "a:1", Source = "a", Category = Space, Title = "A photo", ImageUrl = "https://pd.w.org/1.jpg" };
        Assert.Null(await cache.DownloadAsync(photo, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(app.Images));

        static HttpResponseMessage Bytes(byte[] bytes) => new() { Content = new ByteArrayContent(bytes) };
    }

    [Theory]
    [InlineData(1920, 1080, 6, false)]
    [InlineData(1080, 1920, 8, true)]
    [InlineData(1920, 1080, 3, true)]
    public async Task PhotosStoredOnTheirSide_AreJudgedTheRightWayUp(int width, int height, int orientation, bool fits)
    {
        await using var app = new TestApp();
        var stored = await Jpeg.CreateAsync(width, height, orientation: orientation);
        app.Internet.Answer = _ => new HttpResponseMessage { Content = new ByteArrayContent(stored) };
        var cache = new ImageCacheService(new HttpClient(app.Internet), app.Store);
        var photo = new Photo { Id = "a:1", Source = "a", Category = Space, Title = "A photo", ImageUrl = "https://pd.w.org/1.jpg" };
        var ready = await cache.DownloadAsync(photo, TestContext.Current.CancellationToken);
        Assert.Equal(fits ? "1920 x 1080" : "", ready is null ? "" : $"{ready.Width} x {ready.Height}");
        Assert.Equal(fits, !cache.Unusable.Contains("a:1"));
    }

    [Fact]
    public async Task ABadPhoto_IsReplacedByAnother()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        app.Settings.Categories = [Water];
        var bad = 0;
        app.Internet.Answer = _ => bad++ < 1 ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        await app.LaunchAsync();
        Assert.NotNull(app.Rotation.Current);
        Assert.Null(app.Rotation.Problem);
    }

    [Fact]
    public async Task PhotosThatDoNotSuitADesktop_AreTurnedDownOnce()
    {
        await using var app = new TestApp(new FakeSource("a", 12, Water));
        app.Settings.Categories = [Water];
        var square = await Jpeg.CreateAsync(2000, 2000);
        List<string> asked = [];
        app.Internet.Answer = url =>
        {
            asked.Add(url.AbsolutePath);
            return asked.Count % 3 == 0 ? null : new HttpResponseMessage { Content = new ByteArrayContent(square) };
        };
        await app.LaunchAsync();
        await app.Rotation.NextAsync();
        await app.Rotation.Filling;
        Assert.Null(app.Rotation.Problem);
        Assert.Equal(12, asked.Count);
        Assert.Equal(12, asked.Distinct().Count());
    }

    [Fact]
    public async Task WithoutALargeCopy_TheOriginalIsUsed_AndTheCreditComesFromTheFile()
    {
        await using var app = new TestApp();
        var original = await Jpeg.CreateAsync(1920, 1080, credit: "ESA/Hubble & NASA, J. LeeAcknowledgement: M. Zamani");
        app.Internet.Answer = url => url.AbsolutePath == "/original.jpg" ? new HttpResponseMessage { Content = new ByteArrayContent(original) } : new HttpResponseMessage(HttpStatusCode.NotFound);
        var cache = new ImageCacheService(new HttpClient(app.Internet), app.Store);
        var photo = new Photo { Id = "esa/hubble:heic1509a", Source = "ESA/Hubble", Category = Space, Title = "Westerlund 2", ImageUrl = "https://pd.w.org/copy.jpg", OtherImageUrl = "https://pd.w.org/original.jpg" };
        for (var i = 0; i < 2; i++)
        {
            var ready = await cache.DownloadAsync(photo, TestContext.Current.CancellationToken);
            Assert.Equal((1920, 1080, "ESA/Hubble & NASA, J. Lee. Acknowledgement: M. Zamani"), (ready!.Width, ready.Height, ready.Credit));
        }

        Assert.Equal(2, app.Internet.Downloads);
    }

    [Fact]
    public async Task ASourceThatFails_IsLeftAloneForAsLongAsItAsks_WhileOthersCarryOn()
    {
        var busy = new FakeSource("busy", 40, Water) { Failure = new SourceException("429", TimeSpan.FromHours(2)) };
        await using var app = new TestApp(busy, new FakeSource("b", 100, Water));
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        for (var i = 0; i < 3 || busy.Requests == 0; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        for (var i = 0; i < 6; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
        }

        Assert.Equal(1, busy.Requests);
        Assert.StartsWith("b:", app.CurrentId);
    }

    [Fact]
    public async Task DamagedSettings_AreSetAsideAndTheAppStartsOver()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        var file = Path.Combine(app.Folder, "data", "settings.json");
        await File.WriteAllTextAsync(file, "{ \"intervalMinutes\": 6", TestContext.Current.CancellationToken);
        var store = new SettingsService(Path.Combine(app.Folder, "data"));
        Assert.Equal(30, store.Settings.IntervalMinutes);
        Assert.True(File.Exists(file + ".bad"));
    }

    [Fact]
    public async Task APhotoThatFailsJustAsItIsStopped_WasOnlyStopped()
    {
        await using var app = new TestApp();
        using var stop = new CancellationTokenSource();
        app.Internet.Answer = _ =>
        {
            stop.Cancel();
            return new HttpResponseMessage { RequestMessage = new(HttpMethod.Get, "http://example.com/a.jpg") };
        };
        var cache = new ImageCacheService(new HttpClient(app.Internet), app.Store);
        var photo = new Photo { Id = "a:1", Source = "a", Category = Space, Title = "A photo", ImageUrl = "https://pd.w.org/1.jpg" };
        await Assert.ThrowsAsync<OperationCanceledException>(() => cache.DownloadAsync(photo, stop.Token));
        Assert.Empty(cache.Unusable);
    }

    [Fact]
    public async Task HowBrightPhotosAre_IsKept_UpToALimit_ButNotOfTheUsersOwn()
    {
        await using var app = new TestApp();
        app.Store.Brightness["a:1"] = 20;
        app.Store.Brightness[LocalPhotos.IdFor(@"C:\Trip\night.jpg")] = 10;
        app.Store.SaveBrightness();
        Assert.Equal([new("a:1", 20)], new SettingsService(app.Store.Folder).Brightness);

        for (var i = 0; i < SettingsService.MaxMeasured; i++)
        {
            app.Store.Brightness[$"b:{i}"] = 60;
        }

        app.Store.SaveBrightness();
        Assert.Equal(SettingsService.MaxMeasured, new SettingsService(app.Store.Folder).Brightness.Count);
    }

    [Fact]
    public async Task Settings_AreSaved_WhileSomethingElseReadsTheFile()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Space));
        app.Store.SaveSettings();
        var scanner = File.OpenRead(Path.Combine(app.Folder, "data", "settings.json"));
        var scanned = Task.Delay(75, TestContext.Current.CancellationToken).ContinueWith(_ => scanner.Dispose(), TaskScheduler.Default);
        app.Settings.IntervalMinutes = 60;
        app.Store.SaveSettings();
        await scanned;
        Assert.Equal(60, new SettingsService(Path.Combine(app.Folder, "data")).Settings.IntervalMinutes);
    }

    [Theory]
    [InlineData("Dülmen, Wildpark -- 2015 -- 8894-8.jpg", "Dülmen, Wildpark")]
    [InlineData("File:Mount Rainier from above Myrtle Falls 2025-08-12.jpg", "Mount Rainier from above Myrtle Falls")]
    [InlineData("File:Lake_Bondhus_Norway_2862.jpg", "Lake Bondhus Norway")]
    [InlineData("File:Moraine Lake 17092005 (cropped).jpg", "Moraine Lake")]
    [InlineData("File:Paestum, Italia, 2023-03-26, DD 86-88 HDR.jpg", "Paestum, Italia")]
    [InlineData("File:ET Afar asv2018-01 img48 Dallol.jpg", "ET Afar Dallol")]
    public void FileNames_BecomeTitles(string file, string title) => Assert.Equal(title, PhotoRules.TitleFromFileName(file));

    [Theory]
    [InlineData("Star studded sunset", true)]
    [InlineData("The Whirlpool Galaxy", true)]
    [InlineData("Webb spectra reach new milestone", false)]
    [InlineData("DS Tucanae A System (Artist's Concept)", false)]
    [InlineData("ESPRESSO in the ESO cleanroom", false)]
    [InlineData("MICADO agreement signed", false)]
    public void Titles_ThatAreNotOfPhotos_AreRecognized(string title, bool photo) => Assert.Equal(photo, PhotoRules.LooksLikePhoto(title));

    [Theory]
    [InlineData("Star studded sunset", true)]
    [InlineData("ARC-2010-ACD10-0054-011", false)]
    [InlineData("iss067e189024", false)]
    [InlineData("KENNEDY SPACE CENTER, FLA.", false)]
    public void FileNumbersAndHeadlines_AreNotTitles(string title, bool words) => Assert.Equal(words, PhotoRules.HasWords(title));

    [Theory]
    [InlineData("Snow-capped mountains rise above a green valley.", true)]
    [InlineData("View of mountains, Mammoth Lakes, California", true)]
    [InlineData("Skier on mountain, Mammoth Lakes, California", false)]
    [InlineData("A person stands beside a turquoise lake.", false)]
    [InlineData("Trail signs on the mountain", false)]
    public void Views_AreToldFromEverythingElse(string text, bool scenic) => Assert.Equal(scenic, PhotoRules.LooksScenic(text));

    [Theory]
    [InlineData("The Whirlpool Galaxy", "", Space)]
    [InlineData("Gemini South Captures Toby Jug Nebula", "", Space)]
    [InlineData("The southern Milky Way above ALMA", "", NightSky)]
    [InlineData("Radiance of Milky Way over La Silla", "", NightSky)]
    [InlineData("Galactic Dance", "Two galaxies pull at each other.", Space)]
    [InlineData("Ribbons of Light", "Star trails circle above the summit.", NightSky)]
    [InlineData("ALMA’s solitude", "The antennas on the Chajnantor plateau study distant galaxies.", null)]
    public void ObservatoryPhotos_AreSortedIntoSpaceAndNightSky(string title, string description, string? category) =>
        Assert.Equal(category, FeedProvider.Sort(title, description));

    [Theory]
    [InlineData("This Photo was taken by Ann Lee. Feel free to use my photos, but please credit me.", "Ann Lee")]
    [InlineData("Photo by: Ann Lee", "Ann Lee")]
    [InlineData("© Ann Lee / CC BY-SA 4.0", "Ann Lee / CC BY-SA 4.0")]
    [InlineData("ESO/S. Brunier", "ESO/S. Brunier")]
    public void Credits_AreOnlyNames(string text, string credit) => Assert.Equal(credit, PhotoRules.Credit(text));

    [Theory]
    [InlineData("A turquoise lake surrounded by snowy peaks, seen at noon.", "A turquoise lake")]
    [InlineData("Culebra Beach in Puerto Rico.", "Culebra Beach in Puerto Rico")]
    [InlineData("snow-capped mountains rise above the clouds", "Snow-capped mountains")]
    [InlineData("Sunrise, seen from the summit of Mount Rinjani", "Sunrise, seen from the summit of Mount Rinjani")]
    public void Descriptions_MakeTitles(string text, string title) => Assert.Equal(title, PhotoRules.FirstPhrase(text));

    [Fact]
    public void LongText_IsCutAfterASentenceOrWord()
    {
        Assert.Equal("The first sentence ends here.", PhotoRules.Shorten("The first sentence ends here. The second one goes on for longer.", 45));
        Assert.Equal("One long sentence that…", PhotoRules.Shorten("One long sentence that never seems to end at all", 26));
        Assert.Equal("Peaks & lakes", PhotoRules.PlainText("<p>Peaks  &amp;\n<b>lakes</b></p>"));
    }

    private static async Task<bool> OpensAsync(string file)
    {
        try
        {
            await using var stream = File.OpenRead(file);
            var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
            await decoder.GetPixelDataAsync();
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static async Task<string[]> AddPhotosAsync(TestApp app, string folder, params string[] names)
    {
        var files = names.Select(n => Path.Combine(app.Folder, folder, n)).ToArray();
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, await Jpeg.WallpaperAsync());
        }

        return files;
    }
}
