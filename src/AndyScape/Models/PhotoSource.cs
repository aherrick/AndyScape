using System.Text.Json.Serialization;

namespace AndyScape.Models;

/// <summary>The kinds of places photos come from. Each has a provider that knows how to ask there.</summary>
public enum SourceKind
{
    Commons,
    Nasa,
    LibraryOfCongress,
    WordPress,
    Feed,
}

/// <summary>
/// One place photos come from: what to ask for there, and the category its photos go into. The ones that ship with
/// AndyScape and the ones a user adds are the same thing.
/// </summary>
/// <param name="Category">Where the photos go.</param>
/// <param name="Kind">What kind of place it is.</param>
/// <param name="Query">The words to search for, the name of a Commons category or the address of a feed.</param>
/// <param name="Name">For a feed, whose it is. The other kinds are known by their site.</param>
public sealed record PhotoSource(PhotoCategory Category, SourceKind Kind, string Query, string? Name = null)
{
    /// <summary>Added by the user, so they decide what suits them. The ones that ship are checked for people, signs and so on.</summary>
    [JsonIgnore]
    public bool IsOwn { get; init; }

    [JsonIgnore]
    public string Id => $"{Kind}:{Category}:{Query}";

    /// <summary>What it shares with other sources. When a site is busy, all of them wait.</summary>
    [JsonIgnore]
    public string Site => Kind == SourceKind.Feed && Uri.TryCreate(Query, UriKind.Absolute, out var address) ? address.Host : Kind.ToString();
}

/// <summary>How a source is doing.</summary>
/// <param name="Photos">What it offered last time, or null if it hasn't been asked yet.</param>
/// <param name="AskedUtc">When that was.</param>
/// <param name="Problem">Why it didn't answer since, or null.</param>
/// <param name="WaitsUntilUtc">With a problem, when it's asked again.</param>
public sealed record SourceStatus(IReadOnlyList<Photo>? Photos, DateTimeOffset? AskedUtc, string? Problem, DateTimeOffset? WaitsUntilUtc);
