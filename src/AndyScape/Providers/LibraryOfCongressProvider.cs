using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>
/// A search among Carol M. Highsmith's photographs of America at the Library of Congress. She gave them to the public
/// without copyright. https://www.loc.gov/collections/carol-m-highsmith/
/// </summary>
public sealed partial class LibraryOfCongressProvider(HttpClient http) : IPhotoProvider
{
    private const int PerTitle = 4;

    public SourceKind Kind => SourceKind.LibraryOfCongress;

    public string PageFor(PhotoSource source) => $"https://www.loc.gov/collections/carol-m-highsmith/?q={Uri.EscapeDataString(source.Query)}";

    public async Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        var json = await http.GetJsonAsync(PageFor(source) + "&fo=json&c=100&at=results", cancellationToken);

        // She often took a whole series from one spot, all with the same title. A few of each are enough.
        var photos = json.Items("results").Select(item => Read(item, source)).OfType<Photo>().ToArray();
        Random.Shared.Shuffle(photos);
        return [.. photos.GroupBy(p => p.Title).SelectMany(series => series.Take(PerTitle))];
    }

    private static Photo? Read(JsonElement item, PhotoSource source)
    {
        // Titles in brackets were made up by the library, mostly for film scanned with its borders.
        var title = PhotoRules.PlainText(item.Text("title"));
        if (item.Text("id") is not { } id || title.StartsWith('[') || (!source.IsOwn && !Suits(title, source.Category)) || item.Items("image_url").LastOrDefault().Text() is not { } image)
        {
            return null;
        }

        // Links look like ".../full/pct:25/0/default.jpg#h=688&w=1024": a copy at 25% and its size. The library's image server
        // makes any other size. It can't do so for the newest photos, whose links look different, so those are left out.
        if (Copy().Match(image) is not { Success: true } copy)
        {
            return null;
        }

        // Asked for more than the scan has, it sends a blur.
        double Number(string name) => double.Parse(copy.Groups[name].Value, CultureInfo.InvariantCulture);
        var width = (int)Math.Min(PhotoRules.PreferredWidth, Number("width") * 100 / Number("percent"));
        var height = (int)(width * Number("height") / Number("width"));
        if (!PhotoRules.FitsDesktop(width, height))
        {
            return null;
        }

        var notes = item.Items("description").Select(d => PhotoRules.PlainText(d.Text())).FirstOrDefault(d => d.Length > 0 && !char.IsAsciiDigit(d[0]) && !d.StartsWith("Title, date")) ?? "";
        return new Photo
        {
            Id = "loc:" + id.TrimEnd('/').Split('/')[^1],
            Source = "Library of Congress",
            Category = source.Category,
            Title = PhotoRules.Shorten(title, 90).TrimEnd('.'),
            Description = title.Length > 90 ? title : notes.Length > 0 ? PhotoRules.Shorten(notes, 320) : null,
            Credit = "Carol M. Highsmith",
            License = "Public domain",
            PageUrl = id.Replace("http://", "https://"),
            ImageUrl = $"{copy.Groups["scan"].Value}/full/{width},/0/default.jpg",
            SmallImageUrl = $"{copy.Groups["scan"].Value}/full/320,/0/default.jpg",
            Width = width,
            Height = height,
        };
    }

    // A search for "forest" also finds the Forest Service's offices.
    private static bool Suits(string title, string category) =>
        PhotoRules.LooksScenic(title) && (category == PhotoCategory.Cities || !Building().IsMatch(title));

    [GeneratedRegex(@"\b(buildings?|exterior|entrance|corridor|lobby|church|residence|houses?|home|cottages?|cabins?|detail|industrial)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Building();

    [GeneratedRegex(@"^(?<scan>https://tile\.loc\.gov/image-services/iiif/[^/]+)/full/pct:(?<percent>[\d.]+)/.*#h=(?<height>\d+)&w=(?<width>\d+)")]
    private static partial Regex Copy();
}
