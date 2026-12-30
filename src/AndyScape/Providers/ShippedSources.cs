using AndyScape.Models;
using static AndyScape.Models.PhotoCategory;
using static AndyScape.Models.SourceKind;

namespace AndyScape.Providers;

/// <summary>Where photos come from out of the box. All of them are free to use without an account.</summary>
public static class ShippedSources
{
    public static IReadOnlyList<PhotoSource> All { get; } = new PhotoSource[]
    {
        new(Space, Feed, "https://esahubble.org/images/feed/top100/", "ESA/Hubble"),
        new(Space, Feed, "https://esawebb.org/images/feed/top100/", "ESA/Webb"),
        new(Space, Feed, "https://www.eso.org/public/images/feed/top100/", "ESO"),
        new(Space, Feed, "https://noirlab.edu/public/images/feed/top100/", "NOIRLab"),
        new(Space, Nasa, "nebula"),
        new(Space, Nasa, "spitzer nebula"),
        new(Space, Nasa, "chandra spitzer hubble"),
        new(Space, Nasa, "juno clouds"),

        new(Mountains, Commons, "Featured pictures of mountains"),
        new(Mountains, Commons, "Featured pictures of volcanoes"),
        new(Mountains, LibraryOfCongress, "mountains"),
        new(Mountains, LibraryOfCongress, "rocky mountains"),
        new(Mountains, LibraryOfCongress, "canyon"),
        new(Mountains, LibraryOfCongress, "national park view"),
        new(Mountains, WordPress, "snow-capped mountains"),

        new(Water, Commons, "Featured pictures of lakes"),
        new(Water, Commons, "Featured pictures of coasts"),
        new(Water, Commons, "Featured pictures of waterfalls"),
        new(Water, LibraryOfCongress, "waterfall"),
        new(Water, LibraryOfCongress, "lake"),
        new(Water, LibraryOfCongress, "ocean view"),
        new(Water, LibraryOfCongress, "lighthouse coast"),
        new(Water, WordPress, "turquoise water"),

        new(Cities, Commons, "Featured pictures of skylines"),
        new(Cities, Commons, "Featured pictures of cityscapes"),
        new(Cities, LibraryOfCongress, "skyline"),

        new(Nature, Commons, "Featured pictures of landscapes"),
        new(Nature, Commons, "Featured pictures of forests"),
        new(Nature, Commons, "Featured pictures of sunsets"),
        new(Nature, Commons, "Featured pictures of sunrises"),
        new(Nature, LibraryOfCongress, "autumn"),
        new(Nature, LibraryOfCongress, "meadow"),
        new(Nature, LibraryOfCongress, "wildflowers"),
        new(Nature, LibraryOfCongress, "forest"),

        new(Tropical, Commons, "Featured pictures of beaches"),
        new(Tropical, Commons, "Quality images of beaches in Thailand"),
        new(Tropical, Commons, "Quality images of islands"),
        new(Tropical, Commons, "Quality images of the Maldives"),
        new(Tropical, LibraryOfCongress, "Hawaii"),
        new(Tropical, WordPress, "tropical beach"),
        new(Tropical, WordPress, "tropical island"),
        new(Tropical, WordPress, "island turquoise"),
        new(Tropical, WordPress, "palm trees beach"),
        new(Tropical, WordPress, "aerial view beach"),

        new(Earth, Commons, "Featured pictures of Earth from space"),
        new(Earth, Commons, "Featured pictures taken from satellites"),
        new(Earth, Nasa, "goddard modis"),
        new(Earth, Nasa, "goddard terra satellite"),
        new(Earth, Nasa, "goddard aqua satellite"),
        new(Earth, Nasa, "goddard phytoplankton"),
        new(Earth, Nasa, "goddard volcano"),
        new(Earth, Nasa, "aurora earth"),
        new(Earth, Nasa, "sunrise earth orbit"),

        new(NightSky, Commons, "Featured pictures of the Milky Way"),
        new(NightSky, Commons, "Featured pictures of aurora borealis"),
        new(NightSky, Commons, "Featured pictures of solar eclipses"),
        new(NightSky, Commons, "Quality images of aurora"),
        new(NightSky, Feed, "https://www.eso.org/public/images/feed/top100/", "ESO"),
        new(NightSky, Feed, "https://www.eso.org/public/images/feed/category/chile/", "ESO"),
        new(NightSky, Feed, "https://www.eso.org/public/images/feed/category/surveytelescopes/", "ESO"),
        new(NightSky, Feed, "https://noirlab.edu/public/images/feed/top100/", "NOIRLab"),
        new(NightSky, Feed, "https://noirlab.edu/public/images/iotw/feed/", "NOIRLab"),
    };
}
