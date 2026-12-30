using System.Text.Json.Serialization;

namespace AndyScape.Models;

/// <summary>The categories that ship. The user's own go by the name they were given.</summary>
public static class PhotoCategory
{
    public const string Space = "Space";
    public const string Mountains = "Mountains";
    public const string Water = "Water";
    public const string Cities = "Cities";
    public const string Nature = "Nature";
    public const string Tropical = "Tropical";
    public const string Earth = "Earth";
    public const string NightSky = "NightSky";

    public static IReadOnlyList<string> Shipped { get; } = [Space, Mountains, Water, Cities, Nature, Tropical, Earth, NightSky];
}

/// <summary>One photo, whichever source it came from. Its details are stored with it, so showing them needs no request.</summary>
public sealed record Photo
{
    /// <summary>The source and its own ID, such as "nasa:carina_nebula". History uses it to avoid repeats.</summary>
    public required string Id { get; init; }

    /// <summary>Whose it is, such as "NASA".</summary>
    public required string Source { get; init; }

    /// <summary>Which of the sources offered it.</summary>
    public string? SourceId { get; init; }

    /// <summary>Null for the user's own photos.</summary>
    public string? Category { get; init; }

    public required string Title { get; init; }

    public string? Description { get; init; }

    public string? Location { get; init; }

    /// <summary>Who made it, in the source's own words. Some sources say so only inside the file, so this can be null until then.</summary>
    public string? Credit { get; init; }

    public string? License { get; init; }

    public string? LicenseUrl { get; init; }

    /// <summary>The page about the photo, for people.</summary>
    public string? PageUrl { get; init; }

    public string? ImageUrl { get; init; }

    /// <summary>Where the photo is when there's nothing at <see cref="ImageUrl"/>.</summary>
    public string? OtherImageUrl { get; init; }

    /// <summary>A small copy, to see how bright the photo is without loading all of it. Null when its source has none.</summary>
    public string? SmallImageUrl { get; init; }

    /// <summary>From 0 for black to 100 for white. Null until it's been measured.</summary>
    public int? Brightness { get; init; }

    /// <summary>Chosen for being dark, by day too if that's wanted. If none was dark enough, this is the one that came closest.</summary>
    public bool IsForNight { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>The file on disk: a download in the cache, or the user's own original, which is never changed.</summary>
    public string? FilePath { get; init; }

    [JsonIgnore]
    public bool IsOwn => Category is null;
}

/// <summary>A photo that was on the desktop, and when it came there.</summary>
public sealed record ShownPhoto(Photo Photo, DateTimeOffset ShownUtc);
