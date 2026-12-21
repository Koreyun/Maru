using System.Net;
using Couch.Core.WebApps;
using Couch.Library.WebApps;
using Couch.Tests.Fakes;

namespace Couch.Tests.WebApps;

/// <summary>A web app's tile picture comes from the service's own icons; never the network here.</summary>
public sealed class SiteIconsTests
{
    private static readonly Uri Page = new("https://www.example.com/watch/");

    [Fact]
    public void Touch_icons_come_first_then_the_largest_icon_then_the_usual_places()
    {
        const string html = """
            <html><head>
            <link rel="icon" href="/favicon-16.png" sizes="16x16">
            <link rel="stylesheet" href="/site.css">
            <LINK REL="icon" HREF="icons/icon-192.png" SIZES="192x192">
            <link rel='apple-touch-icon' href='https://cdn.example.com/touch.png'>
            <link rel="icon" href="/logo.svg" type="image/svg+xml">
            <link rel="mask-icon" href="/mask.svg">
            <link rel="icon" href="http://plain.example.com/insecure.png">
            </head></html>
            """;
        var list = SiteIcons.Candidates(html, Page).Select(u => u.ToString()).ToList();
        Assert.Equal(
        [
            "https://cdn.example.com/touch.png",
            "https://www.example.com/watch/icons/icon-192.png",
            "https://www.example.com/favicon-16.png",
            "https://www.example.com/apple-touch-icon.png",
            "https://www.example.com/favicon.ico",
        ], list);
    }

    [Fact]
    public void With_no_page_the_usual_places_are_tried() =>
        Assert.Equal(["https://www.example.com/apple-touch-icon.png", "https://www.example.com/favicon.ico"],
            SiteIcons.Candidates(null, Page).Select(u => u.ToString()));

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D }, ".png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, ".jpg")]
    [InlineData(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 }, ".ico")]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, null)] // <svg
    [InlineData(new byte[] { 0x3C, 0x68, 0x74, 0x6D }, null)] // an HTML error page
    [InlineData(new byte[0], null)]
    public void Only_pictures_the_tile_can_draw_are_kept(byte[] bytes, string? kind) =>
        Assert.Equal(kind, SiteIcons.PictureKind(bytes));

    [Fact]
    public async Task The_first_icon_that_is_a_picture_is_kept_in_the_apps_icon_file()
    {
        var http = new Sites()
            .Page("https://www.example.com/", """<link rel="apple-touch-icon" href="/missing.png"><link rel="icon" href="/fake.png">""")
            .File("https://www.example.com/fake.png", "<html>not a picture</html>"u8.ToArray())
            .File("https://www.example.com/apple-touch-icon.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        string data = Path.Combine(Path.GetTempPath(), "maru-test-icons-" + Guid.NewGuid().ToString("N"));
        try
        {
            var app = new WebApp { Id = "example", Name = "Example", Url = "https://www.example.com/" };
            string? file = await new SiteIcons(new HttpClient(http), ListSink.Logger([])).FetchAsync(app, data);
            Assert.Equal(WebAppRules.IconFile(data, "example", ".png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]), file);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 1, 2, 3], File.ReadAllBytes(file!));
            Assert.All(http.Asked, u => Assert.StartsWith("https://www.example.com/", u));
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, recursive: true); }
    }

    [Fact]
    public async Task A_built_in_app_s_own_large_icon_is_used_first_and_its_page_is_not_read()
    {
        var http = new Sites()
            .Page("https://www.example.com/", """<link rel="icon" href="/small.png">""")
            .File("https://cdn.example.com/icon-512.png", [0x89, 0x50, 0x4E, 0x47, 5, 1, 2]);
        string data = Path.Combine(Path.GetTempPath(), "maru-test-icons-" + Guid.NewGuid().ToString("N"));
        try
        {
            var app = new WebApp { Id = "example", Name = "Example", Url = "https://www.example.com/", IconUrl = "https://cdn.example.com/icon-512.png" };
            string? file = await new SiteIcons(new HttpClient(http), ListSink.Logger([])).FetchAsync(app, data);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 5, 1, 2], File.ReadAllBytes(file!));
            Assert.Equal(["https://cdn.example.com/icon-512.png"], http.Asked);

            // Gone from the service: the page's icons as before.
            var moved = app with { IconUrl = "https://cdn.example.com/gone.png" };
            http.File("https://www.example.com/small.png", [0x89, 0x50, 0x4E, 0x47, 9]);
            file = await new SiteIcons(new HttpClient(http), ListSink.Logger([])).FetchAsync(moved, data);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 9], File.ReadAllBytes(file!));
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, recursive: true); }
    }

    [Fact]
    public async Task A_site_with_no_usable_icon_leaves_the_monogram()
    {
        var http = new Sites();
        var lines = new List<string>();
        var app = new WebApp { Id = "example", Name = "Example", Url = "https://www.example.com/" };
        Assert.Null(await new SiteIcons(new HttpClient(http), ListSink.Logger(lines)).FetchAsync(app, Path.GetTempPath()));
        Assert.Contains(lines, l => l.Contains("its letter is used", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_http_app_is_never_asked()
    {
        var http = new Sites();
        var app = new WebApp { Id = "plain", Name = "Plain", Url = "http://www.example.com/" };
        Assert.Null(await new SiteIcons(new HttpClient(http), ListSink.Logger([])).FetchAsync(app, Path.GetTempPath()));
        Assert.Empty(http.Asked);
    }

    private sealed class Sites : HttpMessageHandler
    {
        private readonly Dictionary<string, (string Type, byte[] Body)> _answers = new(StringComparer.Ordinal);
        public List<string> Asked { get; } = [];

        public Sites Page(string url, string html) { _answers[url] = ("text/html", System.Text.Encoding.UTF8.GetBytes(html)); return this; }
        public Sites File(string url, byte[] body) { _answers[url] = ("application/octet-stream", body); return this; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            Asked.Add(url);
            var response = _answers.TryGetValue(url, out var a)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(a.Body), RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("missing"), RequestMessage = request };
            return Task.FromResult(response);
        }
    }
}
