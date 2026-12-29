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
        Lists = new SourceLists(Store.Settings, _shipped, [new FakeProvider(Sources)], Path.Combine(Folder, "data", "Cache", "Sources"), Clock);
        Picker = new PhotoPicker(Store.Settings, Lists, own);
        Rotation = new RotationService(Store, Picker, new ImageCacheService(http, Images), own, Desktop, Clock);
        _runs.Add(Rotation);
        _folders.Add(own);
        await Rotation.InitializeAsync();
        await Rotation.Filling;
    }

    public async Task LaunchAndStartAsync()
    {
        await LaunchAsync();
        await Rotation.StartAsync();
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

    public IEnumerable<PhotoSource> All => categories.Select(c => new PhotoSource(c, SourceKind.Feed, $"https://{Site ?? name}.example/{name}", name));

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
                ImageUrl = $"https://pd.w.org/{name}-{category}-{i}.jpg",
            })]);
    }
}

internal sealed class FakeProvider(List<FakeSource> sources) : IPhotoProvider
{
    public SourceKind Kind => SourceKind.Feed;

    public string PageFor(PhotoSource source) => source.Query;

    public Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken) =>
        sources.Single(s => s.All.Any(a => a.Query == source.Query)).GetPhotosAsync(source.Category);
}

/// <summary>Serves the same good JPEG for every photo, unless told otherwise.</summary>
internal sealed class FakeInternet : HttpMessageHandler
{
    public bool IsDown { get; set; }

    public int Downloads { get; private set; }

    /// <summary>Changes the answer for some addresses.</summary>
    public Func<Uri, HttpResponseMessage?> Answer { get; set; } = _ => null;

    /// <summary>Holds every download until it completes.</summary>
    public Task Hold { get; set; } = Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("No such host is known.");
        }

        await Hold.WaitAsync(cancellationToken);
        Downloads++;
        var response = Answer(request.RequestUri!) ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(await Jpeg.WallpaperAsync()) };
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

    public IReadOnlyList<string> GetPaths() => [Path];

    public IReadOnlyList<string> GetAllPaths() => [.. _paths];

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

    public static Task<byte[]> WallpaperAsync() => Wallpaper.Value;

    public static async Task<byte[]> CreateAsync(int width, int height, string? credit = null)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i / 4 % width * 255 / width);
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        if (credit is not null)
        {
            await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet { ["/xmp/photoshop:Credit"] = new(credit, PropertyType.String) });
        }

        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        await stream.AsStreamForRead().ReadExactlyAsync(bytes);
        return bytes;
    }
}
