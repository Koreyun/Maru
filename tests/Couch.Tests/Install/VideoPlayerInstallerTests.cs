using System.Net;
using System.Security.Cryptography;
using Couch.Core.Install;
using Couch.Platform.Windows.Install;
using Couch.Tests.Fakes;

namespace Couch.Tests.Install;

/// <summary>A test that needs Windows' own tar.exe (it makes and reads the small 7z archive); skipped without it.</summary>
public sealed class TarFactAttribute : FactAttribute
{
    public TarFactAttribute()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || !TarArchiveExtractor.IsAvailable) Skip = "tar.exe is not on this PC";
    }
}

/// <summary>
/// The video player's install, with a fake download (a small 7z made here with tar.exe that
/// holds a stand-in libmpv-2.dll beside headers, as the real mpv-dev archive does). Nothing is
/// downloaded and the real data folder is never touched.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
public sealed class VideoPlayerInstallerTests : IDisposable

{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-tests", "player-install-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _log = [];
    private readonly ServeBytes _http = new();
    private string Mpv => Path.Combine(_root, "Maru", "mpv");
    private string Dll => Path.Combine(Mpv, "libmpv-2.dll");

    public VideoPlayerInstallerTests() => Directory.CreateDirectory(Mpv);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private const string FakeDll = "a stand-in for libmpv-2.dll";

