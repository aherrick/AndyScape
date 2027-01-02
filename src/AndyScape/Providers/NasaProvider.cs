using System.Text.RegularExpressions;
using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>A search in NASA's Image and Video Library. https://images.nasa.gov</summary>
public sealed partial class NasaProvider(HttpClient http) : IPhotoProvider
{
    /// <summary>The first photo anyone sees: a known good one, so a first launch doesn't depend on a search.</summary>
    public static Photo FirstPhoto { get; } = new()
    {
        Id = "nasa:carina_nebula",
        Source = "NASA",
        Category = PhotoCategory.Space,
        Title = "Cosmic Cliffs in the Carina Nebula",
        Credit = "NASA, ESA, CSA, STScI",
        Description = "These peaks are clouds of gas and dust about 7,600 light-years away. Winds and radiation from young stars carved the cliffs you see here.",
        PageUrl = "https://images.nasa.gov/details/carina_nebula",
        ImageUrl = "https://images-assets.nasa.gov/image/carina_nebula/carina_nebula~large.jpg",
        Width = 1920,
        Height = 1111,
    };

    /// <summary>A dark photo that comes with the app, in Assets, for when only those are wanted and no other can be had.</summary>
    public static Photo DarkPhoto { get; } = new()
    {
        Id = "nasa:iss062e103874",
        Source = "NASA",
        Category = PhotoCategory.Earth,
        Title = "City lights under a starry sky",
        Credit = "NASA",
        Description = "The lights of cities where Europe meets Asia, below the glow of the atmosphere. The picture was taken from the International Space Station, 262 miles up, on March 20, 2020.",
        PageUrl = "https://images.nasa.gov/details/iss062e103874",
        ImageUrl = "https://images-assets.nasa.gov/image/iss062e103874/iss062e103874~orig.jpg",
        Width = 3840,
        Height = 2560,
    };

    public SourceKind Kind => SourceKind.Nasa;

    public string PageFor(PhotoSource source) => $"https://images.nasa.gov/search?q={Uri.EscapeDataString(source.Query)}&media=image";

    public async Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        var json = await http.GetJsonAsync($"https://images-api.nasa.gov/search?q={Uri.EscapeDataString(source.Query)}&media_type=image&page_size=100", cancellationToken);
        return [.. json.Get("collection").Get("items").Items().Select(item => Read(item, source)).OfType<Photo>()];
    }

    private static Photo? Read(System.Text.Json.JsonElement item, PhotoSource source)
    {
        var data = item.Items("data").FirstOrDefault();
        var description = PhotoRules.PlainText(data.Text("description"));
        if (data.Text("nasa_id") is not { } id || data.Text("title") is not { } title || (!source.IsOwn && !Suits(title, description)))
        {
            return null;
        }

        var link = item.Items("links")
            .Where(l => l.Text("href") is { } href && href.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                && PhotoRules.FitsDesktop(l.Number("width"), l.Number("height")) && l.Number("size") <= PhotoRules.MaxBytes)
            .OrderBy(l => Math.Abs(l.Number("width") - PhotoRules.PreferredWidth))
            .FirstOrDefault();
        if (link.Text("href") is not { } url)
        {
            return null;
        }

        var credit = PhotoRules.PlainText(data.Text("secondary_creator") ?? data.Text("photographer"));
        return new Photo
        {
            Id = "nasa:" + id,
            Source = "NASA",
            Category = source.Category,
            Title = PhotoRules.PlainText(title),
            Description = description.Length > title.Length ? PhotoRules.Shorten(description, 320) : null,
            Credit = credit.Contains("NASA", StringComparison.OrdinalIgnoreCase) ? credit : credit.Length > 0 ? "NASA, " + credit : "NASA",
            PageUrl = "https://images.nasa.gov/details/" + Uri.EscapeDataString(id),
            ImageUrl = url.Replace("http://", "https://"),
            SmallImageUrl = item.Items("links").FirstOrDefault(l => l.Text("rel") == "preview").Text("href")?.Replace("http://", "https://"),
            Width = (int)link.Number("width"),
            Height = (int)link.Number("height"),
        };
    }

    // "Earth Observation" is what the space station's thousands of snapshots are called. The good ones get a real title.
    private static bool Suits(string title, string description) =>
        PhotoRules.HasWords(title) && PhotoRules.LooksLikePhoto(title) && !title.Contains("Earth Observation", StringComparison.OrdinalIgnoreCase) && !Unsuitable().IsMatch(description);

    // Descriptions give away what titles don't: drawings, several pictures in one, and people at an event.
    [GeneratedRegex(@"\((left|right|top|bottom)|\b(artist\w*|illustrat\w+|graphics?|diagrams?|charts?|graphs?|plot(s|ted)?|insets?|excerpt|annotat\w+|label(s|l?ed)|side.by.side|(set|series|pair|trio|sequence|collage|montage|collection) of|panels?|frames|(at|on|to) (the |its )?(far |upper |lower |top |bottom )?(left|right)|(left|right).hand|animation|movie|simulat\w+|models?|guests?|media|employees?|engineers?|technicians?|speaks?|poses?|scale bar|circles?|contours?|crosses|box(es|ed)?|arrows?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Unsuitable();
}
