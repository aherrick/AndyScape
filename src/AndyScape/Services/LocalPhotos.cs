using System.Text.RegularExpressions;
using AndyScape.Models;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.FileProperties;
using FileAttributes = System.IO.FileAttributes;

namespace AndyScape.Services;

/// <summary>What a folder holds: photos on this PC, ones OneDrive or Dropbox keeps online only, and ones this PC has no codec for.</summary>
public sealed record FolderContents(int Photos, int OnlineOnly, int WithoutCodec, bool IsMissing);

/// <summary>
/// The user's own photos. Folders are read when added and at startup, then watched, so new photos join by themselves.
/// Files are only ever read. Online-only ones are skipped, since opening one would download it.
/// </summary>
public sealed partial class LocalPhotos : IDisposable
{
    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x00400000; // recall on data access
    private const int Tries = 12;
    private const string Prefix = "own:";
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<PhotoFolder, Scan> _scans = [];
    private IReadOnlyList<PhotoFolder> _folders = [];

    /// <summary>Raised when what's in a folder changed.</summary>
    public event Action? Changed;

    public bool Any
    {
        get
        {
            lock (_gate)
            {
                return _folders.Any(f => f.Enabled && _scans.TryGetValue(f, out var scan) && scan.Files.Count > 0);
            }
        }
    }

    public FolderContents? Contents(PhotoFolder folder)
    {
        lock (_gate)
        {
            return _scans.TryGetValue(folder, out var scan) ? new(scan.Files.Count, scan.OnlineOnly, scan.WithoutCodec, scan.IsMissing) : null;
        }
    }

    /// <summary>Reads the folders that are new here and forgets the ones no longer listed.</summary>
    public async Task SetFoldersAsync(IReadOnlyList<PhotoFolder> folders)
    {
        PhotoFolder[] added;
        lock (_gate)
        {
            _folders = folders;
            foreach (var gone in _scans.Keys.Except(folders).ToArray())
            {
                _scans[gone].Dispose();
                _scans.Remove(gone);
            }

            added = [.. folders.Where(f => !_scans.ContainsKey(f))];
        }

        await Task.WhenAll(added.Select(ScanAsync));
    }

    /// <summary>Looks again for folders that were missing, such as one on a drive that has been plugged back in.</summary>
    public async Task FindMissingAsync()
    {
        PhotoFolder[] missing;
        lock (_gate)
        {
            missing = [.. _scans.Where(s => s.Value.IsMissing).Select(s => s.Key)];
        }

        // Windows can take 20 seconds to give up on a network drive, and the window asks for the folders meanwhile.
        await Task.WhenAll(missing.Where(f => Directory.Exists(f.Path)).Select(ScanAsync));
    }

    /// <summary>
    /// A random photo that hasn't been shown, or else the one shown longest ago. Landscape photos come first; an upright
    /// one is used only when there is little else.
    /// </summary>
    public async Task<Photo?> PickAsync(Func<string, bool> isInUse, IReadOnlyList<string> history, CancellationToken cancellationToken)
    {
        await FindMissingAsync();
        string[] files;
        lock (_gate)
        {
            files = [.. _folders.Where(f => f.Enabled && _scans.ContainsKey(f)).SelectMany(f => _scans[f].Files).Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        files = [.. files.Where(f => !isInUse(IdFor(f)))];
        var shown = history.Select((id, index) => (id, index)).ToDictionary(h => h.id, h => h.index);
        var fresh = files.Where(f => !shown.ContainsKey(IdFor(f))).ToArray();
        if (fresh.Length > 0)
        {
            Random.Shared.Shuffle(fresh);
        }
        else
        {
            fresh = [.. files.OrderBy(f => shown[IdFor(f)])];
        }

        Photo? upright = null;
        foreach (var file in fresh.Take(Tries))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ReadAsync(file) is { } photo)
            {
                if (photo.Width >= photo.Height && photo.Width >= 1280)
                {
                    return photo;
                }

                upright ??= photo;
            }
        }

        return upright;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var scan in _scans.Values)
            {
                scan.Dispose();
            }

