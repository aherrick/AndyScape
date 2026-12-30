using System.Net;
using System.Text;
using AndyScape.Models;
using AndyScape.Providers;
using AndyScape.Services;
using static AndyScape.Models.PhotoCategory;
using static AndyScape.Models.SourceKind;

namespace AndyScape.Tests;

public class SourceTests
{
    [Fact]
    public void ShippedSources_AreAllDifferent_AndEveryCategoryHasSeveral()
    {
        Assert.Equal(ShippedSources.All.Count, ShippedSources.All.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(PhotoCategory.Shipped, category => Assert.True(ShippedSources.All.Where(s => s.Category == category).DistinctBy(s => s.Site).Count() >= 2));
        Assert.Equal(PhotoCategory.Shipped, ShippedSources.All.Select(s => s.Category).Distinct());
    }

    [Fact]
    public async Task SettingsFromBeforeOwnCategories_StillWork()
    {
        await using var app = new TestApp(new FakeSource("a", 40, NightSky, Water, Space));
        File.WriteAllText(Path.Combine(app.Store.Folder, "settings.json"), """
            {
              "intervalMinutes": 60,
              "categories": [ "NightSky", "Water" ],
              "folders": [],
              "ownSources": [ { "category": "NightSky", "kind": "Commons", "query": "Featured pictures of comets" } ],
              "sourcesOff": [ "Feed:Water:https://a.example/a" ]
            }
            """);
        await app.LaunchAsync();
        await app.LaunchAsync();
        Assert.Equal([NightSky, Water], app.Settings.Categories);
        Assert.Equal(["Feed:NightSky:https://a.example/a", "Commons:NightSky:Featured pictures of comets"], app.Lists.For(NightSky).Select(s => s.Id));
        Assert.Empty(app.Lists.For(Water));
        Assert.Equal([NightSky, Water, Space], app.Lists.Categories);
    }

    [Fact]
    public async Task PhotosHiddenByAnEarlierVersion_AreFoundInTheLists_AndStayHidden()
    {
        await using var app = new TestApp(new FakeSource("a", 3, Space, Water));
        await app.LaunchAsync();
        foreach (var source in app.Lists.All.ToArray())
        {
            await app.Lists.FetchAsync(source, TestContext.Current.CancellationToken);
        }

        File.WriteAllText(Path.Combine(app.Store.Folder, "settings.json"), """
            {
              "categories": [ "Space", "Water" ],
              "sourcesOff": [ "Feed:Water:https://a.example/a" ],
              "hidden": [ "nasa:carina_nebula", "a:Water-2", "commons:102151353", "a:Space-1" ]
            }
            """);
        for (var i = 0; i < 2; i++)
        {
            await app.LaunchAsync();
            Assert.Equal(
                [(Space, "Cosmic Cliffs in the Carina Nebula"), (Water, "Water photo 2"), (null, "commons:102151353"), (Space, "Space photo 1")],
                app.Settings.HiddenPhotos.Select(p => (p.Category, p.Title)));
            Assert.Null(app.Settings.Hidden);

            // By the next time, the lists may have other photos.
            Directory.Delete(Path.Combine(app.Folder, "data", "Cache", "Sources"), recursive: true);
        }

        for (var i = 0; i < 6; i++)
        {
            await app.Rotation.NextAsync();
            Assert.NotEqual("a:Space-1", app.CurrentId);
        }
    }

    [Fact]
    public async Task AnOwnCategory_GetsItsShare_AndIsGoneWithItsLastSource()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        var mine = new FakeSource("mine", 40, "Castles");
        app.Sources.Add(mine);
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        Assert.Equal([Water], app.Lists.Categories);
        await app.Rotation.SetMixAsync(s => (s.OwnSources, s.Categories) = ([.. mine.All], [Water, "Castles"]));

        // It's still there after a restart, and takes turns with the other one.
        await app.LaunchAsync();
        Assert.Equal([Water, "Castles"], app.Lists.Categories);
        List<string?> shown = [];
        for (var i = 0; i < 10; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
            shown.Add(app.Rotation.Current!.Category);
        }

        Assert.InRange(shown.Count(c => c == "Castles"), 4, 5);
        Assert.Contains(app.Store.State.Upcoming, p => p.Category == "Castles");

        await app.Rotation.SetMixAsync(s => (s.OwnSources, s.Categories) = ([], [Water]));
        await app.Rotation.Filling;
        Assert.Equal([Water], app.Lists.Categories);
        Assert.Equal(2, app.Store.State.Upcoming.Count);
        Assert.All(app.Store.State.Upcoming, p => Assert.Equal(Water, p.Category));
    }

