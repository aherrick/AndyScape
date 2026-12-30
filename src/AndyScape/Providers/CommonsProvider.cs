using System.Text.Json;
using System.Text.RegularExpressions;
using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>
/// A category on Wikimedia Commons. The ones that ship hold only featured pictures, which its community voted the best, and
/// quality images, which passed its review.
/// https://commons.wikimedia.org
/// </summary>
public sealed partial class CommonsProvider(HttpClient http) : IPhotoProvider
{
    private const string Prefix = "Category:";

    public SourceKind Kind => SourceKind.Commons;

    /// <summary>A category's name. Copied from the browser, it's a whole address: ".../wiki/Category:Castles_at_night".</summary>
    public string QueryFor(string text)
    {
        text = Uri.TryCreate(text, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? Uri.UnescapeDataString(page.AbsolutePath) : text;
        var start = text.LastIndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
        return (start < 0 ? text : text[(start + Prefix.Length)..]).Replace('_', ' ').Trim();
    }

    public string PageFor(PhotoSource source) => "https://commons.wikimedia.org/wiki/Category:" + Uri.EscapeDataString(source.Query.Replace(' ', '_'));

    public async Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        // An answer holds 50 files. The larger categories have hundreds, so start at a random letter for a different 50.
        var photos = await GetAsync(source, (char)Random.Shared.Next('A', 'T'), cancellationToken);
        return photos.Count >= 10 ? photos : await GetAsync(source, null, cancellationToken);
    }

    private async Task<IReadOnlyList<Photo>> GetAsync(PhotoSource source, char? from, CancellationToken cancellationToken)
    {
        var json = await http.GetJsonAsync(
            "https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2&generator=categorymembers&gcmtype=file&gcmlimit=50" +
            $"&gcmtitle={Uri.EscapeDataString(Prefix + source.Query)}" +
            (from is { } letter ? $"&gcmsort=sortkey&gcmstartsortkeyprefix={letter}" : "") +
            $"&prop=imageinfo&iiprop={Uri.EscapeDataString("url|size|mime|extmetadata")}&iiurlwidth={PhotoRules.PreferredWidth}" +
            $"&iiextmetadatafilter={Uri.EscapeDataString("Artist|Attribution|Categories|ImageDescription|LicenseShortName|LicenseUrl")}",
            cancellationToken);
        return [.. json.Get("query").Get("pages").Items().Select(page => Read(page, source)).OfType<Photo>()];
    }

    private static Photo? Read(JsonElement page, PhotoSource source)
    {
        var info = page.Items("imageinfo").FirstOrDefault();
        if (info.Text("mime") != "image/jpeg" || page.Text("title") is not { } file)
        {
            return null;
        }

        // The 3840-pixel rendition, or the original when that is no larger.
        var width = info.Number("thumbwidth");
        var height = info.Number("thumbheight");
        if (info.Text("thumburl") is not { } url || !PhotoRules.FitsDesktop(width, height) || (width >= info.Number("width") && info.Number("size") > PhotoRules.MaxBytes))
        {
            return null;
        }

        var details = info.Get("extmetadata");
        string Detail(string name) => PhotoRules.PlainText(details.Get(name).Get("value").Text());

        var title = PhotoRules.TitleFromFileName(file);
        var description = Detail("ImageDescription");
        var subjects = Detail("Categories");
        if (!source.IsOwn && !Suits(source.Category, title, description, subjects))
        {
            return null;
        }

        if (!PhotoRules.HasWords(title))
        {
            title = PhotoRules.FirstPhrase(description);
        }

        return title.Length == 0 ? null : new Photo
        {
            Id = "commons:" + page.Number("pageid"),
            Source = "Wikimedia Commons",
            Category = source.Category,
            Title = title,
            Description = description.Length > title.Length ? PhotoRules.Shorten(description, 320) : null,
            Credit = PhotoRules.Credit(Detail("Attribution") is { Length: > 0 } attribution ? attribution : Detail("Artist")),
            License = Detail("LicenseShortName"),
            LicenseUrl = Detail("LicenseUrl"),
            PageUrl = info.Text("descriptionurl"),
            ImageUrl = url,
            SmallImageUrl = Original().Replace(url, "$1/thumb/$2/250px-$3").Replace($"/{PhotoRules.PreferredWidth}px-", "/250px-"),
            Width = (int)width,
            Height = (int)height,
        };
    }

    private static bool Suits(string category, string title, string description, string subjects) =>
        PhotoRules.LooksScenic(title) && !(category == PhotoCategory.Earth ? Astronauts() : NotAView()).IsMatch(subjects)
        && (category != PhotoCategory.Tropical || Tropics().IsMatch($"{title} {description} {subjects}"))
        && (category != PhotoCategory.NightSky || !FromSpace().IsMatch(subjects));

    // ".../commons/1/1c/Lake.jpg", whose copies are at ".../commons/thumb/1/1c/Lake.jpg/250px-Lake.jpg".
    [GeneratedRegex(@"(/commons)/(\w/\w\w/([^/?]+))")]
    private static partial Regex Original();

    // Commons sorts every file under many subjects, which give away the paintings, animals and crowds among the views.
    [GeneratedRegex(@"paintings?\b|\bdrawings?|engravings?|google art project|\bmaps?\b|\bmontages?|\bcollages?|\bbirds?\b|\bmammal|\bfish(es)?\b|\bfishers|\bpeople\b|\bwomen\b|\bmen\b|\bchildren\b|portraits?|nuclear|\binteriors?\b|locomotive|\btrains?\b|automobiles?|\bvehicles?\b|\bships?\b|\banimals?\b|\bhorses?\b|black and white photograph", RegexOptions.IgnoreCase)]
    private static partial Regex NotAView();

    [GeneratedRegex("astronauts?|spacewalk|extravehicular|canadarm|paintings?|animations?|montages?|collages?", RegexOptions.IgnoreCase)]
    private static partial Regex Astronauts();

    [GeneratedRegex("space telescope|black hole|galactic center|observatory images", RegexOptions.IgnoreCase)]
    private static partial Regex FromSpace();

    [GeneratedRegex(@"tropic|\bpalms?\b|coconut|lagoon|\batoll|coral|caribbean|hawai|polynesia|tahiti|bora bora|maldives|seychelles|mauritius|madagascar|nosy|zanzibar|kenya|tanzania|philippin|thailand|\bphi phi|indonesia|\bbali\b|malaysia|vietnam|cambodia|\blaos\b|sri lanka|\bindia\b|\bgoa\b|kerala|andaman|havelock|lakshadweep|\bcuba|jamaica|bahamas|dominican|puerto rico|guadeloupe|martinique|barbados|\bmexico\b|yucat|costa rica|panama|belize|colombia|venezuela|\bbrazil|\bbahia\b|rio de janeiro|\bfiji|samoa|\btonga\b|vanuatu|new caledonia|queensland|miami|florida", RegexOptions.IgnoreCase)]
    private static partial Regex Tropics();
}
