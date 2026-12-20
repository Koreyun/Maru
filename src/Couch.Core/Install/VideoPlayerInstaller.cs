using System.Globalization;
using System.Security.Cryptography;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Install;

/// <summary>
/// The libmpv build Maru installs: one pinned release of shinchiro's mpv-winbuild-cmake (the
/// Windows builds linked from mpv.io's installation page), its archive's address, size and
/// SHA-256 as GitHub lists them, and the one file Maru takes from it. A newer build is a code
/// change: the address and hash are never read from the network.
/// </summary>
public sealed record VideoPlayerRelease(string Build, Uri Url, string Sha256, long Size, string FileName)
{
    /// <summary>mpv-dev-x86_64 20261111 (mpv git bcde6b93cc), checked against GitHub's own digest on 2026-11-15.</summary>
    public static readonly VideoPlayerRelease Pinned = new(
        "20261111",
        new Uri("https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-20261111-git-bcde6b93cc.7z"),
        "273c079b11ea5575822f972756f4c9a71149a5c10130353abeb8586738938452",
        31_776_374,
        "libmpv-2.dll");

    /// <summary>Where the release and its source are described (for the notice written beside the DLL).</summary>
    public Uri ReleasePage => new($"https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/{Build}");
}

/// <summary>Reads an archive. Windows' own tar.exe (libarchive, which reads 7z) in Platform.Windows; a fake in tests.</summary>
public interface IArchiveExtractor
{
    /// <summary>The paths of the archive's entries, as the archive writes them ("libmpv-2.dll", "include/mpv/client.h").</summary>
    IReadOnlyList<string> List(string archive, CancellationToken ct);

    /// <summary>Unpacks one entry (and only it) into <paramref name="folder"/>, under its path in the archive.</summary>
    void Extract(string archive, string entry, string folder, CancellationToken ct);

    /// <summary>False when this PC cannot unpack a .7z at all (asked before anything is downloaded).</summary>
    bool CanRead7z => true;
}

public enum VideoPlayerInstallStep { Downloading, Checking, Unpacking }

/// <summary>How far the install is. <see cref="Fraction"/> is for the progress bar (null until the size is known).</summary>
public readonly record struct VideoPlayerInstallProgress(VideoPlayerInstallStep Step, long Received, long? Total)
{
    public double? Fraction => Step == VideoPlayerInstallStep.Downloading
        ? Total is > 0 ? Math.Clamp((double)Received / Total.Value, 0, 1) : null
        : 1;
}

public enum VideoPlayerInstallOutcome
{
    Installed,
    /// <summary>The pinned build is already there.</summary>
    AlreadyInstalled,
    /// <summary>A newer build, or one put there by hand, is there and was not replaced (not asked to).</summary>
    KeptExisting,
    Failed,
    Cancelled,
}

/// <summary>What happened, in the words the install page shows; <see cref="Detail"/> is for the log.</summary>
public sealed record VideoPlayerInstallResult(VideoPlayerInstallOutcome Outcome, string Message, string? Detail = null)
{
    public bool Playable => Outcome is VideoPlayerInstallOutcome.Installed or VideoPlayerInstallOutcome.AlreadyInstalled or VideoPlayerInstallOutcome.KeptExisting;
}

/// <summary>The Shell's view of the installer, so its page can be tested with a fake.</summary>
public interface IVideoPlayerInstaller
{
    Task<VideoPlayerInstallResult> InstallAsync(bool replaceExisting, IProgress<VideoPlayerInstallProgress>? progress, CancellationToken ct);
}

