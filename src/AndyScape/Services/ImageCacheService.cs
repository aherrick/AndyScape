using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using AndyScape.Models;
using AndyScape.Providers;
using Windows.Graphics.Imaging;

namespace AndyScape.Services;

/// <summary>Downloads photos, checks them, and keeps the last few on disk.</summary>
public sealed class ImageCacheService
{
    private const int MaxFiles = 10;
    private const int HeadSize = 256 * 1024;
    private static readonly TimeSpan DownloadTime = TimeSpan.FromSeconds(60);
    private static readonly string DarkFile = Path.Combine(AppContext.BaseDirectory, "Assets", "dark.jpg");

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly ConcurrentDictionary<string, bool> _unusable = [];
    private readonly ConcurrentDictionary<string, int> _brightness;

    public ImageCacheService(HttpClient http, SettingsService store)
    {
        _http = http;
        _folder = Directory.CreateDirectory(Path.Combine(store.Folder, "Cache", "Images")).FullName;
        _brightness = store.Brightness;
        foreach (var unfinished in Directory.EnumerateFiles(_folder, "*.part"))
        {
            Delete(unfinished);
        }
    }

    /// <summary>Photos that don't exist or don't suit a desktop, so there's no point in trying them again.</summary>
    public ICollection<string> Unusable => _unusable.Keys;

    /// <summary>Those, and the ones already known not to be dark.</summary>
    public IEnumerable<string> UnusableOrLight => Unusable.Concat(_brightness.Where(b => !Brightness.IsDark(b.Value)).Select(b => b.Key));

    /// <summary>The photo with its brightness. A small copy is enough for that. Null when the photo can't be had.</summary>
    public async Task<Photo?> MeasureAsync(Photo photo, CancellationToken cancellationToken)
    {
        if (_brightness.TryGetValue(photo.Id, out var known))
        {
            return photo with { Brightness = known };
        }

        if (photo.IsOwn || photo.SmallImageUrl is not null)
        {
            try
            {
                await using Stream picture = photo.IsOwn ? File.OpenRead(photo.FilePath!) : new MemoryStream(await _http.GetByteArrayAsync(photo.SmallImageUrl, cancellationToken));
                var brightness = await Brightness.MeasureAsync(await BitmapDecoder.CreateAsync(picture.AsRandomAccessStream()));
                _brightness[photo.Id] = brightness;
                return photo with { Brightness = brightness };
            }
            catch (Exception e)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Log.Write($"{photo.Id} couldn't be measured: {e.Message}");
                if (photo.IsOwn)
                {
                    _unusable[photo.Id] = true;
                    return null;
                }
            }
        }

