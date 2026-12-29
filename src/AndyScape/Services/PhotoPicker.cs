using System.Runtime.CompilerServices;
using AndyScape.Models;

namespace AndyScape.Services;

/// <summary>
/// Chooses what could come next. Each enabled category gets the same share, and My photos counts as one more, however
/// many photos each has. Then a source is picked, and a photo from it that hasn't been shown lately.
/// </summary>
public sealed class PhotoPicker(Settings settings, SourceLists sources, LocalPhotos own)
{
    /// <summary>Whether a photo still belongs in the mix, which may have changed since it was picked.</summary>
    public bool Suits(Photo photo) => !settings.Hidden.Contains(photo.Id) && (photo.Category is { } category
        ? settings.Categories.Contains(category) && (photo.SourceId is null || sources.IsOn(photo.SourceId))
        : settings.Folders.Any(f => f.Enabled && Holds(f, photo.FilePath!)));

    /// <param name="inUse">The photo now showing and the ones waiting, in the order they appear.</param>
    /// <param name="unusable">IDs of photos already found not to work.</param>
    /// <param name="history">IDs of photos already shown, oldest first.</param>
    /// <param name="cancellationToken">Stops looking.</param>
    public async IAsyncEnumerable<Photo> CandidatesAsync(
        IReadOnlyList<Photo> inUse,
        IEnumerable<string> unusable,
        IReadOnlyList<string> history,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var skip = inUse.Select(p => p.Id).Concat(unusable).Concat(settings.Hidden).ToHashSet();
        var shown = history.ToHashSet();
        bool IsNew(Photo photo) => !skip.Contains(photo.Id) && !shown.Contains(photo.Id);

        List<string?> mix = [.. settings.Categories];
        if (own.Any)
        {
            mix.Add(null);
        }

        // Chance alone would often show two of a kind in a row, so what's in use waits its turn, the latest longest.
        var recent = inUse.Select(p => p.Category).ToList();
        foreach (var category in Shuffled(mix).OrderBy(recent.LastIndexOf))
        {
            if (category is null)
            {
                if (await own.PickAsync(skip.Contains, history, cancellationToken) is { } photo)
                {
                    yield return photo;
                }

                continue;
            }

            var hasNew = false;
            foreach (var source in InTurns(sources.For(category)))
            {
                // A few from the same list, since some turn out not to suit a desktop.
                var photos = await sources.GetAsync(source, cancellationToken);
                foreach (var photo in Shuffled(photos.Where(IsNew)).Take(3))
                {
                    hasNew = true;
                    yield return photo;
                }
            }

            // New photos that couldn't be fetched are worth waiting for. Only when there are none does a category start again,
            // with what was shown longest ago.
            if (!hasNew)
            {
                var again = sources.Known(category).Where(p => !skip.Contains(p.Id)).DistinctBy(p => p.Id).ToDictionary(p => p.Id);
                foreach (var id in history.Where(again.ContainsKey))
                {
                    yield return again[id];
                }
            }
        }
    }

    /// <summary>In random order, but one source of each site before a second of any, so that many searches of one don't drown out the rest.</summary>
    private static IEnumerable<PhotoSource> InTurns(IEnumerable<PhotoSource> sources) =>
        Shuffled(Shuffled(sources).GroupBy(s => s.Site)).SelectMany(site => site.Index()).OrderBy(s => s.Index).Select(s => s.Item);

    private static T[] Shuffled<T>(IEnumerable<T> items)
    {
        T[] shuffled = [.. items];
        Random.Shared.Shuffle(shuffled);
        return shuffled;
    }

    private static bool Holds(PhotoFolder folder, string file)
    {
        var parent = Path.GetDirectoryName(file) ?? "";
        var path = Path.TrimEndingDirectorySeparator(folder.Path);
        return parent.Equals(path, StringComparison.OrdinalIgnoreCase)
            || (folder.IncludeSubfolders && parent.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }
}
