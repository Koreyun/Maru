using System.Net;
using Couch.Core.WebApps;
using Couch.Library.Games;
using Couch.Library.WebApps;
using Couch.Platform.Windows.Install;
using Couch.Platform.Windows.Tools;
using Couch.Shell.Desk;
using Couch.Shell.Pages.Apps;
using Couch.Tests.Fakes;

namespace Couch.Tests.WebApps;

/// <summary>Web app and download bugs from the 2026-12-17 bug hunt.</summary>
public sealed class WebAppHuntTests : IDisposable
{
    private const string Data = @"C:\data\Maru";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "maru-hunt-마루-" + Guid.NewGuid().ToString("N"));

    public WebAppHuntTests() => Directory.CreateDirectory(_temp);
    public void Dispose() => Directory.Delete(_temp, recursive: true);

    /// <summary>One app's Edge whose close is slow: it goes when the test says so.</summary>
    private sealed class SlowEdge : IWebAppHost
    {
        private readonly object _gate = new();
        private int _pid = 100;
        private readonly List<int> _running = [];
        public double Now { get; set; }
        public int Starts { get; private set; }
        public int Ended { get; private set; }
        public Action<double>? OnTick { get; set; }
        public bool ClosesAtOnce { get; init; } = true;

        public string? FindEdge(string? setting) => "msedge.exe";
        public void EnsureFolder(string folder) { }
        public IReadOnlyList<AppProcess> Processes(string profileFolder) { lock (_gate) return [.. _running.Select(p => new AppProcess(p, true))]; }
        public int Start(string edge, string arguments) { lock (_gate) { Starts++; _running.Add(++_pid); return _pid; } }
        public int StartTv(string edge, string arguments, TvPage page, Action<string> note) => Start(edge, arguments);
        public int Restore(string profileFolder) => 1;
        public int Close(string profileFolder) { lock (_gate) { if (ClosesAtOnce) _running.Clear(); return 1; } }
        public int Minimise(string profileFolder) => 1;
        public int End(string profileFolder) { lock (_gate) { Ended++; _running.Clear(); return 1; } }
        public void Quit() { lock (_gate) _running.Clear(); }
        public void Sleep(TimeSpan t) { Now += t.TotalSeconds; OnTick?.Invoke(Now); }
    }

    private static WebAppRun RunOn(SlowEdge edge, Func<TimeSpan, Task> delay) =>
        new(edge, id => WebAppCatalog.BuiltIn(id), () => new WebAppRunSettings(), Data, ListSink.Logger([]), clock: () => edge.Now, sleep: edge.Sleep, delay: delay);

    [Fact]
    public async Task An_app_opened_again_right_after_Guide_is_not_ended_by_the_first_ones_check()
    {
        var edge = new SlowEdge();
        var grace = new TaskCompletionSource();
        var run = RunOn(edge, _ => grace.Task);
        var netflix = WebAppGames.From(WebAppCatalog.BuiltIn("netflix")!);
        edge.OnTick = t => { if (t >= 5) run.RequestReturn("Guide"); };
        run.Run(netflix, _ => { }, CancellationToken.None);
        var firstCheck = run.AfterClose;
        Assert.False(firstCheck.IsCompleted);

        double opened = edge.Now;
        edge.OnTick = t =>
        {
            if (t >= opened + 4 && !grace.Task.IsCompleted) { grace.SetResult(); firstCheck.Wait(TimeSpan.FromSeconds(10)); }
            if (t >= opened + 10) edge.Quit(); // the person closes it themselves
        };
        var result = run.Run(netflix, _ => { }, CancellationToken.None);
        await firstCheck;
        Assert.Equal(0, edge.Ended);
        Assert.Equal(2, edge.Starts);
        Assert.True(result.PlayTime.TotalSeconds > 6, $"it ran {result.PlayTime.TotalSeconds} s");
    }

    [Fact]
    public async Task An_app_that_will_not_close_is_still_ended_when_another_app_is_opened()
    {
        var edge = new SlowEdge { ClosesAtOnce = false };
        var run = RunOn(edge, _ => Task.CompletedTask);
        edge.OnTick = t => { if (t >= 5) run.RequestReturn("Guide"); };
        run.Run(WebAppGames.From(WebAppCatalog.BuiltIn("netflix")!), _ => { }, CancellationToken.None);
        await run.AfterClose;
        Assert.Equal(1, edge.Ended);
    }

    // ---- pictures ----

    private static (DeskWebAppsModel Model, FakeFileSystem Files) Desk()
    {
        var fs = new FakeFileSystem();
        var m = new DeskWebAppsModel(new WebAppList(fs, Path.Combine(Data, WebAppList.FileName)), fs, Data, _ => Task.FromResult<string?>(null), ListSink.Logger([]));
        fs.Binary[@"D:\a.png"] = [0x89, 0x50, 0x4E, 0x47, 1];
        fs.Binary[@"D:\b.png"] = [0x89, 0x50, 0x4E, 0x47, 2];
        return (m, fs);
    }

    [Fact]
    public void The_letter_the_person_chose_is_not_replaced_by_the_sites_icon()
    {
        var (m, fs) = Desk();
        Assert.True(WebAppRules.WantsIcon(m.Apps.Single(a => a.Id == "plex"), _ => true)); // nothing chosen yet
        m.UseIconFile("plex", @"D:\a.png");
        m.UseLetter("plex");
        var saved = new WebAppList(fs, Path.Combine(Data, WebAppList.FileName)).Load();
        Assert.False(WebAppRules.WantsIcon(saved.Single(a => a.Id == "plex"), _ => false));
        m.UseIconFile("plex", @"D:\a.png");
        Assert.False(m.Apps.Single(a => a.Id == "plex").UseLetter);
    }

    [Fact]
    public async Task The_letter_chosen_for_an_app_of_ones_own_is_kept_too()
    {
        var (m, fs) = Desk();
        await m.AddAsync("Example", "https://example.com");
        m.UseIconFile("example", @"D:\a.png");
        m.UseLetter("example");
        Assert.True(new WebAppList(fs, Path.Combine(Data, WebAppList.FileName)).Find("example")!.UseLetter);
    }

    [Fact]
    public void Another_picture_gets_another_file_so_the_old_one_is_not_shown_from_memory()
    {
        var (m, fs) = Desk();
        m.UseIconFile("plex", @"D:\a.png");
        string first = m.Apps.Single(a => a.Id == "plex").IconFile!;
        m.UseIconFile("plex", @"D:\b.png");
        string second = m.Apps.Single(a => a.Id == "plex").IconFile!;
        Assert.NotEqual(first, second);
        Assert.False(fs.FileExists(first)); // nothing is left behind
        Assert.True(fs.FileExists(second));
        m.UseIconFile("plex", @"D:\b.png");
        Assert.True(fs.FileExists(second)); // the same picture again stays
        Assert.True(fs.FileExists(@"D:\a.png")); // the person's own files are never touched
    }

    // ---- downloads that stall ----

    /// <summary>Sends the first bytes and then nothing more, until told to stop.</summary>
    private sealed class StallingStream : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (!_sent) { _sent = true; buffer.Span[0] = 1; return 1; }
            await Task.Delay(System.Threading.Timeout.Infinite, cancel);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Answers(Func<string, HttpContent?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(answer(request.RequestUri!.ToString()) is { } c
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = c, RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
    }

    [Fact]
    public async Task A_download_that_stalls_ends_with_a_reason()
    {
        var lines = new List<string>();
        var downloader = new WindowsAdbDownloader(_temp, ListSink.Logger(lines), new Answers(_ => new StreamContent(new StallingStream()))) { StallLimit = TimeSpan.FromMilliseconds(200) };
        var result = await downloader.DownloadAsync(_ => { }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(result.Ok);
        Assert.Contains("stopped answering", result.Message);
    }

    private static readonly WebApp Example = new() { Id = "example", Name = "Example", Url = "https://www.example.com/" };

    [Fact]
    public async Task A_site_that_stalls_does_not_hold_up_its_icon()
    {
        var http = new HttpClient(new Answers(url => url switch
        {
            "https://www.example.com/" => new StreamContent(new StallingStream()),
            "https://www.example.com/favicon.ico" => new ByteArrayContent([0, 0, 1, 0, 1]),
            "https://www.example.com/apple-touch-icon.png" => new StreamContent(new StallingStream()),
            _ => null,
        }));
        var icons = new SiteIcons(http, ListSink.Logger([])) { AnswerLimit = TimeSpan.FromMilliseconds(200) };
        Assert.NotNull(await icons.FetchAsync(Example, _temp).WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Theory]
    [InlineData("made-up-charset")]
    [InlineData("\"utf-8\"")]
    [InlineData("ks_c_5601-1987")]
    public async Task A_page_in_an_unusual_character_set_still_gives_its_icon(string charset)
    {
        var http = new HttpClient(new Answers(url =>
        {
            if (url == "https://www.example.com/icon.png") return new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 7]);
            if (url != "https://www.example.com/") return null;
            var page = new ByteArrayContent("""<link rel="icon" href="/icon.png">"""u8.ToArray());
            page.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=" + charset);
            return page;
        }));
        string? file = await new SiteIcons(http, ListSink.Logger([])).FetchAsync(Example, _temp);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 7], File.ReadAllBytes(file!));
    }

    // ---- unpacking under a name Windows' tar cannot spell ----

    [Fact]
    public void An_archive_under_a_Korean_user_name_is_listed_and_unpacked()
    {
        if (!TarArchiveExtractor.IsAvailable) return;
        string source = Path.Combine(_temp, "one.txt");
        File.WriteAllText(source, "hello");
        string archive = Path.Combine(_temp, "download", "a.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, source, "one.txt");
        string into = Path.Combine(_temp, "unpacked");
        Directory.CreateDirectory(into);

        var tar = new TarArchiveExtractor();
        Assert.Equal(["one.txt"], tar.List(archive, CancellationToken.None));
        tar.Extract(archive, "one.txt", into, CancellationToken.None);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(into, "one.txt")));
    }
}