        return await DownloadAsync(photo, cancellationToken);
    }

    /// <summary>The photo with its file on disk, or null when it can't be fetched or wouldn't make a wallpaper.</summary>
    public async Task<Photo?> DownloadAsync(Photo photo, CancellationToken cancellationToken)
    {
        if (photo.IsOwn)
        {
            return photo;
        }

        // Under another name until it's checked, so a partial download can never become the wallpaper.
        var path = Path.Combine(_folder, FileNames.For(photo.Id) + ".jpg");
        var part = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            var isHere = File.Exists(path);
            if (!isHere && photo.Id == NasaProvider.DarkPhoto.Id)
            {
                // A copy, since Windows needs the file for as long as it's the background, whatever becomes of the app.
                File.Copy(DarkFile, part);
            }
            else if (!isHere)
            {
                using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                time.CancelAfter(DownloadTime);
                await FetchAsync(photo, part, time.Token);
            }

            var ready = await CheckAsync(photo, isHere ? path : part);
            if (isHere)
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            else
            {
                File.Move(part, path, overwrite: true);
            }

            return ready with { FilePath = path, Brightness = _brightness.GetOrAdd(photo.Id, ready.Brightness!.Value) };
        }
        catch (Exception e)
        {
            // What's stopped halfway can fail in any way, which says nothing about the photo.
            cancellationToken.ThrowIfCancellationRequested();
            if (e is InvalidDataException or HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone })
            {
                _unusable[photo.Id] = true;
            }

            Log.Write($"{photo.Id} can't be used: {e.Message}");
            return null;
        }
        finally
        {
            Delete(part);
        }
    }

    /// <summary>Deletes the oldest downloads beyond the ten newest. Only this folder is touched, and never a photo in use.</summary>
    /// <param name="inUse">Files that count toward the ten, but stay however old they are.</param>
    /// <param name="extra">Files that stay on top of the ten.</param>
    public void Clean(IEnumerable<string?> inUse, IEnumerable<string?> extra)
    {
        var keep = inUse.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new DirectoryInfo(_folder).GetFiles("*.jpg").ExceptBy(extra, f => f.FullName, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var file in files.Where(f => !keep.Contains(f.FullName)).OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - MaxFiles))
        {
            Delete(file.FullName);
        }
    }

    private async Task FetchAsync(Photo photo, string path, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(photo, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("it didn't come over a secure connection");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[HeadSize];
        var read = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        await CheckHeadAsync(new MemoryStream(buffer, 0, read));

        await using var file = File.Create(path);
        for (; read > 0; read = await source.ReadAsync(buffer, cancellationToken))
        {
            // Counted as it arrives, since a server may not say the size or may be wrong.
            if (file.Length + read > PhotoRules.MaxBytes)
            {
                throw new InvalidDataException("it's larger than 16 MB");
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Photo photo, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(photo.ImageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (photo.OtherImageUrl is null || response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
        {
            return response;
        }

        response.Dispose();
        return await _http.GetAsync(photo.OtherImageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>A file starts with its dimensions, so the wrong shape can be turned down before the rest arrives.</summary>
    private static async Task CheckHeadAsync(Stream head)
    {
        BitmapDecoder decoder;
        try
        {
            decoder = await BitmapDecoder.CreateAsync(head.AsRandomAccessStream());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Something else came first, such as a large thumbnail. The finished file is checked anyway.
            return;
        }

        EnsureFits(decoder);
    }

    private static async Task<Photo> CheckAsync(Photo photo, string path)
    {
        await using var file = File.OpenRead(path);
        EnsureComplete(file);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        EnsureFits(decoder);
        return photo with
        {
            Width = (int)decoder.OrientedPixelWidth,
            Height = (int)decoder.OrientedPixelHeight,
            Brightness = await Brightness.MeasureAsync(decoder),
            Credit = !string.IsNullOrEmpty(photo.Credit) ? photo.Credit : await ReadCreditAsync(decoder) ?? photo.Source,
        };
    }

    private static void EnsureFits(BitmapDecoder decoder)
    {
        if (decoder.DecoderInformation.CodecId != BitmapDecoder.JpegDecoderId)
        {
            throw new InvalidDataException("it isn't a JPEG");
        }

        // Phones store upright photos lying on their side, with a note to turn them.
        if (!PhotoRules.FitsDesktop(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight))
        {
            throw new InvalidDataException($"{decoder.OrientedPixelWidth} × {decoder.OrientedPixelHeight} doesn't suit a desktop");
        }
    }

    /// <summary>Windows decodes half a JPEG without complaint, gray from there down. A whole one ends with a marker.</summary>
    private static void EnsureComplete(FileStream file)
    {
        var end = new byte[Math.Min(file.Length, 64 * 1024)];
        file.Seek(-end.Length, SeekOrigin.End);
        file.ReadExactly(end);
        file.Position = 0;
        if (end.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xD9]) < 0)
        {
            throw new IOException("the end of the file is missing");
        }
    }

    private static async Task<string?> ReadCreditAsync(BitmapDecoder decoder)
    {
        const string credit = "/xmp/photoshop:Credit";
        try
        {
            var found = await decoder.BitmapProperties.GetPropertiesAsync([credit]);
            return found.TryGetValue(credit, out var value) && value.Value is string text && PhotoRules.Credit(PhotoRules.PlainText(text)) is { Length: > 0 } clean ? clean : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Not every file has such details.
            return null;
        }
    }

    /// <summary>Deletes a file nobody needs anymore, if it can be deleted now.</summary>
    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use, perhaps in the window. The next cleanup gets it.
        }
    }
}
