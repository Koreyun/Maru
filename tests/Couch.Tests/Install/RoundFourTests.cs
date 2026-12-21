using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Install;
using Couch.Core.Remote;
using Couch.Core.Settings;
using Couch.Platform.Windows.Install;
using Couch.Platform.Windows.Remote;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Shell.Media;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Install;

/// <summary>Round 4 of the 2026-12-17 bug hunt: what a new user meets.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
public sealed class RoundFourTests : IDisposable
{
    private readonly string _mpv = Path.Combine(Path.GetTempPath(), "maru-tests", "round4-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _log = [];

    public RoundFourTests() => Directory.CreateDirectory(_mpv);

    public void Dispose()
    {
        try { Directory.Delete(_mpv, recursive: true); } catch (IOException) { }
    }

    private static readonly VideoPlayerRelease Release = new("20261111", new Uri("https://example.test/mpv.7z"), new string('0', 64), 1000, "libmpv-2.dll");

    private sealed class Http(Func<HttpContent> content) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content(), RequestMessage = request });
        }
    }

    private sealed class Unpacker(bool can) : IArchiveExtractor
    {
        public bool CanRead7z => can;
        public IReadOnlyList<string> List(string archive, CancellationToken ct) => [];
        public void Extract(string archive, string entry, string folder, CancellationToken ct) { }
    }

    /// <summary>One byte, then silence until it is cancelled: a connection lost without a word.</summary>
    private sealed class SilentStream : MemoryStream
    {
        private bool _sent;
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent) { _sent = true; buffer.Span[0] = 1; return 1; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    private sealed class FullDisk : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
            throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
    }

    [Fact]
    public async Task A_video_player_download_that_goes_silent_ends_with_a_reason()
    {
        var installer = new VideoPlayerInstaller(new HttpClient(new Http(() => new StreamContent(new SilentStream()))), new Unpacker(true), _mpv, ListSink.Logger(_log), Release)
            { StallLimit = TimeSpan.FromMilliseconds(50) };
        var r = await installer.InstallAsync(false, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(VideoPlayerInstallOutcome.Failed, r.Outcome);
        Assert.Contains("internet connection", r.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_mpv));
    }

    [Fact]
    public async Task A_full_disk_during_the_download_is_not_called_an_internet_problem()
    {
        var installer = new VideoPlayerInstaller(new HttpClient(new Http(() => new ByteArrayContent(new byte[10]))), new Unpacker(true), _mpv, ListSink.Logger(_log), Release)
            { CreateFile = _ => new FullDisk() };
        var r = await installer.InstallAsync(false, null, CancellationToken.None);
        Assert.Equal(VideoPlayerInstaller.DiskFullText, r.Message);
    }

    [Fact]
    public async Task A_Windows_that_cannot_unpack_it_is_told_so_before_anything_is_downloaded()
    {
        var http = new Http(() => new ByteArrayContent([]));
        var r = await new VideoPlayerInstaller(new HttpClient(http), new Unpacker(false), _mpv, ListSink.Logger(_log), Release).InstallAsync(false, null, CancellationToken.None);
        Assert.Equal(VideoPlayerInstaller.CannotUnpackText, r.Message);
        Assert.Equal(0, http.Asked);
    }

    [Theory]
    [InlineData("bsdtar 3.5.2 - libarchive 3.5.2 zlib/1.2.5.f-ipp", false)]
    [InlineData("bsdtar 3.8.9 - libarchive 3.8.9 zlib/1.2.13.1-motley liblzma/5.8.3 bz2lib/1.0.8 libzstd/1.5.7 cng/2.0 libb2/bundled", true)]
    public void Windows_tar_reads_this_7z_only_with_liblzma(string version, bool can) => Assert.Equal(can, TarArchiveExtractor.Reads7z(version));

    // ---- the TV home screen link ----

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static bool Answers(int port)
    {
        try { using var c = new TcpClient(); c.Connect(IPAddress.Loopback, port); return true; }
        catch (SocketException) { return false; }
    }

    [Fact]
    public void The_link_follows_its_switch_and_its_port_while_the_agent_runs()
    {
        int first = FreePort(), second = FreePort();
        using var link = new SwitchedServer(p => new RemoteHttpServer(RemoteHttpServer.LoopbackPrefix(p), _ => throw new InvalidOperationException(), ListSink.Logger(_log), "link"),
            ListSink.Logger(_log), "link", "OndolLink", "maru-agent ondol allow");
        Assert.False(link.Apply(false, first));
        Assert.False(Answers(first));
        Assert.True(link.Apply(true, first));
        Assert.True(Answers(first));
        Assert.False(link.Apply(true, first)); // nothing new to tell the TV
        Assert.True(link.Apply(true, second));
        Assert.True(Answers(second));
        Assert.False(Answers(first));

        var taken = new HttpListener();
        int busy = FreePort();
        taken.Prefixes.Add(RemoteHttpServer.LoopbackPrefix(busy));
        taken.Start();
        Assert.False(link.Apply(true, busy)); // another program's: the old port goes on answering
        taken.Close();
        Assert.Equal(second, link.Port);
        Assert.True(Answers(second));

        Assert.False(link.Apply(false, second));
        Assert.False(Answers(second));
        Assert.Null(link.Port);
    }

    // ---- Settings after another page saved ----

    [Fact]
    public void Settings_shows_what_Set_up_again_saved_once_it_is_back() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var store = new MemorySettingsStore();
        var page = (SettingsPage)ui.Show(new SettingsPage(new SettingsContext { Store = store }));
        page.ShowGroup(SettingGroup.PictureAndTv);
        Headless.Settle();
        string Shown() => string.Join("|", ((Control)page.RowFor(nameof(CouchSettings.TvHdmiPort))!).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        string before = Shown();
        ui.Frame.Pages.Push(new Border());
        Headless.Settle();
        store.Save(SettingsCatalog.With(store.Load(), nameof(CouchSettings.TvHdmiPort), 2));
        ui.Frame.Pages.Back();
        Headless.Settle();
        Assert.Equal(2, page.ViewModel.Settings.TvHdmiPort);
        Assert.NotEqual(before, Shown());
        Assert.Equal(page.ViewModel.GroupSummary(SettingGroup.PictureAndTv), page.GroupRow(SettingGroup.PictureAndTv).Value);
    });

    // ---- Watch when the scan fails ----

    [Fact]
    public void A_scan_that_failed_says_so_and_offers_to_try_again()
    {
        using var w = new MediaWorld();
        var home = new MediaHomeViewModel(w.Library, Couch.Media.Playback.PlaybackRules.Default);
        home.Load(hasFolders: true, scanning: false, failed: true);
        Assert.Equal(MediaHomeState.Failed, home.State);
        Assert.Equal(EmptyAction.TryAgain, home.Empty!.Action);
        Assert.DoesNotContain("No films", home.Empty.Title);
    }

    [Fact]
    public async Task A_look_again_that_works_after_a_failed_scan_tells_the_page_even_with_nothing_new()
    {
        bool fail = true;
        var scan = new BackgroundMediaScan([@"D:\movies"], (_, _) => fail ? throw new IOException("full") : Task.FromResult(new MediaScanOutcome(false, 0, 0)), a => a(), ListSink.Logger(_log));
        int told = 0;
        scan.Finished += () => told++;
        scan.Start();
        await scan.Completion;
        Assert.Equal(ScanStatus.Failed, scan.Status);
        fail = false;
        await scan.RescanAsync();
        Assert.Equal(ScanStatus.Done, scan.Status);
        Assert.Equal(2, told);
    }

    // ---- the smaller ones ----

    [Fact]
    public void A_group_counts_only_the_changes_it_shows()
    {
        var vm = new SettingsViewModel(new MemorySettingsStore(new CouchSettings { SurroundVirtualDevice = "Another cable", SplashSoundVolume = 5 }));
        Assert.Equal("", vm.GroupSummary(SettingsCatalog.Get(nameof(CouchSettings.SurroundVirtualDevice)).Group));
        Assert.Equal("", vm.GroupSummary(SettingGroup.Look)); // the tone it set is gone
        Assert.DoesNotContain(vm.Items(SettingGroup.Look), i => i.Name == nameof(CouchSettings.SplashSoundVolume));
    }

    [Fact]
    public void A_list_changed_on_two_screens_keeps_both_changes()
    {
        var store = new MemorySettingsStore(TestPc.After(new CouchSettings { MediaFolders = [@"D:\A", @"D:\B"] }));
        var tv = new SettingsViewModel(store);
        var desk = new SettingsViewModel(store);
        desk.RemoveFromList(nameof(CouchSettings.MediaFolders), 0);
        Assert.Null(tv.EditList(nameof(CouchSettings.MediaFolders), l => [.. l, @"D:\C"]));
        Assert.Equal([@"D:\B", @"D:\C"], store.Current.MediaFolders);
    }

    [Fact]
    public void A_change_that_cannot_be_saved_is_said_over_the_page_on_top() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var store = new MemorySettingsStore();
        var said = new List<string>();
        var page = (SettingsPage)ui.Show(new SettingsPage(new SettingsContext { Store = store, Toast = (t, _) => said.Add(t) }));
        ui.Frame.Pages.Push(new Border());
        Headless.Settle();
        store.Fail = true;
        page.ViewModel.SetNumber(nameof(CouchSettings.TvHdmiPort), 2);
        Assert.StartsWith("Not saved", Assert.Single(said));
    });

    [Fact]
    public void The_first_folders_saved_after_the_start_are_not_asked_for_again()
    {
        using var w = new MediaWorld();
        var home = new MediaHomeViewModel(w.Library, Couch.Media.Playback.PlaybackRules.Default);
        home.Load(hasFolders: false, scanning: false, foldersWaiting: true);
        Assert.Equal("Your folders are saved", home.Empty!.Title);
    }

    [Fact]
    public async Task A_video_player_file_that_does_not_load_leads_to_the_install_and_is_replaced()
    {
        using var w = new MediaWorld();
        w.Add(@"Films\Alien (1979)\Alien (1979).mkv");
        var film = w.Library.Films().Single();
        var vm = new PlayerViewModel(PlayRequest.ForFilm(film, film.Files[0], null), w.Library, new FakePlayerFactory { Throws = new BadImageFormatException("not a valid Win32 application") },
            Couch.Media.Playback.PlaybackRules.Default, PlayerOptions.Default, () => w.Now, a => a(), w.Logger);
        try
        {
            vm.Start();
            vm.AttachSurface(1);
            Assert.Equal(Couch.Core.Support.CouchErrorKind.LibMpvMissing, vm.Problem!.Kind);
            var installer = new Asked();
            await new Couch.Shell.Pages.Errors.VideoPlayerInstallViewModel(installer, w.Logger).InstallAsync();
            Assert.True(installer.Replace);
            Assert.False(PlayerAvailability.FoundBroken); // put right
        }
        finally { PlayerAvailability.FoundBroken = false; }
    }

    private sealed class Asked : IVideoPlayerInstaller
    {
        public bool? Replace;
        public Task<VideoPlayerInstallResult> InstallAsync(bool replaceExisting, IProgress<VideoPlayerInstallProgress>? progress, CancellationToken ct)
        {
            Replace = replaceExisting;
            return Task.FromResult(new VideoPlayerInstallResult(VideoPlayerInstallOutcome.Installed, "The video player is installed."));
        }
    }

    private sealed class Throws(Exception ex) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromException<HttpResponseMessage>(ex);
    }

    [Fact]
    public async Task The_adb_download_says_in_plain_words_that_Google_was_not_reached()
    {
        foreach (var ex in new Exception[] { new HttpRequestException("No such host is known. (dl.google.com:443)"), new TaskCanceledException("timed out") })
        {
            var r = await new Couch.Platform.Windows.Tools.WindowsAdbDownloader(_mpv, ListSink.Logger(_log), new Throws(ex)).DownloadAsync(_ => { }, CancellationToken.None);
            Assert.Contains("could not be reached", r.Message);
            Assert.DoesNotContain("host", r.Message);
            Assert.Contains(_log, l => l.Contains(ex.Message)); // the log keeps Windows' words
        }
    }

    // ---- the last raw error texts ----

    [Fact]
    public void Why_something_failed_is_said_without_windows_own_text()
    {
        var raw = new IOException(@"The process cannot access the file 'C:\x\y.zip' because it is being used by another process.", unchecked((int)0x80070020));
        Assert.StartsWith("Another program is using", Couch.Core.Support.PlainWords.Why(raw));
        Assert.StartsWith("The drive is full", Couch.Core.Support.PlainWords.Why(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))));
        Assert.Contains("internet connection", Couch.Core.Support.PlainWords.Why(new HttpRequestException("No such host is known.")));
        Assert.DoesNotContain("0x", Couch.Core.Support.PlainWords.Why(new InvalidOperationException("0x8000FFFF")));
    }

    [Fact]
    public async Task An_update_that_throws_says_so_in_words()
    {
        var model = new UpdatesModel(_ => throw new HttpRequestException("No such host is known. (github.com:443)"));
        await model.Check();
        Assert.DoesNotContain("github", model.Last!.Message);
        Assert.Contains("internet connection", model.Last.Message);
    }
}
