using AndyScape.Models;
using Windows.Graphics.Imaging;

namespace AndyScape.Services;

/// <summary>
/// What was shown lately. The IDs of many photos keep them from coming back too soon. The last hundred are there in full, for
/// anyone who missed one. Downloads are deleted before long, so each leaves a small copy behind to know it by.
/// </summary>
public sealed class PhotoHistory
{
    public const int Length = 100;
    private const int IdsLength = 1000;
    private const double SmallWidth = 320;

    private readonly SettingsService _store;
    private readonly TimeProvider _clock;
    private readonly string _folder;

    public PhotoHistory(SettingsService store, TimeProvider clock)
    {
        _store = store;
        _clock = clock;
        _folder = Directory.CreateDirectory(Path.Combine(store.Folder, "Cache", "Small")).FullName;
    }

    /// <summary>The last photos shown, the latest first.</summary>
    public IReadOnlyList<ShownPhoto> Photos => _store.Shown;

    /// <summary>The small copies still being made, for tests to wait on.</summary>
    internal Task Copying { get; private set; } = Task.CompletedTask;

    /// <summary>A file to show a photo by, or null if none is left.</summary>
    public string? PictureOf(Photo photo) => new[] { PathFor(photo), photo.FilePath }.FirstOrDefault(File.Exists);

    /// <summary>
    /// Puts a photo first. If it was shown before, it moves up. Its small copy follows in the background, since a large photo
    /// takes up to a second.
    /// </summary>
    public void Add(Photo photo)
    {
        _store.History.Remove(photo.Id);
        _store.History.Add(photo.Id);
        _store.History.RemoveRange(0, Math.Max(0, _store.History.Count - IdsLength));
        _store.SaveHistory();
        _store.Shown = [new(photo, _clock.GetUtcNow()), .. _store.Shown.Where(s => s.Photo.Id != photo.Id).Take(Length - 1)];
        _store.SaveShown();
        Copying = KeepCopiesAsync(photo, Copying);
    }

    private async Task KeepCopiesAsync(Photo photo, Task before)
    {
        // One at a time, however quickly someone clicks.
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            // The user's own stay where they are, so those need none.
            if (!photo.IsOwn && !File.Exists(PathFor(photo)))
            {
                await ShrinkAsync(photo.FilePath!, PathFor(photo));
            }

            var keep = _store.Shown.Select(s => PathFor(s.Photo)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(_folder).Where(f => !keep.Contains(f)))
            {
                ImageCacheService.Delete(file);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Write($"There's no small copy of {photo.Id}: {e.Message}");
        }
    }

    private static async Task ShrinkAsync(string from, string to)
    {
        await using var file = File.OpenRead(from);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        var scale = SmallWidth / decoder.OrientedPixelWidth;
        var size = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Round(decoder.PixelWidth * scale),
            ScaledHeight = (uint)Math.Round(decoder.PixelHeight * scale),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var small = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, size, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        // Not written before it's done: someone may be looking at the list.
        using var copy = new MemoryStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, copy.AsRandomAccessStream());
        encoder.SetSoftwareBitmap(small);
        await encoder.FlushAsync();
        await File.WriteAllBytesAsync(to, copy.ToArray());
    }

    private string PathFor(Photo photo) => Path.Combine(_folder, FileNames.For(photo.Id) + ".jpg");
}
