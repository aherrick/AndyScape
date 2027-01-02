using System.Collections.Concurrent;
using System.Text.Json;
using AndyScape.Models;
using AndyScape.Providers;

namespace AndyScape.Services;

/// <summary>
/// The sources and each one's list of photos. One request brings dozens, so each source is asked once a day at most, and only
/// when a photo is wanted from it. A site that fails is left alone for a while and the others carry on.
/// </summary>
public sealed class SourceLists
{
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(1);
    private static readonly TimeSpan[] Rests = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];

    private readonly Settings _settings;
    private readonly IReadOnlyList<PhotoSource> _shipped;
    private readonly IReadOnlyList<IPhotoProvider> _providers;
    private readonly string _folder;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _asking = new(1, 1);
    private readonly ConcurrentDictionary<string, Rest> _resting = [];

    public SourceLists(Settings settings, IReadOnlyList<PhotoSource> shipped, IReadOnlyList<IPhotoProvider> providers, string folder, TimeProvider clock)
    {
        _settings = settings;
        _shipped = shipped;
        _providers = providers;
        _folder = Directory.CreateDirectory(folder).FullName;
        _clock = clock;
    }

    /// <summary>Raised after a source was asked, whether or not it answered. Can come from any thread.</summary>
    public event Action<PhotoSource>? Asked;

    /// <summary>The sources that ship, then the user's own, including those switched off.</summary>
    public IEnumerable<PhotoSource> All => _shipped.Concat(_settings.OwnSources.Select(s => s with { IsOwn = true }));

    /// <summary>The categories that ship, then the user's own. One of those is there for as long as it has a source.</summary>
    public IEnumerable<string> Categories => All.Select(s => s.Category).Distinct();

    /// <summary>The sources switched on for a category.</summary>
    public IEnumerable<PhotoSource> For(string category) => All.Where(s => s.Category == category && IsOn(s.Id));

    /// <summary>Whether a new category would be mistaken for one that's already there.</summary>
    public bool IsTaken(string name) => Categories.Append("My photos").Any(c => Plain(c).Equals(Plain(name), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a source is there and switched on.</summary>
    public bool IsOn(string id) => !_settings.SourcesOff.Contains(id) && All.Any(s => s.Id == id);

    public string PageFor(PhotoSource source) => ProviderFor(source.Kind).PageFor(source);

    /// <summary>What a new source of some kind has to ask for, going by what a user typed or pasted.</summary>
    public string QueryFor(SourceKind kind, string text) => ProviderFor(kind).QueryFor(text);

    /// <summary>A source's list, fetched again when it's a day old.</summary>
    public async Task<IReadOnlyList<Photo>> GetAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        var saved = Load(source);
        var now = _clock.GetUtcNow();

        // A list from the future is from a clock that was wrong.
        var isFresh = (now - saved?.AskedUtc)?.Duration() < Fresh;
        var isResting = _resting.TryGetValue(source.Site, out var rest) && now < rest.Until;
        return (isFresh || isResting ? null : await AskAsync(source, cancellationToken)) ?? saved?.Photos ?? [];
    }

    /// <summary>Asks a source on the list now. Null if it didn't answer; <see cref="Status"/> then has the reason.</summary>
    public async Task<IReadOnlyList<Photo>?> AskAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        try
        {
            return await FetchAsync(source, cancellationToken);
        }
        catch (Exception e)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failures = _resting.TryGetValue(source.Site, out var rest) ? rest.Failures : 0;
            var wait = Rests[Math.Min(failures, Rests.Length - 1)];
            if (e is SourceException { RetryAfter: { } asked } && asked > wait)
            {
                wait = asked;
            }

            _resting[source.Site] = new(failures + 1, _clock.GetUtcNow() + wait, e.Message);
            Log.Write($"{source.Site} is skipped for {wait.TotalMinutes:0} minutes. {e.Message}. {e.InnerException?.Message}");
            return null;
        }
        finally
        {
            Asked?.Invoke(source);
        }
    }

    /// <summary>
    /// Asks any source, one at a time, and keeps its list. If that fails, its site isn't skipped: a new source may only have the
    /// wrong address.
    /// </summary>
    public async Task<IReadOnlyList<Photo>> FetchAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        await _asking.WaitAsync(cancellationToken);
        try
        {
            var found = await ProviderFor(source.Kind).GetPhotosAsync(source, cancellationToken);
            Photo[] photos = [.. found.Select(p => p with { SourceId = source.Id })];
            File.WriteAllText(PathFor(source), JsonSerializer.Serialize(new SourceList(_clock.GetUtcNow(), photos), SettingsService.Json));
            _resting.TryRemove(source.Site, out _);
            Log.Write($"{source.Id}: {photos.Length} photos.");
            return photos;
        }
        finally
        {
            _asking.Release();
        }
    }

    public SourceStatus Status(PhotoSource source)
    {
        var saved = Load(source);
        var rest = _resting.TryGetValue(source.Site, out var found) && _clock.GetUtcNow() < found.Until ? found : null;
        return new(saved?.Photos, saved?.AskedUtc, rest?.Reason, rest?.Until);
    }

    /// <summary>Every photo already listed for a category, without asking any source.</summary>
    public IEnumerable<Photo> Known(string category) => For(category).SelectMany(s => Load(s)?.Photos ?? []);

    // Spaces don't count, as "Night sky" is NightSky in here.
    private static string Plain(string name) => name.Replace(" ", "");

    private IPhotoProvider ProviderFor(SourceKind kind) => _providers.First(p => p.Kind == kind);

    private SourceList? Load(PhotoSource source)
    {
        try
        {
            var path = PathFor(source);
            return File.Exists(path) ? JsonSerializer.Deserialize<SourceList>(File.ReadAllText(path), SettingsService.Json) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string PathFor(PhotoSource source) => Path.Combine(_folder, FileNames.For(source.Id) + ".json");

    private sealed record SourceList(DateTimeOffset AskedUtc, IReadOnlyList<Photo> Photos);

    private sealed record Rest(int Failures, DateTimeOffset Until, string Reason);
}
