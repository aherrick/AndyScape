using AndyScape.Models;

namespace AndyScape.Services;

/// <summary>Tries out a source the user wants to add, by really asking it for photos.</summary>
public sealed class SourceChecker(SourceLists sources, ImageCacheService cache)
{
    // Feeds don't say how large their photos are, so a few are downloaded to find out.
    private const int Downloads = 4;

    /// <summary>The source, ready to add, or null and the reason it can't be.</summary>
    public async Task<(PhotoSource? Source, string? Problem)> CheckAsync(PhotoCategory category, SourceKind kind, string text, CancellationToken cancellationToken)
    {
        try
        {
            var source = new PhotoSource(category, kind, sources.QueryFor(kind, text.Trim())) { IsOwn = true };
            if (sources.All.Any(s => s.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase)))
            {
                return (null, "This source is already on the list.");
            }

            var photos = await sources.FetchAsync(source, cancellationToken);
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
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Write($"Can't add {text}. {e.Message}. {e.InnerException?.Message}");

            // A slow site often has its answer ready the second time.
            return (null, e.Message + (e.InnerException is OperationCanceledException ? ". Try again in a moment." : "."));
        }
    }
}
