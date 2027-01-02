using System.Runtime.CompilerServices;
using AndyScape.Models;
using AndyScape.Providers;

namespace AndyScape.Services;

/// <summary>
/// Chooses what could come next. Each enabled category gets the same share, and My photos counts as one more, however
/// many photos each has. Then a source is picked, and a photo from it that hasn't been shown lately.
/// </summary>
public sealed class PhotoPicker(Settings settings, SourceLists sources, LocalPhotos own)
{
    private const int PerCategory = 6;
    private const int PerSource = 3;

    /// <summary>How many photos it takes at most until every category has had its turn.</summary>
    public int Round => PerCategory * (settings.Categories.Count + (own.Any ? 1 : 0));

    /// <summary>Whether a photo still belongs in the mix, which may have changed since it was picked.</summary>
    public bool Suits(Photo photo) => settings.HiddenPhotos.All(p => p.Id != photo.Id) && (photo.Category is { } category
        ? settings.Categories.Contains(category) && (photo.SourceId is null || sources.IsOn(photo.SourceId))
        : settings.Folders.Any(f => f.Enabled && Holds(f, photo.FilePath!)));

    /// <summary>The photos with these IDs. Of one that's no longer in any source's list, the ID is all there is.</summary>
    public IEnumerable<Photo> Find(IEnumerable<string> ids)
    {
        var known = sources.All.SelectMany(s => sources.Status(s).Photos ?? []).Prepend(NasaProvider.FirstPhoto).ToLookup(p => p.Id);
        return ids.Select(id => known[id].FirstOrDefault() ?? new Photo { Id = id, Source = "", Title = id });
    }

    /// <summary>What could come next: a few from each category, then a few more, until there's nothing left or nobody asks.</summary>
    /// <param name="inUse">The photo now showing and the ones waiting, in the order they appear.</param>
    /// <param name="unusable">IDs of photos already found not to work.</param>
    /// <param name="history">IDs of photos already shown, oldest first.</param>
    /// <param name="isAwaited">Whether the photo is wanted now, rather than for later.</param>
    /// <param name="cancellationToken">Stops looking.</param>
    public async IAsyncEnumerable<Photo> CandidatesAsync(
        IReadOnlyList<Photo> inUse,
        IEnumerable<string> unusable,
        IReadOnlyList<string> history,
        bool isAwaited,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var skip = inUse.Concat(settings.HiddenPhotos).Select(p => p.Id).Concat(unusable).ToHashSet();
        List<string?> mix = [.. settings.Categories];
        if (own.Any)
        {
            mix.Add(null);
        }

        // Chance alone would often show two of a kind in a row, so what's in use waits its turn, the latest longest.
        var recent = inUse.Select(p => p.Category).ToList();
        mix = [.. Shuffled(mix).OrderBy(recent.LastIndexOf)];
        for (var hasMore = true; hasMore;)
        {
            hasMore = false;
            foreach (var category in mix)
            {
                await foreach (var photo in FromAsync(category, skip, history, isAwaited, cancellationToken).Take(PerCategory))
                {
                    skip.Add(photo.Id);
                    hasMore = true;
                    yield return photo;
                }
            }
        }
    }

    /// <summary>Photos from one category, or the user's own for null. New ones come first, then those shown longest ago.</summary>
    private async IAsyncEnumerable<Photo> FromAsync(string? category, HashSet<string> skip, IReadOnlyList<string> history, bool isAwaited, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (category is null)
        {
            while (await own.PickAsync(skip.Contains, history, cancellationToken) is { } photo)
            {
                yield return photo;
            }

            yield break;
        }

        var hasNew = false;
        var shown = history.ToHashSet();
        foreach (var source in InTurns(sources.For(category), isAwaited))
        {
            // A few from the same list, since some turn out not to suit a desktop.
            var photos = await sources.GetAsync(source, cancellationToken);
            foreach (var photo in Shuffled(photos.Where(p => !skip.Contains(p.Id) && !shown.Contains(p.Id))).Take(PerSource))
            {
                hasNew = true;
                yield return photo;
            }
        }

        if (!hasNew)
        {
            var again = sources.Known(category).Where(p => !skip.Contains(p.Id)).DistinctBy(p => p.Id).ToDictionary(p => p.Id);
            foreach (var id in history.Where(again.ContainsKey))
            {
                yield return again[id];
            }
        }
    }

    /// <summary>
    /// In random order, but one source of each site before a second of any, so that many searches of one don't drown out the rest.
    /// The Library of Congress can take ten seconds for a photo and half a minute for a list, so nobody should have to wait for it.
    /// </summary>
    private static IEnumerable<PhotoSource> InTurns(IEnumerable<PhotoSource> sources, bool isAwaited) =>
        Shuffled(Shuffled(sources).GroupBy(s => s.Site)).SelectMany(site => site.Index())
            .OrderBy(s => isAwaited && s.Item.Kind == SourceKind.LibraryOfCongress).ThenBy(s => s.Index).Select(s => s.Item);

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