/// <summary>
/// Installs the video player when the person asks (the "Install video player" action; never on
/// its own): downloads <see cref="VideoPlayerRelease.Pinned"/>, refuses it unless its SHA-256
/// is the pinned one, and takes only libmpv-2.dll out of it into %LOCALAPPDATA%\Maru\mpv,
/// next to a small note saying which build it is (<see cref="NoteName"/>). Everything else in
/// the archive (headers, import libraries) is never unpacked. A libmpv-2.dll that is already
/// there is replaced only when asked (<c>replaceExisting</c>), unless the note says it is the
/// same build or an older one Maru put there. Work happens in a folder beside it, removed after.
/// Every step logs the state before, what was done and the state after.
/// </summary>
public sealed class VideoPlayerInstaller(HttpClient http, IArchiveExtractor extractor, string mpvFolder, ILogger log, VideoPlayerRelease? release = null)
    : IVideoPlayerInstaller
{
    /// <summary>The note beside the DLL: "build=20261111" and where it came from.</summary>
    public const string NoteName = "libmpv-2.maru.txt";

    /// <summary>A download larger than the pinned size by this much is stopped (the hash would fail anyway).</summary>
    private const long SizeSlack = 1024 * 1024;

    /// <summary>How long the download may send nothing before it is given up (a connection lost without a word).</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Where the download is written (tests: a disk with no room).</summary>
    public Func<string, Stream> CreateFile { get; init; } = File.Create;

    /// <summary>Windows 10 and older Windows 11 have a tar without LZMA: every download ended in "could not be installed".</summary>
    public const string CannotUnpackText = "This version of Windows cannot unpack the video player. Install Windows' updates, or unpack it by hand with 7-Zip.";

    public const string DiskFullText = "There is not enough room on the disk for the video player. Make some room, then try again.";

    /// <summary>ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL.</summary>
    private static bool DiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 0x70 or 0x27;

    private readonly VideoPlayerRelease _release = release ?? VideoPlayerRelease.Pinned;

    public string DllPath => Path.Combine(mpvFolder, _release.FileName);

    /// <summary>The build the note beside the DLL names, or null (no note: the DLL was put there by hand, or there is none).</summary>
    public static string? InstalledBuild(string mpvFolder)
    {
        string note = Path.Combine(mpvFolder, NoteName);
        if (!File.Exists(note)) return null;
        try
        {
            foreach (var line in File.ReadLines(note))
                if (line.StartsWith("build=", StringComparison.Ordinal)) return line["build=".Length..].Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // held by another program: unknown
        return null;
    }

    public async Task<VideoPlayerInstallResult> InstallAsync(bool replaceExisting, IProgress<VideoPlayerInstallProgress>? progress, CancellationToken ct)
    {
        string? existingBuild = File.Exists(DllPath) ? InstalledBuild(mpvFolder) ?? "unknown" : null;
        log.Line($"video player install: before: {(existingBuild is null ? "no libmpv-2.dll" : $"libmpv-2.dll present (build {existingBuild})")} in {mpvFolder}; " +
                 $"installing build {_release.Build}{(replaceExisting ? ", replacing what is there" : "")}");

        if (existingBuild is not null && !replaceExisting)
        {
            int order = string.CompareOrdinal(existingBuild, _release.Build);
            if (existingBuild == _release.Build)
                return Done(new(VideoPlayerInstallOutcome.AlreadyInstalled, "The video player is already installed."));
            if (existingBuild == "unknown" || order > 0)
                return Done(new(VideoPlayerInstallOutcome.KeptExisting, "A video player is already in place, so it was kept.",
                    $"existing build {existingBuild} not replaced (not asked to)"));
            // An older build Maru installed itself: replaced without asking, that is what the note is for.
        }

        if (!extractor.CanRead7z)
            return Done(new(VideoPlayerInstallOutcome.Failed, CannotUnpackText, "Windows' tar.exe has no LZMA; nothing was downloaded"));

        string work = Path.Combine(mpvFolder, ".install-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            string archive = Path.Combine(work, "mpv-dev.7z");

            // ---- download, hashing as it arrives ----
            string hash;
            try
            {
                hash = await DownloadAsync(archive, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (DiskFull(ex)) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidDataException)
            {
                return Done(new(VideoPlayerInstallOutcome.Failed, "The video player could not be downloaded. Check the PC's internet connection and try again.", ex.Message));
            }

            progress?.Report(new(VideoPlayerInstallStep.Checking, _release.Size, _release.Size));
            if (!string.Equals(hash, _release.Sha256, StringComparison.OrdinalIgnoreCase))
                return Done(new(VideoPlayerInstallOutcome.Failed, "The download was not the expected file, so it was not used. Try again later.",
                    $"SHA-256 {hash}, expected {_release.Sha256}"));

            // ---- take out the one file ----
            progress?.Report(new(VideoPlayerInstallStep.Unpacking, _release.Size, _release.Size));
            var entries = extractor.List(archive, ct);
            string? entry = entries
                .Where(e => string.Equals(Path.GetFileName(e.Replace('\\', '/').TrimEnd('/')), _release.FileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Count(c => c is '/' or '\\'))
                .FirstOrDefault();
            if (entry is null)
                return Done(new(VideoPlayerInstallOutcome.Failed, "The download did not hold the video player. Try again later.",
                    $"{_release.FileName} not among {entries.Count} entries"));

            string unpacked = Path.Combine(work, "unpacked");
            Directory.CreateDirectory(unpacked);
            extractor.Extract(archive, entry, unpacked, ct);
            string root = Path.GetFullPath(unpacked) + Path.DirectorySeparatorChar;
            string file = Path.GetFullPath(Path.Combine(unpacked, entry.Replace('/', Path.DirectorySeparatorChar)));
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                return Done(new(VideoPlayerInstallOutcome.Failed, "The video player could not be unpacked. Try again later.", $"{entry} did not come out as a file"));

            // ---- into place ----
            try
            {
                File.Move(file, DllPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Done(new(VideoPlayerInstallOutcome.Failed, "The video player is in use. Stop any film that is playing, then try again.", ex.Message));
            }
            File.WriteAllLines(Path.Combine(mpvFolder, NoteName),
            [
                $"build={_release.Build}",
                $"archive={_release.Url}",
                $"archive-sha256={_release.Sha256}",
                $"source={_release.ReleasePage}",
                $"installed-utc={DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)}",
                "mpv and the libraries in it are free software under the GNU GPL; see the source above.",
            ]);
            long size = new FileInfo(DllPath).Length;
            return Done(new(VideoPlayerInstallOutcome.Installed, "The video player is installed.", $"{DllPath}, {size:N0} bytes, build {_release.Build}"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Done(new(VideoPlayerInstallOutcome.Cancelled, "The install was stopped. Nothing was changed."));
        }
        catch (Exception ex) when (DiskFull(ex))
        {
            return Done(new(VideoPlayerInstallOutcome.Failed, DiskFullText, ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Done(new(VideoPlayerInstallOutcome.Failed, "The video player could not be installed. Try again, or send the logs.", ex.Message));
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"video player install: could not remove {work}: {ex.Message}"); }
        }
    }

    private async Task<string> DownloadAsync(string archive, IProgress<VideoPlayerInstallProgress>? progress, CancellationToken ct)
    {
        log.Line($"video player install: downloading {_release.Url}");
        using var response = await http.GetAsync(_release.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength ?? _release.Size;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var to = CreateFile(archive);
        var buffer = new byte[81920];
        long received = 0;
        var lastReport = DateTime.MinValue;
        int read;
        while ((read = await ReadSome(from, buffer, ct).ConfigureAwait(false)) > 0)
        {
            received += read;
            if (received > _release.Size + SizeSlack) throw new InvalidDataException($"the download is larger than {_release.Size:N0} bytes");
            hasher.AppendData(buffer, 0, read);
            await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            if (now - lastReport > TimeSpan.FromMilliseconds(100)) { lastReport = now; progress?.Report(new(VideoPlayerInstallStep.Downloading, received, total)); }
        }
        progress?.Report(new(VideoPlayerInstallStep.Downloading, received, total));
        string hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        log.Line($"video player install: downloaded {received:N0} bytes, SHA-256 {hash}");
        return hash;
    }

    /// <summary>HttpClient's own limit ends with the headers; after them a lost connection waited for ever.</summary>
    private async Task<int> ReadSome(Stream from, byte[] buffer, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallLimit);
        try { return await from.ReadAsync(buffer, stall.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"the download sent nothing for {StallLimit.TotalSeconds:0} s");
        }
    }

    private VideoPlayerInstallResult Done(VideoPlayerInstallResult r)
    {
        string after = File.Exists(DllPath) ? $"libmpv-2.dll present (build {InstalledBuild(mpvFolder) ?? "unknown"})" : "no libmpv-2.dll";
        string line = $"video player install: {r.Outcome}: {r.Message}{(r.Detail is null ? "" : $" ({r.Detail})")}; after: {after}";
        if (r.Outcome == VideoPlayerInstallOutcome.Failed) log.Warn(line); else log.Line(line);
        return r;
    }
}
