using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using AndyScape.Models;
using AndyScape.Providers;
using AndyScape.Services;
using Microsoft.Extensions.Time.Testing;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AndyScape.Tests;

/// <summary>The real app without its windows. Only the clock, the internet and the desktop are stand-ins.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly PhotoSource[] _shipped;
    private readonly List<RotationService> _runs = [];
    private readonly List<LocalPhotos> _folders = [];

    /// <param name="sources">Those that ship. More can be answered for by adding them to <see cref="Sources"/>.</param>
    public TestApp(params FakeSource[] sources)
    {
        _shipped = [.. sources.SelectMany(s => s.All)];
        Sources = [.. sources];
        Folder = Directory.CreateTempSubdirectory("AndyScape-test-").FullName;
        Store = new SettingsService(Path.Combine(Folder, "data"));
    }

    public string Folder { get; }

    public string Images => Path.Combine(Folder, "data", "Cache", "Images");

    public List<FakeSource> Sources { get; }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero));

    public FakeInternet Internet { get; } = new();

    public FakeDesktop Desktop { get; } = new();

    public SettingsService Store { get; private set; }

    public SourceLists Lists { get; private set; } = null!;

    public PhotoPicker Picker { get; private set; } = null!;

    public PhotoHistory History { get; private set; } = null!;

    public RotationService Rotation { get; private set; } = null!;

    public Settings Settings => Store.Settings;

    public string? CurrentId => Rotation.Current?.Id;

    /// <summary>Starts the app. Called again, it's a restart: everything is read back from disk.</summary>
    public async Task LaunchAsync()
    {
        if (_runs.Count > 0)
        {
            Rotation.Dispose();
            await Rotation.Filling;
            Store = new SettingsService(Path.Combine(Folder, "data"));
        }

        var http = new HttpClient(Internet);
        var own = new LocalPhotos();
        Lists = new SourceLists(Store.Settings, _shipped, [.. Enum.GetValues<SourceKind>().Select(kind => new FakeProvider(Sources, kind))], Path.Combine(Folder, "data", "Cache", "Sources"), Clock);
        Picker = new PhotoPicker(Store.Settings, Lists, own);
        History = new PhotoHistory(Store, Clock);
        Rotation = new RotationService(Store, Picker, new ImageCacheService(http, Images), own, History, Desktop, Clock);
        _runs.Add(Rotation);
        _folders.Add(own);
        await Rotation.InitializeAsync();
        await Rotation.Filling;
    }

    /// <summary>Lets time pass, then waits for whatever that set off.</summary>
    public async Task PassAsync(TimeSpan time)
    {
        var due = Rotation.NextChange;
        var fires = due is not null && due <= Clock.GetUtcNow() + time;
        Clock.Advance(time);
        if (fires)
        {
            await Until(() => Rotation.NextChange != due && !Rotation.IsBusy);
        }

        await Rotation.Filling;
    }

    /// <summary>Throws away every photo but the one showing, so the next one has to be downloaded.</summary>
    public void DropReadyPhotos()
    {
        foreach (var file in Directory.GetFiles(Images).Where(f => f != Rotation.Current?.FilePath))
        {
            File.Delete(file);
        }

        Store.State.Upcoming = [];
    }

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("Waited 10 seconds for something that didn't happen.");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var run in _runs)
        {
            run.Dispose();
            await Until(() => !run.IsBusy);
            await run.Filling;
        }

        _folders.ForEach(f => f.Dispose());
        Directory.Delete(Folder, recursive: true);
    }
}

/// <summary>A feed with a given number of photos in each category, named like "a:Space-0".</summary>
internal sealed class FakeSource(string name, int count, params string[] categories)
{
    /// <summary>Several can be on the same site.</summary>
    public string? Site { get; init; }

    /// <summary>How bright each photo is, from 0 to 100. Without it, nobody cares.</summary>
    public Func<int, int>? Brightness { get; init; }

    public bool HasSmallCopies { get; init; } = true;

    public SourceKind Kind { get; init; } = SourceKind.Feed;

    public IEnumerable<PhotoSource> All => categories.Select(c => new PhotoSource(c, Kind, $"https://{Site ?? name}.example/{name}", name));

    public int Requests { get; private set; }

    public SourceException? Failure { get; set; }

    public Task<IReadOnlyList<Photo>> GetPhotosAsync(string category)
    {
        Requests++;
        return Failure is not null
            ? Task.FromException<IReadOnlyList<Photo>>(Failure)
            : Task.FromResult<IReadOnlyList<Photo>>([.. Enumerable.Range(0, count).Select(i => new Photo
            {
                Id = $"{name}:{category}-{i}",
                Source = name,
                Category = category,
                Title = $"{category} photo {i}",
                ImageUrl = $"https://pd.w.org/{name}-{category}-{i}.jpg?{Brightness?.Invoke(i)}",
                SmallImageUrl = Brightness is null || !HasSmallCopies ? null : $"https://pd.w.org/small/{name}-{category}-{i}.jpg?{Brightness(i)}",
            })]);
    }
}

internal sealed class FakeProvider(List<FakeSource> sources, SourceKind kind) : IPhotoProvider
{
    public SourceKind Kind => kind;

    public string PageFor(PhotoSource source) => source.Query;