    [Theory]
    [InlineData("space", true)]
    [InlineData(" Night Sky ", true)]
    [InlineData("NightSky", true)]
    [InlineData("my photos", true)]
    [InlineData("castles", true)]
    [InlineData("Castles at night", false)]
    [InlineData("Night", false)]
    [InlineData("", false)]
    public void ANewCategory_NeedsANameOfItsOwn(string name, bool isTaken)
    {
        var folder = Directory.CreateTempSubdirectory("AndyScape-test-").FullName;
        var settings = new Settings { OwnSources = [new("Castles", Commons, "Featured pictures of castles")] };
        Assert.Equal(isTaken, new SourceLists(settings, ShippedSources.All, [], folder, TimeProvider.System).IsTaken(name));
        Directory.Delete(folder);
    }

    [Fact]
    public async Task TheSameCategory_NeverComesTwiceInARow()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water, Cities, Earth));
        app.Settings.Categories = [Water, Cities, Earth];
        await app.LaunchAsync();
        List<string?> shown = [app.Rotation.Current!.Category];
        for (var i = 0; i < 12; i++)
        {
            await app.Rotation.NextAsync();
            await app.Rotation.Filling;
            shown.Add(app.Rotation.Current!.Category);
        }

        Assert.All(shown.Zip(shown.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
    }

    [Fact]
    public async Task EverySite_GetsATurn_BeforeAnyGetsASecond()
    {
        await using var app = new TestApp([.. Enumerable.Range(0, 8).Select(i => new FakeSource($"big{i}", 9, Water) { Site = "big" }), new FakeSource("small", 9, Water)]);
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        for (var i = 0; i < 10; i++)
        {
            List<string> asked = [];
            await foreach (var photo in app.Picker.CandidatesAsync([], [], [], false, TestContext.Current.CancellationToken))
            {
                asked.Add(photo.Source);
            }

            Assert.Contains("small", asked.Distinct().Take(2));
        }
    }

    [Fact]
    public async Task TheSlowestSite_DeliversInTheBackground_WhileThereAreOthers()
    {
        await using var app = new TestApp(new FakeSource("fast", 80, Water), new FakeSource("slow", 80, Water) { Kind = SourceKind.LibraryOfCongress });
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        HashSet<string> waiting = [];
        for (var i = 0; i < 15; i++)
        {
            waiting.UnionWith(app.Store.State.Upcoming.Select(p => p.Source));

            // When none is ready, someone has to wait for the next one.
            app.Store.State.Upcoming = [];
            await app.Rotation.NextAsync();
            Assert.Equal("fast", app.Rotation.Current!.Source);
            await app.Rotation.Filling;
        }

        Assert.Contains("slow", waiting);

        // It's still better than none.
        app.Settings.SourcesOff = [app.Sources[0].All.Single().Id];
        app.Store.State.Upcoming = [];
        await app.Rotation.NextAsync();
        Assert.Equal("slow", app.Rotation.Current!.Source);
    }

    [Fact]
    public async Task ASourceTheUserAdds_IsUsed_AndItsWaitingPhotosGoWhenItDoes()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        var mine = new FakeSource("mine", 40, Water);
        app.Sources.Add(mine);
        app.Settings.Categories = [Water];
        await app.LaunchAsync();
        await app.Rotation.SetMixAsync(s =>
        {
            s.OwnSources = [.. mine.All];
            s.SourcesOff = [app.Sources[0].All.Single().Id];
        });
        await app.Rotation.Filling;
        Assert.All(app.Store.State.Upcoming, p => Assert.Equal("mine", p.Source));

        // It's all still there after a restart.
        await app.LaunchAsync();
        Assert.Equal(2, app.Store.State.Upcoming.Count);
        Assert.True(app.Lists.For(Water).Single().IsOwn);

        await app.Rotation.SetMixAsync(s => (s.OwnSources, s.SourcesOff) = ([], []));
        await app.Rotation.Filling;
        Assert.Equal(2, app.Store.State.Upcoming.Count);
        Assert.All(app.Store.State.Upcoming, p => Assert.Equal("a", p.Source));
    }

    [Fact]
    public async Task Status_TellsWhatASourceOffers_AndWhyItDoesNot()
    {
        var fake = new FakeSource("a", 40, Water);
        await using var app = new TestApp(fake);
        app.Settings.Categories = [];
        await app.LaunchAsync();
        var source = fake.All.Single();
        Assert.Equal(new SourceStatus(null, null, null, null), app.Lists.Status(source));

        await app.Lists.AskAsync(source, TestContext.Current.CancellationToken);
        var asked = app.Clock.GetUtcNow();
        Assert.Equal(40, app.Lists.Status(source).Photos!.Count);

        // The last list stays in use while the source is out.
        app.Clock.Advance(TimeSpan.FromHours(25));
        fake.Failure = new SourceException("a.example is busy");
        Assert.Equal(40, (await app.Lists.GetAsync(source, TestContext.Current.CancellationToken)).Count);
        var status = app.Lists.Status(source);
        Assert.Equal((asked, "a.example is busy", app.Clock.GetUtcNow() + TimeSpan.FromMinutes(5)), (status.AskedUtc, status.Problem, status.WaitsUntilUtc));

        fake.Failure = null;
        await app.Lists.AskAsync(source, TestContext.Current.CancellationToken);
        Assert.Null(app.Lists.Status(source).Problem);
    }

    [Fact]
    public async Task ASource_IsAskedOnceADay()
    {
        var fake = new FakeSource("a", 40, Water);
        await using var app = new TestApp(fake);
        app.Settings.Categories = [];
        await app.LaunchAsync();
        async Task<int> RequestsAfterAsync(TimeSpan time)
        {
            app.Clock.AdjustTime(app.Clock.GetUtcNow() + time);
            await app.Lists.GetAsync(fake.All.Single(), TestContext.Current.CancellationToken);
            return fake.Requests;
        }

        Assert.Equal(1, await RequestsAfterAsync(TimeSpan.Zero));
        Assert.Equal(1, await RequestsAfterAsync(TimeSpan.FromHours(23)));
        Assert.Equal(2, await RequestsAfterAsync(TimeSpan.FromHours(1)));

        // The clock was years ahead, and now it's right again.
        Assert.Equal(3, await RequestsAfterAsync(TimeSpan.FromDays(-1000)));
    }

    [Fact]
    public async Task AttachedPhotos_AreReadFromAFeed()
    {
        var photo = (await ReadAsync("""
            <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel><title>Image of the Day</title><item>
              <title>Dawn over the Andes</title><link>http://photos.example/dawn</link><dc:creator>Ann Lee</dc:creator>
              <description>&lt;p&gt;First light on the &lt;b&gt;highest&lt;/b&gt; peaks.&lt;/p&gt;</description>
              <enclosure url="http://photos.example/dawn.jpg" length="1" type="image/jpeg"/><thumbnail xmlns="http://search.yahoo.com/mrss/" url="/small/dawn.jpg"/>
            </item></channel></rss>
            """)).Single();
        Assert.Equal(("Dawn over the Andes", "First light on the highest peaks.", "Ann Lee", "Image of the Day"), (photo.Title, photo.Description, photo.Credit, photo.Source));
        Assert.Equal(("https://photos.example/dawn.jpg", "https://photos.example/small/dawn.jpg", "https://photos.example/dawn"), (photo.ImageUrl, photo.SmallImageUrl, photo.PageUrl));
    }

    [Fact]
    public async Task TheLargestOfSeveralAttachments_IsUsed()
    {
        var photo = (await ReadAsync("""
            <rss xmlns:media="http://search.yahoo.com/mrss/"><channel><title>Photos</title><item><title>Dawn over the Andes</title>
              <media:group>
                <media:content url="https://photos.example/small.jpg" medium="image" width="800"/>
                <media:content url="https://photos.example/large.jpg" medium="image" width="4000"/>
                <media:content url="https://photos.example/film.mp4" medium="video" width="8000"/>
              </media:group>
            </item></channel></rss>
            """)).Single();
        Assert.Equal("https://photos.example/large.jpg", photo.ImageUrl);
    }

    [Fact]
    public async Task PhotosInTheText_AreFound_InTheirLargerCopies()
    {
        var photos = await ReadAsync("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>A photo blog</title>
              <entry><title>Linked</title><link rel="alternate" href="https://photos.example/1"/><author><name>Ann Lee</name></author>
                <content type="html">&lt;a href="/full/one.jpg"&gt;&lt;img src="/small/one.jpg"&gt;&lt;/a&gt;</content></entry>
              <entry><title>Resized</title><link href="https://photos.example/2"/>
                <summary type="html">&lt;img class="x" src="https://photos.example/two-1024x683.jpg"&gt;</summary></entry>
              <entry><title>Only words</title><link href="https://photos.example/3"/><summary>Nothing to see.</summary></entry>
            </feed>
            """);
        Assert.Equal(["Linked", "Resized"], photos.Select(p => p.Title));
        Assert.Equal(("https://photos.example/full/one.jpg", "https://photos.example/1", "Ann Lee"), (photos[0].ImageUrl, photos[0].PageUrl, photos[0].Credit));
        Assert.Equal(("https://photos.example/two.jpg", "https://photos.example/two-1024x683.jpg"), (photos[1].ImageUrl, photos[1].OtherImageUrl));
        Assert.Equal((null, "https://photos.example/two-1024x683.jpg"), (photos[0].SmallImageUrl, photos[1].SmallImageUrl));
    }

    [Theory]
    [InlineData("/wiki/images/lake.jpg", "/wiki/images/lake.jpg")]
    [InlineData("/wiki/File:Lake.jpg", "/small/lake.jpg")]
    [InlineData("https://photos.example/wiki/%D0%A4%D0%B0%D0%B9%D0%BB:Lake.jpg?a=1", "/small/lake.jpg")]
    public async Task APictureThatLinksToItsPage_IsUsedItself(string link, string used)
    {
        var photo = (await ReadAsync($"""
            <rss><channel><title>A wiki</title><item><title>A lake</title><description>&lt;a class="image" href="{link}"&gt;&lt;img src="/small/lake.jpg"&gt;&lt;/a&gt;</description></item></channel></rss>
            """)).Single();
        Assert.Equal("https://photos.example" + used, photo.ImageUrl);
    }

    [Theory]
    [InlineData("https://commons.wikimedia.org/wiki/Special:Redirect/file/Lake_Bondhus,_Norway.jpg?width=300")]
    [InlineData("//thumb.wikimedia.org/wikipedia/commons/thumb/1/1c/Lake_Bondhus,_Norway.jpg/330px-Lake_Bondhus,_Norway.jpg?utm_source=commons")]
    public async Task WikimediasFeeds_BringThePhotosInALargeCopy(string picture)
    {
        var photo = (await ReadAsync($"""
            <rss><channel><title>Featured pictures of lakes</title><item><title>Lake Bondhus, Norway 02.jpg</title><link>https://commons.wikimedia.org/wiki/File:Lake_Bondhus,_Norway.jpg</link>
              <description>&lt;a href="https://commons.wikimedia.org/wiki/File:Lake_Bondhus,_Norway.jpg"&gt;&lt;img src="{picture}"/&gt;&lt;/a&gt;</description></item></channel></rss>
            """)).Single();
        const string copies = "https://commons.wikimedia.org/wiki/Special:Redirect/file/Lake_Bondhus,_Norway.jpg?width=";
        Assert.Equal(("Lake Bondhus, Norway", copies + 3840, copies + 250), (photo.Title, photo.ImageUrl, photo.SmallImageUrl));
    }

    [Fact]
    public async Task ObservatoryPhotos_ComeInTheCopyForPrint_WithTheirLicense()
    {
        var source = ShippedSources.All.First(s => s.Name == "ESO");
        const string feed = """
            <rss><channel><title>Top 100</title>
              <item><title>The Whirlpool Galaxy</title><link>https://www.eso.org/public/images/one/</link><description>A spiral.</description><enclosure url="https://cdn.eso.org/images/screen/one.jpg" type="image/jpeg"/></item>
              <item><title>Artist’s impression of a black hole</title><link>https://www.eso.org/public/images/two/</link><description>A drawing.</description><enclosure url="https://cdn.eso.org/images/screen/two.jpg" type="image/jpeg"/></item>
            </channel></rss>
            """;
        var photo = (await ReadAsync(feed, source)).Single();
        Assert.Equal(("ESO", "CC BY 4.0"), (photo.Source, photo.License));
        Assert.Equal(("https://cdn.eso.org/images/publicationjpg/one.jpg", "https://cdn.eso.org/images/thumb300y/one.jpg"), (photo.ImageUrl, photo.SmallImageUrl));

        // A user who adds the same feed gets all of it.
        Assert.Equal(2, (await ReadAsync(feed, source with { IsOwn = true })).Count);
    }

    [Fact]
    public async Task AnObservatorysNightSky_ComesWithoutItsVisitorsFoxesAndCollages()
    {
        const string feed = """
            <rss><channel><title>Chile</title>
              <item><title>A magical night in the desert</title><description>Thousands of stars above strange rocks.</description><enclosure url="https://cdn.eso.org/images/screen/one.jpg" type="image/jpeg"/></item>
              <item><title>Two-wheeled guests</title><description>They came on motorcycles.</description><enclosure url="https://cdn.eso.org/images/screen/two.jpg" type="image/jpeg"/></item>
              <item><title>Culpeos in the Atacama</title><description>The desert is home to foxes, too.</description><enclosure url="https://cdn.eso.org/images/screen/three.jpg" type="image/jpeg"/></item>
              <item><title>Three Faces of the Moon</title><description>This image compares the full Moon with one at sunset.</description><enclosure url="https://cdn.eso.org/images/screen/four.jpg" type="image/jpeg"/></item>
              <item><title>The Carina Nebula</title><description>Seen from the desert at night.</description><enclosure url="https://cdn.eso.org/images/screen/five.jpg" type="image/jpeg"/></item>
            </channel></rss>
            """;
        foreach (var source in ShippedSources.All.Where(s => s.Kind == Feed && s.Category == NightSky))
        {
            Assert.Equal("A magical night in the desert", Assert.Single(await ReadAsync(feed, source)).Title);
        }
    }

    [Fact]
    public async Task AnyOtherFeedInTheList_NeedNotBeAboutTheSky()
    {
        const string feed = """
            <rss><channel><title>Islands</title>
              <item><title>Lagoon at noon</title><description>Palm trees and turquoise water.</description><enclosure url="https://photos.example/lagoon.jpg" type="image/jpeg"/></item>
            </channel></rss>
            """;
        Assert.Equal("Lagoon at noon", Assert.Single(await ReadAsync(feed, new(Tropical, Feed, "https://photos.example/feed", "Islands"))).Title);
    }

    [Theory]
    [InlineData("https://esahubble.org/images/feed/top100/", "https://esahubble.org/images/archive/top100/")]
    [InlineData("https://www.eso.org/public/images/feed/category/chile/", "https://www.eso.org/public/images/archive/category/chile/")]
    [InlineData("https://noirlab.edu/public/images/iotw/feed/", "https://noirlab.edu/public/images/iotw/")]
    public void AnObservatorysFeed_LeadsToThePageWithTheSamePhotos(string feed, string page)
    {
        var source = ShippedSources.All.First(s => s.Query == feed);
        Assert.Equal(page, new FeedProvider(new HttpClient()).PageFor(source));
    }

    [Theory]
    [InlineData("Juno Captures Jupiter", "Clouds swirl in the north.", true)]
    [InlineData("Juno Captures Jupiter", "This artist's concept shows the spacecraft.", false)]
    [InlineData("Juno Captures Jupiter", "The storm in 2017 (left) and 2018 (right).", false)]
    [InlineData("Earth Observation", "Taken by the crew.", false)]
    public async Task NasasPictures_AreOnlyUsedWhenTheyAreASinglePhoto(string title, string description, bool used)
    {
        var json = $$"""{ "collection": { "items": [{ "data": [{ "nasa_id": "PIA1", "title": "{{title}}", "description": "{{description}}" }], "links": [{ "href": "https://images-assets.nasa.gov/image/PIA1/PIA1~large.jpg", "width": 1920, "height": 1280, "size": 1000 }, { "href": "http://images-assets.nasa.gov/image/PIA1/PIA1~thumb.jpg", "rel": "preview" }] }] } }""";
        var source = new PhotoSource(Space, Nasa, "jupiter");
        Assert.Equal(used, (await ReadAsync(json, source)).Count == 1);

        // Whoever adds a search gets all it finds.
        var photo = Assert.Single(await ReadAsync(json, source with { IsOwn = true }));
        Assert.Equal("https://images-assets.nasa.gov/image/PIA1/PIA1~thumb.jpg", photo.SmallImageUrl);
    }

    [Theory]
    [InlineData("pct:25", 1539, 1180, 3840)]
    [InlineData("pct:50", 1435, 1123, 2870)] // smaller than asked for elsewhere, so all of it
    [InlineData("pct:50", 800, 600, null)] // too small for a desktop
    public async Task ScansFromTheLibrary_AreNeverEnlarged(string copy, int width, int height, int? asked)
    {
        const string scan = "https://tile.loc.gov/image-services/iiif/service:pnp:1";
        var json = $$"""{ "results": [{ "id": "http://www.loc.gov/item/1/", "title": "Canyon view, Arizona", "image_url": ["{{scan}}/full/{{copy}}/0/default.jpg#h={{height}}&w={{width}}"] }] }""";
        var photo = (await ReadAsync(json, new(Mountains, LibraryOfCongress, "canyon"))).SingleOrDefault();
        Assert.Equal((asked is null ? null : $"{scan}/full/{asked},/0/default.jpg", asked), (photo?.ImageUrl, photo?.Width));
        Assert.Equal(asked is null ? null : $"{scan}/full/320,/0/default.jpg", photo?.SmallImageUrl);
    }

    [Theory]
    [InlineData("https://upload.wikimedia.org/wikipedia/commons/thumb/1/1c/Lake_Bondhus,_Norway.jpg/3840px-Lake_Bondhus,_Norway.jpg?utm_source=commons")]
    [InlineData("https://upload.wikimedia.org/wikipedia/commons/1/1c/Lake_Bondhus,_Norway.jpg?utm_source=commons")] // no larger than that, so it's the original
    public async Task PicturesOnCommons_ComeWithASmallCopy(string image)
    {
        var json = $$"""{ "query": { "pages": [{ "pageid": 1, "title": "File:Lake Bondhus, Norway.jpg", "imageinfo": [{ "mime": "image/jpeg", "thumburl": "{{image}}", "thumbwidth": 3840, "thumbheight": 2160 }] }] } }""";
        var photo = (await ReadAsync(json, new(Water, Commons, "Featured pictures of lakes"))).Single();
        Assert.Equal((image, "https://upload.wikimedia.org/wikipedia/commons/thumb/1/1c/Lake_Bondhus,_Norway.jpg/250px-Lake_Bondhus,_Norway.jpg?utm_source=commons"), (photo.ImageUrl, photo.SmallImageUrl));
    }

    [Fact]
    public async Task WordPressPhotos_ComeWithASmallCopy()
    {
        const string json = """
            [{ "id": 1, "link": "https://wordpress.org/photos/photo/1/", "content": { "rendered": "<p>A turquoise lake.</p>" }, "_embedded": { "wp:featuredmedia": [{ "source_url": "https://pd.w.org/lake.jpg",
              "media_details": { "width": 3000, "height": 2000, "filesize": 1000, "sizes": { "medium": { "source_url": "https://pd.w.org/lake-300x200.jpg" } } } }] } }]
            """;
        var photo = (await ReadAsync(json, new(Water, WordPress, "turquoise water"))).Single();
        Assert.Equal(("https://pd.w.org/lake.jpg", "https://pd.w.org/lake-300x200.jpg"), (photo.ImageUrl, photo.SmallImageUrl));
    }

    [Theory]
    [InlineData("Castles at night", "Castles at night")]
    [InlineData("Category:Castles_at_night", "Castles at night")]
    [InlineData("https://commons.wikimedia.org/wiki/Category:Ch%C3%A2teaux_de_la_Loire?uselang=fr", "Châteaux de la Loire")]
    public void ACategoryOnCommons_CanBePastedAsAnAddress(string text, string query) =>
        Assert.Equal(query, new CommonsProvider(new HttpClient()).QueryFor(text));

    [Fact]
    public void AFeed_NeedsASecureAddress()
    {
        var feeds = new FeedProvider(new HttpClient());
        Assert.Equal("https://photos.example/feed?a=1", feeds.QueryFor("photos.example/feed?a=1"));
        Assert.All(["http://photos.example/feed", "castles"], text => Assert.Contains("https://", Assert.Throws<SourceException>(() => feeds.QueryFor(text)).Message));
    }

    [Theory]
    [InlineData("<html xmlns='http://www.w3.org/1999/xhtml'><title>A photo blog</title></html>")]
    [InlineData("<!DOCTYPE html><html><p>Welcome<br></html>")]
    public async Task APage_IsNotAFeed(string page) =>
        Assert.Equal("photos.example has no feed at this address", (await Assert.ThrowsAsync<SourceException>(() => ReadAsync(page))).Message);

    [Fact]
    public async Task ASearchThatFindsPhotos_CanBeAdded()
    {
        using var check = new Check(Nasa);
        check.Provider.Photos = [Check.Photo];
        Assert.Equal((new PhotoSource(Nature, Nasa, "apollo moon") { IsOwn = true }, null), await check.RunAsync(" apollo moon "));
    }

    [Fact]
    public async Task AFeed_IsNamedAfterItself_OnceOneOfItsPhotosFits()
    {
        using var check = new Check(Feed);
        check.Provider.Photos = [Check.Photo with { ImageUrl = "https://photos.example/small.jpg", Id = "feed:1" }, Check.Photo];
        var small = await Jpeg.CreateAsync(1280, 720);
        check.Internet.Answer = url => url.AbsolutePath == "/small.jpg" ? new HttpResponseMessage { Content = new ByteArrayContent(small) } : null;
        Assert.Equal((new PhotoSource(Nature, Feed, "https://photos.example/feed", "A photo blog") { IsOwn = true }, null), await check.RunAsync("https://photos.example/feed"));
    }

    [Theory]
    [InlineData("https://known.example/feed", "already")]
    [InlineData("https://silent.example/feed", "silent.example is busy.")]
    [InlineData("https://slow.example/feed", "slow.example took too long. Try again in a moment.")]
    [InlineData("https://empty.example/feed", "No suitable photos")]
    [InlineData("https://small.example/feed", "No suitable photos")]
    public async Task ASourceThatDoesNotWork_IsTurnedDown_WithTheReason(string text, string reason)
    {
        using var check = new Check(Feed);
        check.Provider.Photos = text.Contains("small") ? [Check.Photo] : [];
        check.Provider.Failure = text.Contains("silent") ? new SourceException("silent.example is busy")
            : text.Contains("slow") ? new SourceException("slow.example took too long", inner: new TaskCanceledException()) : null;
        check.Internet.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var (source, problem) = await check.RunAsync(text);
        Assert.Null(source);
        Assert.Contains(reason, problem);
    }

    [Fact]
    public async Task AWrongAddress_DoesNotCountAgainstTheOthersOnItsSite()
    {
        using var check = new Check(Feed);
        check.Provider.Failure = new SourceException("known.example has no feed at this address");
        Assert.Equal((null, "known.example has no feed at this address."), await check.RunAsync("https://known.example/about"));
        Assert.Null(check.Lists.Status(Check.Known).Problem);
    }

    [Theory]
    [InlineData(403, "photos.example doesn’t let AndyScape in")]
    [InlineData(404, "photos.example has nothing at this address")]
    [InlineData(429, "photos.example is busy")]
    [InlineData(200, "photos.example has no feed at this address")]
    public async Task ReasonsAreInPlainWords(int status, string reason)
    {
        var internet = new FakeInternet { Answer = _ => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("<html><p>Welcome<br></html>") } };
        var e = await Assert.ThrowsAsync<SourceException>(() => new HttpClient(internet).GetXmlAsync("https://photos.example/feed", TestContext.Current.CancellationToken));
        Assert.Equal(reason, e.Message);
    }

    [Fact]
    public void FileNames_AreDifferentForEachId_AndNeverTooLong()
    {
        string[] ids = ["nasa:a-b", "nasa:a b", "nasa:A-b", "feed:https://photos.example/" + new string('x', 500), "feed:https://photos.example/" + new string('x', 501)];
        var names = ids.Select(FileNames.For).ToArray();
        Assert.Equal(ids.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.Matches("^[a-z0-9_-]{1,80}$", name));
    }

    private static async Task<IReadOnlyList<Photo>> ReadAsync(string answer, PhotoSource? source = null)
    {
        var http = new HttpClient(new FakeInternet { Answer = _ => new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8) } });
        source ??= new PhotoSource(Nature, Feed, "https://photos.example/feed") { IsOwn = true };
        IPhotoProvider[] providers = [new CommonsProvider(http), new NasaProvider(http), new LibraryOfCongressProvider(http), new WordPressProvider(http), new FeedProvider(http)];
        return await providers.Single(p => p.Kind == source.Kind).GetPhotosAsync(source, TestContext.Current.CancellationToken);
    }

    /// <summary>Adding a source to Nature, with answers made up by the test.</summary>
    private sealed class Check(SourceKind kind) : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("AndyScape-test-").FullName;

        public static Photo Photo { get; } = new() { Id = "feed:2", Source = "A photo blog", Category = Nature, Title = "A photo", ImageUrl = "https://photos.example/large.jpg" };

        public static PhotoSource Known { get; } = new(Nature, Feed, "https://known.example/feed", "Known");

        public FakeInternet Internet { get; } = new();

        public Answers Provider { get; } = new(kind);

        public SourceLists Lists => field ??= new(new Settings(), [Known], [Provider], Path.Combine(_folder, "Sources"), TimeProvider.System);

        public Task<(PhotoSource? Source, string? Problem)> RunAsync(string text) =>
            new SourceChecker(Lists, new ImageCacheService(new HttpClient(Internet), Path.Combine(_folder, "Images"))).CheckAsync(Nature, kind, text, TestContext.Current.CancellationToken);

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    private sealed class Answers(SourceKind kind) : IPhotoProvider
    {
        public SourceKind Kind => kind;

        public IReadOnlyList<Photo> Photos { get; set; } = [];

        public SourceException? Failure { get; set; }

        public string PageFor(PhotoSource source) => source.Query;

        public Task<IReadOnlyList<Photo>> GetPhotosAsync(PhotoSource source, CancellationToken cancellationToken) =>
            Failure is null ? Task.FromResult(Photos) : Task.FromException<IReadOnlyList<Photo>>(Failure);
    }
}
