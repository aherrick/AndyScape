using System.Text.Json;
using System.Text.RegularExpressions;
using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>
/// A search in the WordPress Photo Directory, whose photos were given to the public under CC0. Most are everyday snapshots,
/// so the searches that ship ask only for what it does well. https://wordpress.org/photos
/// </summary>
public sealed partial class WordPressProvider(HttpClient http) : IPhotoProvider
{
    private const int Landscape = 23;

    public SourceKind Kind => SourceKind.WordPress;

    public string PageFor(PhotoSource source) => "https://wordpress.org/photos/?s=" + Uri.EscapeDataString(source.Query);

    public async Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        var json = await http.GetJsonAsync(
            $"https://wordpress.org/photos/wp-json/wp/v2/photos?per_page=100&photo-orientations={Landscape}&search={Uri.EscapeDataString(source.Query)}" +
            "&_embed=wp:featuredmedia,author&_fields=id,link,content,_links,_embedded", cancellationToken);
        return json.ValueKind != JsonValueKind.Array ? [] : [.. json.EnumerateArray().Select(photo => Read(photo, source)).OfType<Photo>()];
    }

    private static Photo? Read(JsonElement photo, PhotoSource source)
    {
        var embedded = photo.Get("_embedded");
        var media = embedded.Get("wp:featuredmedia").Items().FirstOrDefault();
        var details = media.Get("media_details");
        var caption = PhotoRules.PlainText(photo.Get("content").Get("rendered").Text());
        if (caption.Length == 0 || (!source.IsOwn && (!PhotoRules.LooksScenic(caption) || Town().IsMatch(caption))) || details is not { } full || media.Text("source_url") is not { } url)
        {
            return null;
        }

        var width = full.Number("width");
        var height = full.Number("height");
        if (width * height > PhotoRules.MaxPixels || full.Number("filesize") > PhotoRules.MaxBytes)
        {
            var smaller = full.Get("sizes").Get("2048x2048");
            url = smaller.Get("source_url").Text() ?? url;
            width = smaller.Get("width").Number();
            height = smaller.Get("height").Number();
        }

        // Captions describe the photo in a sentence or two, and how that starts makes a title.
        var title = PhotoRules.FirstPhrase(caption);
        return !PhotoRules.FitsDesktop(width, height) ? null : new Photo
        {
            Id = "wordpress:" + photo.Number("id"),
            Source = "WordPress Photo Directory",
            Category = source.Category,
            Title = title,
            Description = caption.Length > title.Length + 1 ? PhotoRules.Shorten(caption, 320) : null,
            Credit = PhotoRules.PlainText(embedded.Get("author").Items().FirstOrDefault().Text("name")),
            License = "CC0",
            LicenseUrl = "https://creativecommons.org/publicdomain/zero/1.0/",
            PageUrl = photo.Text("link"),
            ImageUrl = url,
            SmallImageUrl = full.Get("sizes").Get("medium").Get("source_url").Text(),
            Width = (int)width,
            Height = (int)height,
        };
    }

    [GeneratedRegex(@"\b(buildings?|houses?|roof(s|tops?)?|towns?|city|cityscape|urban|villages?|power lines?|boardwalk|walkway|railing|passengers|solar)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Town();
}
