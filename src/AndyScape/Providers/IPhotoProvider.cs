using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>Knows how to ask one kind of place for photos.</summary>
public interface IPhotoProvider
{
    SourceKind Kind { get; }

    /// <summary>What to ask for, going by what a user typed or pasted.</summary>
    Task<string> FindAsync(string text, CancellationToken cancellationToken) => Task.FromResult(text);

    /// <summary>The page where people can see what the source offers.</summary>
    string PageFor(PhotoSource source);

    /// <summary>What the source offers. Each call may bring a different part of a large collection.</summary>
    Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken);
}
