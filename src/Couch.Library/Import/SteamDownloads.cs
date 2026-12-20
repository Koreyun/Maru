using System.Globalization;

namespace Couch.Library.Import;

/// <summary>What Steam is doing with one app, read from its appmanifest.</summary>
public enum SteamAppActivity
{
    /// <summary>Installed and up to date: nothing to show.</summary>
    Installed,
    /// <summary>Not installed yet, and its download has started (it may be running or waiting its turn).</summary>
    Downloading,
    /// <summary>Not installed yet, in Steam's queue: nothing downloaded so far.</summary>
    Queued,
    /// <summary>Its download is paused.</summary>
    Paused,
    /// <summary>Installed, and an update is being downloaded.</summary>
    Updating,
    /// <summary>Installed, and an update is waiting (the small badge on its tile).</summary>
    UpdatePending,
}

/// <summary>One app's state from appmanifest_&lt;id&gt;.acf: the flags and the bytes Steam writes as it goes.</summary>
public sealed record SteamAppStatus(string AppId, string Name, long Flags, long BytesDownloaded, long BytesToDownload, long BytesStaged, long BytesToStage)
{
    public SteamAppActivity Activity => SteamAppState.ActivityOf(Flags, BytesDownloaded);

    /// <summary>Downloaded so far, 0 to 1, or null when Steam has not said how much there is.</summary>
    public double? Progress => BytesToDownload > 0 ? Math.Clamp((double)BytesDownloaded / BytesToDownload, 0, 1)
        : BytesToStage > 0 ? Math.Clamp((double)BytesStaged / BytesToStage, 0, 1) : null;

    /// <summary>Shown in the Downloads row (everything but installed and a waiting update).</summary>
    public bool InDownloads => Activity is SteamAppActivity.Downloading or SteamAppActivity.Queued or SteamAppActivity.Paused or SteamAppActivity.Updating;
}

/// <summary>
/// Reads Steam's own appmanifest_*.acf files for what is downloading, queued or waiting to update,
/// the same files the library is read from and LibraryAutoRefresh already watches. Steam rewrites a
/// manifest as a download goes (StateFlags, BytesDownloaded, BytesToDownload, BytesStaged,
/// BytesToStage), so reading them again shows the progress. Read only.
/// </summary>
/// <remarks>
/// StateFlags bits (Steam's EAppState, as SteamKit and SteamDB list them): 2 update required,
/// 4 fully installed, 256 update running, 512 update paused, 1024 update started, 524288
/// preallocating, 1048576 downloading, 2097152 staging, 4194304 committing. On disk a first
/// install in progress reads 1026 (2 + 1024), an update in progress 1030 (2 + 4 + 1024), an update
/// waiting 6 (2 + 4).
/// </remarks>
public static class SteamAppState
{
    public const long UpdateRequired = 2, FullyInstalled = 4, UpdateRunning = 256, UpdatePaused = 512, UpdateStarted = 1024,
        Preallocating = 524288, Downloading = 1048576, Staging = 2097152, Committing = 4194304;

    private const long Working = UpdateRunning | UpdateStarted | Preallocating | Downloading | Staging | Committing;

    public static SteamAppActivity ActivityOf(long flags, long bytesDownloaded = 0)
    {
        bool installed = (flags & FullyInstalled) != 0;
        if ((flags & UpdatePaused) != 0) return SteamAppActivity.Paused;
        if (!installed)
        {
            if ((flags & Working) != 0) return SteamAppActivity.Downloading;
            if ((flags & UpdateRequired) != 0) return bytesDownloaded > 0 ? SteamAppActivity.Downloading : SteamAppActivity.Queued;
            return SteamAppActivity.Queued;
        }
        if ((flags & Working) != 0) return SteamAppActivity.Updating;
        if ((flags & UpdateRequired) != 0) return SteamAppActivity.UpdatePending;
        return SteamAppActivity.Installed;
    }

