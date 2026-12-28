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
        Assert.All(Enum.GetValues<PhotoCategory>(), category => Assert.True(ShippedSources.All.Where(s => s.Category == category).DistinctBy(s => s.Site).Count() >= 2));
    }

    [Fact]
    public async Task TheSameCategory_NeverComesTwiceInARow()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water, Cities, Earth));
        app.Settings.Categories = [Water, Cities, Earth];
        await app.LaunchAndStartAsync();
        List<PhotoCategory?> shown = [app.Rotation.Current!.Category];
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
            await foreach (var photo in app.Picker.CandidatesAsync([], [], [], TestContext.Current.CancellationToken))
            {
                asked.Add(photo.Source);
            }

            Assert.Contains("small", asked.Distinct().Take(2));
        }
    }

    [Fact]
    public async Task ASourceTheUserAdds_IsUsed_AndItsWaitingPhotosGoWhenItDoes()
    {
        await using var app = new TestApp(new FakeSource("a", 40, Water));
        var mine = new FakeSource("mine", 40, Water);
        app.Sources.Add(mine);
        app.Settings.Categories = [Water];
        await app.LaunchAndStartAsync();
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
        app.Clock.Advance(TimeSpan.FromHours(7));
        fake.Failure = new SourceException("a.example is busy");
        Assert.Equal(40, (await app.Lists.GetAsync(source, _ => true, TestContext.Current.CancellationToken)).Count);
        var status = app.Lists.Status(source);
        Assert.Equal((asked, "a.example is busy", app.Clock.GetUtcNow() + TimeSpan.FromMinutes(5)), (status.AskedUtc, status.Problem, status.WaitsUntilUtc));

        fake.Failure = null;
        await app.Lists.AskAsync(source, TestContext.Current.CancellationToken);
        Assert.Null(app.Lists.Status(source).Problem);
    }

    [Fact]
    public async Task AttachedPhotos_AreReadFromAFeed()
    {
        var photo = (await ReadAsync("""
            <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel><title>Image of the Day</title><item>
              <title>Dawn over the Andes</title><link>http://photos.example/dawn</link><dc:creator>Ann Lee</dc:creator>
              <description>&lt;p&gt;First light on the &lt;b&gt;highest&lt;/b&gt; peaks.&lt;/p&gt;</description>
              <enclosure url="http://photos.example/dawn.jpg" length="1" type="image/jpeg"/>
            </item></channel></rss>
            """)).Single();
        Assert.Equal(("Dawn over the Andes", "First light on the highest peaks.", "Ann Lee", "Image of the Day"), (photo.Title, photo.Description, photo.Credit, photo.Source));
        Assert.Equal(("https://photos.example/dawn.jpg", "https://photos.example/dawn"), (photo.ImageUrl, photo.PageUrl));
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
        Assert.Equal(("ESO", "CC BY 4.0", "https://cdn.eso.org/images/publicationjpg/one.jpg"), (photo.Source, photo.License, photo.ImageUrl));

        // A user who adds the same feed gets all of it.
        Assert.Equal(2, (await ReadAsync(feed, source with { IsOwn = true })).Count);
    }

    [Theory]
    [InlineData("Juno Captures Jupiter", "Clouds swirl in the north.", true)]
    [InlineData("Juno Captures Jupiter", "This artist's concept shows the spacecraft.", false)]
    [InlineData("Juno Captures Jupiter", "The storm in 2017 (left) and 2018 (right).", false)]
    [InlineData("Earth Observation", "Taken by the crew.", false)]
    public async Task NasasPictures_AreOnlyUsedWhenTheyAreASinglePhoto(string title, string description, bool used)
    {
        var json = $$"""{ "collection": { "items": [{ "data": [{ "nasa_id": "PIA1", "title": "{{title}}", "description": "{{description}}" }], "links": [{ "href": "https://images-assets.nasa.gov/image/PIA1/PIA1~large.jpg", "width": 1920, "height": 1280, "size": 1000 }] }] } }""";
        var source = new PhotoSource(Space, Nasa, "jupiter");
        Assert.Equal(used, (await ReadAsync(json, source)).Count == 1);

        // Whoever adds a search gets all it finds.
        Assert.Single(await ReadAsync(json, source with { IsOwn = true }));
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
    }

    [Theory]
    [InlineData("Castles at night", "Castles at night")]
    [InlineData("Category:Castles_at_night", "Castles at night")]
    [InlineData("https://commons.wikimedia.org/wiki/Category:Ch%C3%A2teaux_de_la_Loire?uselang=fr", "Châteaux de la Loire")]
    public async Task ACategoryOnCommons_CanBePastedAsAnAddress(string text, string query) =>
        Assert.Equal(query, await new CommonsProvider(new HttpClient()).FindAsync(text, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("photos.example/feed", "https://photos.example/feed")]
    [InlineData("https://photos.example/", "https://photos.example/rss?a=1&b=2")]
    [InlineData("https://photos.example/atom", "https://feeds.example/atom.xml")]
    [InlineData("https://photos.example/footer", "https://photos.example/blog/feed/")]
    public async Task ASitesFeed_IsFoundFromItsAddress(string text, string feed) => Assert.Equal(feed, await FindAsync(text));

    [Theory]
    [InlineData("http://photos.example/feed", "https://")]
    [InlineData("castles", "https://")]
    [InlineData("https://photos.example/none", "no feed at this address, and photos.example doesn’t point to one")]
    [InlineData("https://photos.example/missing", "photos.example has nothing at this address")]
    public async Task AnAddressWithoutAFeed_IsTurnedDown(string text, string reason) =>
        Assert.Contains(reason, (await Assert.ThrowsAsync<SourceException>(() => FindAsync(text))).Message);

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
    [InlineData("https://empty.example/feed", "No suitable photos")]
    [InlineData("https://small.example/feed", "No suitable photos")]
    public async Task ASourceThatDoesNotWork_IsTurnedDown_WithTheReason(string text, string reason)
    {
        using var check = new Check(Feed);
        check.Provider.Photos = text.Contains("small") ? [Check.Photo] : [];
        check.Provider.Failure = text.Contains("silent") ? new SourceException("silent.example is busy") : null;
        check.Internet.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var (source, problem) = await check.RunAsync(text);
        Assert.Null(source);
        Assert.Contains(reason, problem);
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

    private static Task<string> FindAsync(string text)
    {
        var internet = new FakeInternet
        {
            Answer = url => url.AbsolutePath == "/missing" ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage
            {
                Content = new StringContent(url.AbsolutePath switch
                {
                    "/feed" => "<?xml version=\"1.0\"?>\n<!-- Made by hand -->\n<rss><channel/></rss>",
                    "/" => """
                        <!DOCTYPE html><html><head><link rel="stylesheet" href="a.css">
                        <link rel="alternate" type="application/rss+xml" title="Comments" href="/comments/feed">
                        <link rel="alternate" type="application/rss+xml" title="Photos" href="/rss?a=1&amp;b=2"></head></html>
                        """,
                    "/footer" => "<html><a href='/about'>About</a> <a class='icon' href='/blog/feed/'>RSS</a></html>",
                    "/atom" => "<html><link href='https://feeds.example/atom.xml' type='application/atom+xml' rel='alternate'></html>",
                    _ => "<html><p>Welcome</p></html>",
                }),
            },
        };
        return new FeedProvider(new HttpClient(internet)).FindAsync(text, TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<Photo>> ReadAsync(string answer, PhotoSource? source = null)
    {
        var http = new HttpClient(new FakeInternet { Answer = _ => new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8) } });
        source ??= new PhotoSource(Nature, Feed, "https://photos.example/feed") { IsOwn = true };
        IPhotoProvider provider = source.Kind switch { Nasa => new NasaProvider(http), LibraryOfCongress => new LibraryOfCongressProvider(http), _ => new FeedProvider(http) };
        return await provider.GetPhotosAsync(source, TestContext.Current.CancellationToken);
    }

    /// <summary>Adding a source to Nature, with answers made up by the test.</summary>
    private sealed class Check(SourceKind kind) : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("AndyScape-test-").FullName;

        public static Photo Photo { get; } = new() { Id = "feed:2", Source = "A photo blog", Category = Nature, Title = "A photo", ImageUrl = "https://photos.example/large.jpg" };

        public FakeInternet Internet { get; } = new();

        public Answers Provider { get; } = new(kind);

        public Task<(PhotoSource? Source, string? Problem)> RunAsync(string text)
        {
            var lists = new SourceLists(new Settings(), [new(Nature, Feed, "https://known.example/feed", "Known")], [Provider], Path.Combine(_folder, "Sources"), TimeProvider.System);
            return new SourceChecker(lists, new ImageCacheService(new HttpClient(Internet), Path.Combine(_folder, "Images"))).CheckAsync(Nature, kind, text, TestContext.Current.CancellationToken);
        }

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