    /// <summary>A 7z like mpv-dev-x86_64: the DLL at the top, headers and an import file beside it.</summary>
    private (byte[] Bytes, string Sha256) Archive(string dllEntry = "libmpv-2.dll")
    {
        string src = Path.Combine(_root, "archive-src");
        Directory.CreateDirectory(Path.Combine(src, "include", "mpv"));
        string dll = Path.Combine(src, dllEntry.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        File.WriteAllText(dll, FakeDll);
        File.WriteAllText(Path.Combine(src, "include", "mpv", "client.h"), "/* header */");
        File.WriteAllText(Path.Combine(src, "mpv.def"), "EXPORTS");
        string archive = Path.Combine(_root, "test.7z");
        var psi = new System.Diagnostics.ProcessStartInfo(TarArchiveExtractor.TarPath) { WorkingDirectory = src, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "--format", "7zip", "-cf", archive, dllEntry.Split('/')[0], "include", "mpv.def" }) psi.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(psi)!) { p.WaitForExit(); Assert.Equal(0, p.ExitCode); }
        byte[] bytes = File.ReadAllBytes(archive);
        return (bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private VideoPlayerRelease Release(byte[] bytes, string sha, string build = "20261111") =>
        new(build, new Uri("https://example.test/mpv-dev-x86_64.7z"), sha, bytes.Length, "libmpv-2.dll");

    private VideoPlayerInstaller Installer(VideoPlayerRelease release, IArchiveExtractor? extractor = null) =>
        new(new HttpClient(_http), extractor ?? new TarArchiveExtractor(), Mpv, ListSink.Logger(_log), release);

    private static Task<VideoPlayerInstallResult> Run(VideoPlayerInstaller i, bool replace = false, List<VideoPlayerInstallProgress>? progress = null) =>
        i.InstallAsync(replace, progress is null ? null : new SyncProgress(progress), CancellationToken.None);

    [Fact]
    public void The_pinned_build_is_shinchiros_mpv_dev_x86_64_20261111_with_its_published_hash()
    {
        var r = VideoPlayerRelease.Pinned;
        Assert.Equal("20261111", r.Build);
        Assert.Equal("https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-20261111-git-bcde6b93cc.7z", r.Url.ToString());
        Assert.Equal("273c079b11ea5575822f972756f4c9a71149a5c10130353abeb8586738938452", r.Sha256);
        Assert.Equal(31_776_374, r.Size);
        Assert.Equal("libmpv-2.dll", r.FileName);
    }

    [TarFact]
    public async Task Installs_only_the_dll_and_notes_which_build_it_is()
    {
        var (bytes, sha) = Archive();
        _http.Body = bytes;
        var progress = new List<VideoPlayerInstallProgress>();

        var r = await Run(Installer(Release(bytes, sha)), progress: progress);

        Assert.Equal(VideoPlayerInstallOutcome.Installed, r.Outcome);
        Assert.True(r.Playable);
        Assert.Equal(FakeDll, File.ReadAllText(Dll));
        // Only the DLL and the note: no headers, no import file, no work folder left behind.
        Assert.Equal(["libmpv-2.dll", VideoPlayerInstaller.NoteName], Directory.EnumerateFileSystemEntries(Mpv).Select(Path.GetFileName).Order());
        Assert.Equal("20261111", VideoPlayerInstaller.InstalledBuild(Mpv));
        using (new FileStream(Path.Combine(Mpv, VideoPlayerInstaller.NoteName), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(VideoPlayerInstaller.InstalledBuild(Mpv)); // held by another program: unknown, no exception
        Assert.Single(_http.Requests);
        // Progress: downloading up to the whole size, then checking, then unpacking.
        Assert.Equal(bytes.Length, progress.Where(p => p.Step == VideoPlayerInstallStep.Downloading).Max(p => p.Received));
        Assert.Equal(VideoPlayerInstallStep.Unpacking, progress[^1].Step);
        Assert.Contains(_log, l => l.Contains("before: no libmpv-2.dll") && l.Contains("installing build 20261111"));
        Assert.Contains(_log, l => l.Contains("Installed") && l.Contains("after: libmpv-2.dll present (build 20261111)"));
    }

    [TarFact]
    public async Task A_download_with_the_wrong_hash_is_refused_and_leaves_nothing()
    {
        var (bytes, _) = Archive();
        _http.Body = bytes;
        var r = await Run(Installer(Release(bytes, new string('0', 64))));

        Assert.Equal(VideoPlayerInstallOutcome.Failed, r.Outcome);
        Assert.Equal("The download was not the expected file, so it was not used. Try again later.", r.Message);
        Assert.Contains("expected 0000", r.Detail);
        Assert.False(File.Exists(Dll));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Mpv));
    }

    [Fact]
    public async Task A_libmpv_put_there_by_hand_is_kept_unless_asked_and_nothing_is_downloaded()
    {
        File.WriteAllText(Dll, "the owner's own build");
        var r = await Run(Installer(Release([1, 2, 3], new string('a', 64)), new NeverExtract()));
        Assert.Equal(VideoPlayerInstallOutcome.KeptExisting, r.Outcome);
        Assert.True(r.Playable);
        Assert.Equal("the owner's own build", File.ReadAllText(Dll));
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task A_newer_build_is_kept_and_the_same_build_is_already_installed()
    {
        File.WriteAllText(Dll, "newer");
        File.WriteAllText(Path.Combine(Mpv, VideoPlayerInstaller.NoteName), "build=20270301\n");
        Assert.Equal(VideoPlayerInstallOutcome.KeptExisting, (await Run(Installer(Release([1], new string('a', 64)), new NeverExtract()))).Outcome);

        File.WriteAllText(Path.Combine(Mpv, VideoPlayerInstaller.NoteName), "build=20261111\n");
        var same = await Run(Installer(Release([1], new string('a', 64)), new NeverExtract()));
        Assert.Equal(VideoPlayerInstallOutcome.AlreadyInstalled, same.Outcome);
        Assert.Equal("newer", File.ReadAllText(Dll));
        Assert.Empty(_http.Requests);
    }

    [TarFact]
    public async Task An_older_build_maru_installed_is_replaced_and_any_build_is_replaced_when_asked()
    {
        var (bytes, sha) = Archive();
        _http.Body = bytes;
        File.WriteAllText(Dll, "older");
        File.WriteAllText(Path.Combine(Mpv, VideoPlayerInstaller.NoteName), "build=20250101\n");
        Assert.Equal(VideoPlayerInstallOutcome.Installed, (await Run(Installer(Release(bytes, sha)))).Outcome);
        Assert.Equal(FakeDll, File.ReadAllText(Dll));

        File.WriteAllText(Dll, "by hand");
        File.Delete(Path.Combine(Mpv, VideoPlayerInstaller.NoteName));
        Assert.Equal(VideoPlayerInstallOutcome.Installed, (await Run(Installer(Release(bytes, sha)), replace: true)).Outcome);
        Assert.Equal(FakeDll, File.ReadAllText(Dll));
    }

    [TarFact]
    public async Task The_dll_is_found_in_a_folder_of_the_archive_too()
    {
        var (bytes, sha) = Archive("mpv/libmpv-2.dll");
        _http.Body = bytes;
        Assert.Equal(VideoPlayerInstallOutcome.Installed, (await Run(Installer(Release(bytes, sha)))).Outcome);
        Assert.Equal(FakeDll, File.ReadAllText(Dll));
        Assert.False(Directory.Exists(Path.Combine(Mpv, "mpv")));
    }

    [Fact]
    public async Task An_archive_without_the_dll_fails_and_only_the_dll_is_ever_asked_for()
    {
        byte[] bytes = [7, 7, 7];
        _http.Body = bytes;
        var extractor = new ListedOnly(["include/mpv/client.h", "mpv.def"]);
        var r = await Run(Installer(Release(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes))), extractor));
        Assert.Equal(VideoPlayerInstallOutcome.Failed, r.Outcome);
        Assert.Empty(extractor.Extracted);

        var withDll = new ListedOnly(["include/mpv/client.h", "libmpv-2.dll", "mpv.def"]);
        await Run(Installer(Release(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes))), withDll));
        Assert.Equal(["libmpv-2.dll"], withDll.Extracted);
    }

    [Fact]
    public async Task No_internet_says_so_plainly()
    {
        _http.Status = HttpStatusCode.NotFound;
        var r = await Run(Installer(Release([1], new string('a', 64)), new NeverExtract()));
        Assert.Equal(VideoPlayerInstallOutcome.Failed, r.Outcome);
        Assert.Equal("The video player could not be downloaded. Check the PC's internet connection and try again.", r.Message);
        Assert.False(File.Exists(Dll));
    }

    [Fact]
    public async Task Stopping_changes_nothing()
    {
        _http.Body = new byte[200_000];
        using var cancel = new CancellationTokenSource();
        _http.OnSend = cancel.Cancel;
        var r = await Installer(Release(_http.Body, new string('a', 64)), new NeverExtract()).InstallAsync(false, null, cancel.Token);
        Assert.Equal(VideoPlayerInstallOutcome.Cancelled, r.Outcome);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Mpv));
    }

    // ---- fakes ----

    private sealed class ServeBytes : HttpMessageHandler
    {
        public byte[] Body { get; set; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Action? OnSend { get; set; }
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            OnSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(Body) });
        }
    }

    private sealed class NeverExtract : IArchiveExtractor
    {
        public IReadOnlyList<string> List(string archive, CancellationToken ct) => throw new InvalidOperationException("not expected");
        public void Extract(string archive, string entry, string folder, CancellationToken ct) => throw new InvalidOperationException("not expected");
    }

    private sealed class ListedOnly(IReadOnlyList<string> entries) : IArchiveExtractor
    {
        public List<string> Extracted { get; } = [];
        public IReadOnlyList<string> List(string archive, CancellationToken ct) => entries;
        public void Extract(string archive, string entry, string folder, CancellationToken ct)
        {
            Extracted.Add(entry);
            File.WriteAllText(Path.Combine(folder, entry), FakeDll);
        }
    }

    /// <summary>Reports on the calling thread (Progress&lt;T&gt; posts, which would race the asserts).</summary>
    private sealed class SyncProgress(List<VideoPlayerInstallProgress> list) : IProgress<VideoPlayerInstallProgress>
    {
        public void Report(VideoPlayerInstallProgress value) => list.Add(value);
    }
}
