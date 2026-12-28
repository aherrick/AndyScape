using System.Net;
using System.Text.RegularExpressions;

namespace AndyScape.Providers;

/// <summary>What makes a good wallpaper, and how the sources' text is tidied for display.</summary>
public static partial class PhotoRules
{
    public const int MinWidth = 1920;
    public const int MinHeight = 1080;
    public const int PreferredWidth = 3840;
    public const long MaxPixels = 40_000_000;
    public const long MaxBytes = 16 * 1024 * 1024;

    /// <summary>Big enough, landscape, not an extreme panorama, and not so large that decoding it is a burden.</summary>
    public static bool FitsDesktop(double width, double height) =>
        width >= MinWidth && height >= MinHeight && width * height <= MaxPixels && width / height is >= 1.25 and <= 2.5;

    /// <summary>Whether a title says something, rather than being a file number or a headline in capitals.</summary>
    public static bool HasWords(string title) => Words().Count(title) >= 2;

    /// <summary>The space agencies publish diagrams, artist's concepts and press events beside their photos.</summary>
    public static bool LooksLikePhoto(string title) => !Unsuitable().IsMatch(title);

    /// <summary>For places on Earth: a view, going by the words, rather than people, animals, vehicles or interiors.</summary>
    public static bool LooksScenic(string text) => !NotScenic().IsMatch(text);

    /// <summary>Turns a source's HTML into one line of plain text.</summary>
    public static string PlainText(string? html) =>
        html is null ? "" : Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ").Replace(" ,", ",").Replace(" .", ".").Trim();

    /// <summary>Cuts text to fit, after a sentence if one ends far enough in, or else after a word.</summary>
    public static string Shorten(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        var cut = text[..length];
        var sentence = cut.LastIndexOf(". ", StringComparison.Ordinal);
        if (sentence > length / 3)
        {
            return cut[..(sentence + 1)];
        }

        var word = cut.LastIndexOf(' ');
        return (word > 0 ? cut[..word] : cut).TrimEnd(',', ';', ':', '-', ' ') + "…";
    }

    /// <summary>How a description starts, short enough for a title.</summary>
    public static string FirstPhrase(string text)
    {
        var phrase = PhraseEnd().Split(text, 2)[0].Trim();
        var title = Shorten(phrase.Length >= 12 ? phrase : text, 70).TrimEnd('.');
        return title.Length == 0 ? "" : char.ToUpperInvariant(title[0]) + title[1..];
    }

    /// <summary>Whom to credit, in their own words apart from "This photo was taken by" and notes on reusing it.</summary>
    public static string Credit(string text) => Shorten(CreditNotes().Replace(CreditStart().Replace(RunTogether().Replace(text, ". "), ""), "").Trim(), 300);

    /// <summary>"Dülmen, Wildpark -- 2015 -- 8894-8.jpg" becomes "Dülmen, Wildpark".</summary>
    public static string TitleFromFileName(string name)
    {
        var title = Extension().Replace(name, "").Replace('_', ' ');
        title = Counter().Replace(title, "");
        title = title.Split(" -- ")[0];
        for (var last = ""; last != title;)
        {
            last = title;
            title = Trailer().Replace(title, "").Trim();
        }

        return title;
    }

    [GeneratedRegex(@"\b\p{L}\p{Ll}{2,}\b")]
    private static partial Regex Words();

    [GeneratedRegex(@"\b(artist|concept|impression|illustration|infographic|diagram|chart|graph|graphic|poster|logo|spectr(a|um)|spectrograph|annotated|labell?ed|pullouts?|montage|collage|mosaic of|under the dome|inside|open dome|compass|scale bar|simulat\w+|animation|visuali[sz]ation|analysis|light curve|map|calendar|cover|screenshot|video|podcast|press|conference|ceremony|briefing|meeting|visit\w*|event|award|team|crew|staff|engineers?|scientists?|technicians?|students?|astronauts?|portrait|people|workshop|exhibition|signing|agreement|construction|cleanroom|clean room|instrument|mirror|hardware|assembly|testing|prototype|rocket|launch|spacecraft|proposals?|contest|vehicles?|comparison|location of|finder|digiti[sz]ed sky survey|advent|book|stamp|planetarium|laborator(y|ies)|headquarters)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Unsuitable();

    [GeneratedRegex(@"\b(people|persons?|m[ae]n|wom[ae]n|child(ren)?|boys?|girls?|couple|crowd|tourists?|hikers?|fisherm[ae]n|surfers?|swimmers?|skiers?|skiing|ski|snowboard\w*|soldiers?|army|parachut\w*|birds?|herons?|gulls?|seals?|bears?|dogs?|cats?|horses?|cows?|cattle|sheep|goats?|elk|deer|pronghorn|condor|flamingos?|flamencos|oystercatcher|starfish|snake|crab|shell|insects?|interior|inside|indoors?|stair(s|case)|rooms?|window|hotel|motel|restaurant|cafe|museum|murals?|signs?|signboard|statue|sculptures?|cemetery|graves?|shop|store|headquarters|furnace|warehouse|cars?|trucks?|SUV|buses|motorcycles?|trains?|locomotive|railway|airplane|aircraft|helicopter|tent|umbrellas?|loungers?|swing|lifebuoy|lifeguard|close-?up|paint(ed|ing)|drawing|engraving|lithograph|postcard|poster|montage|collage|diagram|map|oil spill|nuclear|explosion|monochrome|black.and.white|pool|cup|glass)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotScenic();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[.;:]\s|,\s|\s[–—]\s|\s(with|under|against|beneath|surrounded by|as seen|in the foreground|featuring|ris(e|es|ing))\s", RegexOptions.IgnoreCase)]
    private static partial Regex PhraseEnd();

    [GeneratedRegex(@"^(©\s*|(this )?(photo|photograph|image|picture|file)( was| is)?( taken| created| made)? by:?\s+|author:?\s+|photographer:?\s+)+", RegexOptions.IgnoreCase)]
    private static partial Regex CreditStart();

    // Files store a credit without its line breaks: "NASA, J. LeeAcknowledgement: M. Zamani".
    [GeneratedRegex(@"(?<=[\p{Ll})])\s*(?=Acknowledge?ments?|Image [Pp]rocessing)")]
    private static partial Regex RunTogether();

    [GeneratedRegex(@"[.,;]?\s+(feel free|please|if you|you are free|this file|this image|for more|more of my|see also|contact)\b.*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CreditNotes();

    [GeneratedRegex(@"^File:|\.(jpe?g|png|tiff?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    // Counters in the middle of a name, as in "Afar asv2018-01 img48 Dallol".
    [GeneratedRegex(@"\b(asv\d{4}(-\d{2})+|img ?\d+)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Counter();

    // Dates, counters, initials and editing notes that photographers end file names with.
    [GeneratedRegex(@"[\s,\-–(\[]+(DD( \d[\d\- ]*)?( HDR)?|\d{4}([-.]\d{2}){1,2}|\d+([-.]\d+)*|[A-Z]{0,4}\d{3,}\w*|edit(ed)?( ?\d+)?|crop(ped)?|hdr|retouched|panorama|\d+ ?x ?\d+)[)\]]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Trailer();
}