    public Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken) =>
        sources.Single(s => s.All.Any(a => a.Query == source.Query)).GetPhotosAsync(source.Category);
}

/// <summary>Serves the same good JPEG for every photo, unless told otherwise. If the address ends in a brightness, it's that bright.</summary>
internal sealed class FakeInternet : HttpMessageHandler
{
    public bool IsDown { get; set; }

    public int Downloads { get; private set; }

    /// <summary>How many of them were of small copies.</summary>
    public int SmallDownloads { get; private set; }

    /// <summary>Changes the answer for some addresses.</summary>
    public Func<Uri, HttpResponseMessage?> Answer { get; set; } = _ => null;

    /// <summary>Holds every download until it completes, or only those from some addresses.</summary>
    public Task Hold { get; set; } = Task.CompletedTask;

    public Func<Uri, bool> IsHeld { get; set; } = _ => true;

    /// <summary>How many downloads were held so far.</summary>
    public int Held { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("No such host is known.");
        }

        var url = request.RequestUri!;
        if (!Hold.IsCompleted && IsHeld(url))
        {
            Held++;
            await Hold.WaitAsync(cancellationToken);
        }

        var isSmall = url.AbsolutePath.StartsWith("/small/");
        Downloads++;
        SmallDownloads += isSmall ? 1 : 0;
        var photo = !int.TryParse(url.Query.TrimStart('?'), out var brightness) ? Jpeg.WallpaperAsync() : Jpeg.PlainAsync(brightness, isSmall);
        var response = Answer(url) ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(await photo) };
        response.RequestMessage ??= request;
        return response;
    }
}

internal sealed class FakeDesktop : IWallpaperService
{
    // One for each virtual desktop.
    private readonly List<string> _paths = [@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"];
    private int _front;

    /// <summary>What's on the virtual desktop in front.</summary>
    public string Path
    {
        get => _paths[_front];
        set => _paths[_front] = value;
    }

    /// <summary>Every photo AndyScape put on the desktop, in order.</summary>
    public List<string> Applied { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>Windows can't say what's on the desktop, as while Explorer starts.</summary>
    public bool IsSilent { get; set; }

    /// <summary>What's on the lock screen, or null for Spotlight or a slideshow.</summary>
    public string? LockScreen { get; set; }

    public Exception? LockScreenFailure { get; set; }

    /// <summary>Keeps Windows busy with the lock screen until it's done.</summary>
    public Task LockScreenHold { get; set; } = Task.CompletedTask;

    /// <summary>A slideshow goes on, whatever picture an app sets.</summary>
    public bool HasSlideshow { get; set; }

    /// <summary>Every photo AndyScape put on the lock screen, in order.</summary>
    public List<string> OnLockScreen { get; } = [];

    // The app passes this on to the rotation. Tests tell the rotation themselves.
    public event Action? Changed
    {
        add { }
        remove { }
    }

    public IReadOnlyList<string>? GetPaths() => IsSilent ? null : [Path];

    public IReadOnlyList<string> GetAllPaths() => IsSilent ? [] : [.. _paths];

    /// <summary>Brings another virtual desktop to the front. A new one starts with a copy of the background.</summary>
    public void SwitchTo(int desktop)
    {
        while (_paths.Count <= desktop)
        {
            _paths.Add(Path);
        }

        _front = desktop;
    }

    public void Apply(string path)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Applied.Add(path);
        Path = path;
    }

    public string? GetLockScreen() => LockScreen;

    public async Task SetLockScreenAsync(string path)
    {
        await LockScreenHold;
        if (LockScreenFailure is not null)
        {
            throw LockScreenFailure;
        }

        OnLockScreen.Add(path);
        LockScreen = HasSlideshow ? null : "file:///" + path;
    }
}

internal static class Jpeg
{
    private static readonly Lazy<Task<byte[]>> Wallpaper = new(() => CreateAsync(1920, 1080));
    private static readonly ConcurrentDictionary<(int Brightness, bool IsSmall), Lazy<Task<byte[]>>> Plain = [];

    public static Task<byte[]> WallpaperAsync() => Wallpaper.Value;

    /// <summary>The same gray all over, from 0 for black to 100 for white.</summary>
    public static Task<byte[]> PlainAsync(int brightness, bool isSmall = false) =>
        Plain.GetOrAdd((brightness, isSmall), key => new(() => key.IsSmall ? CreateAsync(320, 180, null, key.Brightness) : CreateAsync(1920, 1080, null, key.Brightness))).Value;

    /// <param name="orientation">How to turn it, as cameras note it: 1 is upright, 3 upside down, 6 and 8 on its side.</param>
    public static async Task<byte[]> CreateAsync(int width, int height, string? credit = null, int? brightness = null, int orientation = 1)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(brightness * 255 / 100 ?? i / 4 % width * 255 / width);
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        if (credit is not null)
        {
            await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet { ["/xmp/photoshop:Credit"] = new(credit, PropertyType.String) });
        }

        if (orientation != 1)
        {
            await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet { ["System.Photo.Orientation"] = new((ushort)orientation, PropertyType.UInt16) });
        }

        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        await stream.AsStreamForRead().ReadExactlyAsync(bytes);
        return bytes;
    }
}