    /// <summary>One manifest, or null (with why) when it is not one Maru can read.</summary>
    public static SteamAppStatus? Parse(string text, out string? problem)
    {
        problem = null;
        var doc = KeyValues.Parse(text);
        var app = doc.Root["AppState"];
        if (app is null) { problem = "no AppState block" + (doc.Error is null ? "" : ": " + doc.Error); return null; }
        string? id = app.Get("appid");
        if (string.IsNullOrWhiteSpace(id) || !id.All(char.IsAsciiDigit)) { problem = "missing appid"; return null; }
        string? name = app.Get("name");
        return new SteamAppStatus(id, string.IsNullOrWhiteSpace(name) ? "Steam app " + id : name.Trim(),
            app.GetLong("StateFlags") ?? 0, app.GetLong("BytesDownloaded") ?? 0, app.GetLong("BytesToDownload") ?? 0,
            app.GetLong("BytesStaged") ?? 0, app.GetLong("BytesToStage") ?? 0);
    }

    /// <summary>"3.1 of 7.4 GB": how far a download is, in the unit that reads best.</summary>
    public static string Amount(long done, long total)
    {
        if (total <= 0) return "";
        double gb = 1024d * 1024 * 1024;
        bool big = total >= gb;
        double div = big ? gb : 1024d * 1024;
        string unit = big ? "GB" : "MB";
        string f = big ? "0.0" : "0";
        return $"{(done / div).ToString(f, CultureInfo.InvariantCulture)} of {(total / div).ToString(f, CultureInfo.InvariantCulture)} {unit}";
    }
}

/// <summary>What Steam is doing now across every library: the downloads and the waiting updates, and every app id it has installed.</summary>
public sealed record SteamActivitySnapshot(IReadOnlyList<SteamAppStatus> Downloads, IReadOnlySet<string> UpdatesPending, IReadOnlySet<string> Installed, IReadOnlySet<string> Known)
{
    public static readonly SteamActivitySnapshot Empty = new([], new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    /// <summary>Something is downloading or updating, so it is worth reading the manifests again soon.</summary>
    public bool Busy => Downloads.Any(d => d.Activity is SteamAppActivity.Downloading or SteamAppActivity.Updating);
}

/// <summary>Reads every Steam library's manifests into a <see cref="SteamActivitySnapshot"/>. Read only; never throws for a bad file.</summary>
public sealed class SteamActivityReader(ILibraryFiles files, IRegistryReader registry, SteamImportOptions? options = null)
{
    private readonly SteamImportOptions _options = options ?? new SteamImportOptions();

    public SteamActivitySnapshot Read(List<string>? problems = null)
    {
        var importer = new SteamImporter(files, registry, _options);
        if (importer.FindSteam() is not { } steam) return SteamActivitySnapshot.Empty;
        var ignored = new HashSet<string>(_options.IgnoredAppIds, StringComparer.Ordinal);
        var downloads = new Dictionary<string, SteamAppStatus>(StringComparer.Ordinal);
        var updates = new HashSet<string>(StringComparer.Ordinal);
        var installed = new HashSet<string>(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var library in importer.Libraries(steam))
        {
            foreach (var file in files.Files(PathText.Join(library, "steamapps"), "appmanifest_*.acf"))
            {
                SteamAppStatus? status;
                try { status = SteamAppState.Parse(files.ReadAllText(file), out string? problem); if (problem is not null) problems?.Add($"steam: {Path.GetFileName(file)}: {problem}"); }
                catch (Exception ex) { problems?.Add($"steam: could not read {file}: {ex.Message}"); continue; }
                if (status is null || ignored.Contains(status.AppId)) continue;
                known.Add(status.AppId);
                if ((status.Flags & SteamAppState.FullyInstalled) != 0) installed.Add(status.AppId);
                if (status.Activity == SteamAppActivity.UpdatePending) updates.Add(status.AppId);
                if (status.InDownloads) downloads[status.AppId] = status;
            }
        }
        return new SteamActivitySnapshot([.. downloads.Values.OrderBy(d => d.Activity == SteamAppActivity.Downloading || d.Activity == SteamAppActivity.Updating ? 0 : 1).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)],
            updates, installed, known);
    }
}
