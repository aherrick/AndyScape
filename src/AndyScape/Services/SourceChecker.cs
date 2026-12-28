using AndyScape.Models;
using AndyScape.Providers;

namespace AndyScape.Services;

/// <summary>Tries out a source the user wants to add, by really asking it for photos.</summary>
public sealed class SourceChecker(SourceLists sources, ImageCacheService cache)
{
    // Feeds don't say how large their photos are, so a few are downloaded to find out.
    private const int Downloads = 4;

    /// <summary>The source, ready to add, or null and the reason it can't be.</summary>
    public async Task<(PhotoSource? Source, string? Problem)> CheckAsync(PhotoCategory category, SourceKind kind, string text, CancellationToken cancellationToken)
    {
        string query;
        try
        {
            query = await sources.FindAsync(kind, text.Trim(), cancellationToken);
        }
        catch (SourceException e)
        {
            return (null, e.Message + ".");
        }

        var source = new PhotoSource(category, kind, query) { IsOwn = true };
        if (sources.All.Any(s => s.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, "This source is already on the list.");
        }

        if (await sources.AskAsync(source, cancellationToken) is not { } photos)
        {
            return (null, sources.Status(source).Problem + ".");
        }

        if (kind != SourceKind.Feed && photos.Count > 0)
        {
            return (source, null);
        }

        foreach (var photo in photos.Take(Downloads))
        {
            if (await cache.DownloadAsync(photo, cancellationToken) is not null)
            {
                return (source with { Name = photo.Source }, null);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (null, "No suitable photos found there. They need to be landscape JPEGs, at least 1920 × 1080.");
    }
}
