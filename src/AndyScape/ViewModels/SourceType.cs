using AndyScape.Models;

namespace AndyScape.ViewModels;

/// <summary>A kind of source in words, for the list of sources and for adding one.</summary>
/// <param name="Kind">Which kind.</param>
/// <param name="Name">What it's called.</param>
/// <param name="Asks">What a user has to fill in.</param>
/// <param name="Example">Something they could fill in.</param>
/// <param name="Hint">What comes of it.</param>
public sealed record SourceType(SourceKind Kind, string Name, string Asks, string Example, string Hint)
{
    public static IReadOnlyList<SourceType> All { get; } =
    [
        new(SourceKind.Commons, "Wikimedia Commons category", "Category", "Featured pictures of castles", "The name of a category on commons.wikimedia.org, or its address. Categories inside it aren’t included."),
        new(SourceKind.Nasa, "NASA search", "Search for", "moon", "Everything images.nasa.gov finds is used, people and diagrams too."),
        new(SourceKind.LibraryOfCongress, "Library of Congress search", "Search for", "covered bridge", "Looks through Carol M. Highsmith’s photographs of America."),
        new(SourceKind.WordPress, "WordPress photo search", "Search for", "misty forest", "Looks through the WordPress Photo Directory, where volunteers share their photos."),
        new(SourceKind.Feed, "Another website’s feed", "Address", "https://example.com", "Paste the site’s address, and AndyScape looks for its RSS or Atom feed. The photos in it need to be landscape JPEGs, at least 1920 × 1080."),
    ];

    public static SourceType Of(PhotoSource source) => All.First(t => t.Kind == source.Kind);
}
