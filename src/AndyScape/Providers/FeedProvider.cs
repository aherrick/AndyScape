using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AndyScape.Models;

namespace AndyScape.Providers;

/// <summary>
/// Any RSS or Atom feed with photos in it. ESA/Hubble, ESA/Webb, ESO and NOIRLab publish their images this way.
/// Feeds rarely say how large a photo is or whom to credit, so that comes from the photo's file.
/// </summary>
public sealed partial class FeedProvider(HttpClient http) : IPhotoProvider
{
    public SourceKind Kind => SourceKind.Feed;

    /// <summary>The address, which has to be the feed's own rather than that of a page.</summary>
    public string QueryFor(string text) =>
        Uri.TryCreate(text.Contains("://") ? text : "https://" + text, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.Host.Contains('.')
            ? address.AbsoluteUri
            : throw new SourceException("That isn’t a web address that starts with https://");

    /// <summary>A user's feed leads to its site. The observatories have a page with the same photos.</summary>
    public string PageFor(PhotoSource source) => source.IsOwn ? new Uri(source.Query).GetLeftPart(UriPartial.Authority)
        : source.Query.EndsWith("/feed/") ? source.Query[..^"feed/".Length]
        : source.Query.Replace("/feed/", "/archive/");

    public async Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken)
    {
        var feed = await http.GetXmlAsync(source.Query, cancellationToken);
        if (feed.Root?.Name.LocalName is not ("rss" or "feed" or "RDF"))
        {
            throw new SourceException($"{source.Site} has no feed at this address");
        }

        var name = source.Name ?? PhotoRules.PlainText(feed.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value);
        return [.. feed.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Select(item => Read(item, source, name)).OfType<Photo>().DistinctBy(p => p.Id)];
    }

    /// <summary>
    /// Whether a photo from an observatory shows space or the sky above it. Titles name the object in the picture. When one
    /// doesn't, or it names the place as well, the photo was usually taken from the ground with the telescope in view.
    /// </summary>
    public static string? Sort(string title, string description)
    {
        if (DeepSpace().IsMatch(title) && !FromTheGround().IsMatch(title))
        {
            return PhotoCategory.Space;
        }

        return Night().IsMatch($"{title} {description}") ? PhotoCategory.NightSky
            : DeepSpace().IsMatch(description) && !Ground().IsMatch(description) ? PhotoCategory.Space
            : null;
    }