            _scans.Clear();
        }
    }

    public static string IdFor(string file) => Prefix + file.ToLowerInvariant();

    public static bool IsOwn(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The photo's own details, from the information cameras store in the file.</summary>
    public static async Task<Photo?> ReadAsync(string file)
    {
        try
        {
            var stored = await StorageFile.GetFileFromPathAsync(file);
            var details = await stored.Properties.GetImagePropertiesAsync();
            if (details.Width == 0 || details.Height == 0)
            {
                return null;
            }

            var turned = details.Orientation is PhotoOrientation.Rotate90 or PhotoOrientation.Rotate270 or PhotoOrientation.Transpose or PhotoOrientation.Transverse;
            var name = Path.GetFileNameWithoutExtension(file);
            var folder = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";
            var taken = details.DateTaken.Year > 1900 ? details.DateTaken.ToString("MMMM d, yyyy") : null;
            return new Photo
            {
                Id = IdFor(file),
                Source = "My photos",
                Title = !string.IsNullOrWhiteSpace(details.Title) ? details.Title.Trim() : CameraName().IsMatch(name) && folder.Length > 0 ? folder : name.Replace('_', ' '),
                Description = taken is null ? null : $"Taken {taken}" + (string.IsNullOrWhiteSpace(details.CameraModel) ? "." : $" with {details.CameraModel.Trim()}."),
                Location = details is { Latitude: { } latitude, Longitude: { } longitude } ? Coordinates(latitude, longitude) : null,
                Width = (int)(turned ? details.Height : details.Width),
                Height = (int)(turned ? details.Width : details.Height),
                FilePath = file,
            };
        }
        catch (Exception e)
        {
            Log.Write($"{file} couldn't be read: {e.Message}");
            return null;
        }
    }

    private static string Coordinates(double latitude, double longitude) =>
        FormattableString.Invariant($"{Math.Abs(latitude):0.000}° {(latitude < 0 ? 'S' : 'N')}, {Math.Abs(longitude):0.000}° {(longitude < 0 ? 'W' : 'E')}");

    private async Task ScanAsync(PhotoFolder folder)
    {
        var opensHeic = await OpensHeicAsync();
        var scan = await Task.Run(() => Read(folder, opensHeic));
        lock (_gate)
        {
            if (!_folders.Contains(folder))
            {
                scan.Dispose();
                return;
            }

            if (_scans.Remove(folder, out var old))
            {
                old.Dispose();
            }

            _scans[folder] = scan;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// An iPhone's photos (HEIC) are a frame of HEVC video, and some PCs come without the codec for that. There, Windows
    /// would accept one as the background and then show nothing.
    /// </summary>
    private static async Task<bool> OpensHeicAsync()
    {
        try
        {
            return (await new CodecQuery().FindAllAsync(CodecKind.Video, CodecCategory.Decoder, CodecSubtypes.VideoFormatHevc)).Count > 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Some editions of Windows come without any video at all.
            Log.Write($"HEIC photos are skipped: {e.Message}");
            return false;
        }
    }

    private Scan Read(PhotoFolder folder, bool opensHeic)
    {
        List<string> files = [];
        var onlineOnly = 0;
        var withoutCodec = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = folder.IncludeSubfolders, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            foreach (var file in new DirectoryInfo(folder.Path).EnumerateFiles("*", options))
            {
                var extension = file.Extension.ToLowerInvariant();
                var isHeic = extension is ".heic" or ".heif";
                if (!isHeic && extension is not (".jpg" or ".jpeg" or ".png"))
                {
                    continue;
                }

                if (isHeic && !opensHeic)
                {
                    withoutCodec++;
                }
                else if ((file.Attributes & OnlineOnly) != 0)
                {
                    onlineOnly++;
                }
                else
                {
                    files.Add(file.FullName);
                }
            }

            return new Scan(files, onlineOnly, withoutCodec, false, Watch(folder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"{folder.Path} couldn't be read: {e.Message}");
            return new Scan([], 0, 0, true, null);
        }
    }

    private FileSystemWatcher Watch(PhotoFolder folder)
    {
        // Copying in a card's worth of photos raises hundreds of events, so wait for a quiet moment and read once.
        var settled = new Timer(_ => _ = ScanAsync(folder));
        void Later() => settled.Change(Settle, Timeout.InfiniteTimeSpan);
        var watcher = new FileSystemWatcher(folder.Path) { IncludeSubdirectories = folder.IncludeSubfolders, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
        watcher.Created += (_, _) => Later();
        watcher.Deleted += (_, _) => Later();
        watcher.Renamed += (_, _) => Later();
        watcher.Error += (_, _) => Later();
        watcher.Disposed += (_, _) => settled.Dispose();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    // IMG_2034, IMG_E2034, DSC01234, PXL_20250614_1830, 20250614_183000 and the like say nothing about the photo.
    [GeneratedRegex(@"^(img|img_e|dsc|dscn|dscf|pxl|dji|gopr|p|mvi|sam|wp|screenshot)?[\s_\-]*\d[\d\s_\-~().]*(\w{0,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex CameraName();

    private sealed record Scan(IReadOnlyList<string> Files, int OnlineOnly, int WithoutCodec, bool IsMissing, FileSystemWatcher? Watcher) : IDisposable
    {
        public void Dispose() => Watcher?.Dispose();
    }
}