    private static Photo? Read(XElement item, PhotoSource source, string name)
    {
        var html = string.Join(' ', item.Elements().Where(e => e.Name.LocalName is "description" or "summary" or "encoded" or "content").Select(e => e.HasElements ? e.ToString() : e.Value));
        var title = Camera().Replace(PhotoRules.PlainText(Text(item, "title")), "").TrimEnd('*');
        title = FileName().IsMatch(title) ? PhotoRules.TitleFromFileName(title) : title;
        var description = PhotoRules.PlainText(Text(item, "description") ?? Text(item, "summary") ?? html);
        title = title.Length > 0 ? title : PhotoRules.FirstPhrase(description);
        if (title.Length == 0 || PhotoIn(item, html, source) is not { } image || (!source.IsOwn && !Suits(source, title, description)))
        {
            return null;
        }

        var page = Address(source, Text(item, "link") ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && (string?)e.Attribute("rel") is null or "alternate")?.Attribute("href")?.Value);
        var photo = new Photo
        {
            Id = "feed:" + (page ?? image),
            Source = name,
            Category = source.Category,
            Title = PhotoRules.Shorten(title, 90),
            Description = description.Length > title.Length ? PhotoRules.Shorten(description, 320) : null,
            Credit = Text(item, "credit") ?? Text(item, "creator") ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "author")?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value,
            PageUrl = page,
            ImageUrl = image,
            SmallImageUrl = Address(source, (string?)item.Descendants().FirstOrDefault(e => e.Name.LocalName == "thumbnail")?.Attribute("url")),
        };

        // Observatories' originals can run to hundreds of megapixels, so there's a copy at 4000 pixels, but only of those.
        if (Observatory().IsMatch(image))
        {
            return photo with
            {
                License = "CC BY 4.0",
                LicenseUrl = "https://creativecommons.org/licenses/by/4.0/",
                ImageUrl = image.Replace("/screen/", "/publicationjpg/"),
                OtherImageUrl = image.Replace("/screen/", "/large/"),
                SmallImageUrl = image.Replace("/screen/", "/thumb300y/"),
            };
        }

        // Wikimedia shows a small copy but has others, up to the original's size.
        if (Wikimedia().Match(image) is { Success: true } file)
        {
            var copies = $"https://commons.wikimedia.org/wiki/Special:Redirect/file/{file.Groups[1]}?width=";
            return photo with { ImageUrl = copies + PhotoRules.PreferredWidth, SmallImageUrl = copies + 250 };
        }

        // Blogs show a copy with its size in the name, "lake-1024x683.jpg". The original is "lake.jpg".
        var original = SizeInName().Replace(image, "");
        return original == image ? photo : photo with { ImageUrl = original, OtherImageUrl = image, SmallImageUrl = photo.SmallImageUrl ?? image };
    }

    // Hubble and Webb only show space. ESO and NOIRLab also show their telescopes at night, and people and animals there, so each
    // photo goes where it belongs, if anywhere.
    private static bool Suits(PhotoSource source, string title, string description) =>
        PhotoRules.LooksLikePhoto(title) && !SeveralInOne().IsMatch(description) && (source.Name is "ESA/Hubble" or "ESA/Webb" || Sort(title, description) == source.Category);

    /// <summary>The photo the feed attaches, the largest if there are several, or else the first one in its text.</summary>
    private static string? PhotoIn(XElement item, string html, PhotoSource source)
    {
        var attached = item.Descendants()
            .Where(e => e.Name.LocalName is "enclosure" or "content" || (e.Name.LocalName == "link" && (string?)e.Attribute("rel") == "enclosure"))
            .Where(e => ((string?)e.Attribute("type") ?? (string?)e.Attribute("medium") ?? "image").StartsWith("image", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => double.TryParse((string?)e.Attribute("width"), out var width) ? width : 0)
            .Select(e => (string?)e.Attribute("url") ?? (string?)e.Attribute("href"))
            .FirstOrDefault(url => url is not null);

        // A picture that links to a JPEG links to its larger copy. On a wiki that's a page, "/wiki/File:Lake.jpg".
        return Address(source, attached
            ?? (LinkedPicture().Match(html) is { Success: true } linked ? WebUtility.HtmlDecode(linked.Groups[1].Value)
                : Picture().Match(html) is { Success: true } shown ? WebUtility.HtmlDecode(shown.Groups[1].Value) : null));
    }

    private static string? Text(XElement item, string name) =>
        item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string? Address(PhotoSource source, string? url) =>
        url is not null && Uri.TryCreate(new Uri(source.Query), url, out var address) ? address.AbsoluteUri.Replace("http://", "https://") : null;

    [GeneratedRegex("""<a\b[^>]*\bhref=["'](?![^"']*/wiki/[^"'/]+:)([^"']+\.jpe?g(?:\?[^"']*)?)["'][^>]*>\s*<img\b""", RegexOptions.IgnoreCase)]
    private static partial Regex LinkedPicture();

    [GeneratedRegex("""<img\b[^>]*\bsrc=["']([^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex Picture();

    [GeneratedRegex(@"^https://\w+\.(esahubble\.org|esawebb\.org|eso\.org|noirlab\.edu)/.*/screen/")]
    private static partial Regex Observatory();

    // The file's name, from "…/Special:Redirect/file/Lake.jpg?width=300" or "…/commons/thumb/1/1c/Lake.jpg/330px-Lake.jpg".
    [GeneratedRegex(@"^https://(?:commons\.wikimedia\.org/wiki/Special:Redirect/file|\w+\.wikimedia\.org/wikipedia/commons/thumb/\w/\w\w)/([^/?]+)")]
    private static partial Regex Wikimedia();

    [GeneratedRegex(@"-\d{2,4}x\d{2,4}(?=\.jpe?g$)", RegexOptions.IgnoreCase)]
    private static partial Regex SizeInName();

    [GeneratedRegex(@"\.jpe?g$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    [GeneratedRegex(@"\b(graphic|panels?|label+ed|circled|compares)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeveralInOne();

    // "(NIRCam and MIRI image)" and the like, which end many of Webb's titles.
    [GeneratedRegex(@"\s*\([^)]*\b(NIRCam|MIRI|NIRISS|NIRSpec|DECam)\b[^)]*\)")]
    private static partial Regex Camera();

    [GeneratedRegex(@"nebul|galax|cluster|supernova|\b(NGC|IC|M|HFG|Messier|Abell|vdB|Cep|Pa|ESO) ?\d|molecular|globule|starscape|star.?form|starburst|nurser|black hole|exoplanet|planets around|protoplanet|debris dis|jupiter|saturn|uranus|neptune|infrared|magellanic|cosmic (treasure|cliff)|dust|stellar (crib|tendril)|cent(re|er) of the milky way$|milky way panorama|million.?(pixel|stars)|betelgeuse|centaurus a|helix|trifid|ocean of stars|triplet|comet ison", RegexOptions.IgnoreCase)]
    private static partial Regex DeepSpace();

    [GeneratedRegex(@"\b(above|over|atop|beneath|at) (the )?(alma|apex|paranal|la silla|cerro|kitt|gemini|rubin|wiyn|soar|sara|kpno|ctio|mauna ?kea|chajnantor|chile|observator|very large)|\bin action\b|\blaser\b|\bwith the (milky way|galaxy)|^(alma|apex|vista|rubin|gemini|exoplanet hunters)\b (and|at|with|before|stands)|^group portrait", RegexOptions.IgnoreCase)]
    private static partial Regex FromTheGround();

    [GeneratedRegex(@"\b(night|horizon|sunset|sunrise|dusk|dawn|twilight|airglow|moonlight|moonlit|the moon|star trails?|starry|aurora|zodiacal|laser|eclipse|milky way|meteor|fireball)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Night();

    [GeneratedRegex(@"\b(chajnantor|paranal|atacama|cerro|summit|desert|plateau|antennas?|domes?|snow)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Ground();
}
