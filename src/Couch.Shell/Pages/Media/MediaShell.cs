using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Playback;
using Couch.Media.Scanning;
using Serilog;

namespace Couch.Shell.Pages.Media;

public enum ScanStatus { NotStarted, NoFolders, Running, Done, Failed }

/// <summary>
/// The library scan on shell start: MediaScan.Run, then MediaMatcher (TMDB when a key is set,
/// otherwise names from the files and local artwork). Runs on the thread pool so the shell
/// stays responsive; <see cref="Finished"/> is raised on the UI thread through <c>post</c>.
/// With no media folders nothing runs and the media home says how to add them.
/// </summary>
public sealed class BackgroundMediaScan
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly IReadOnlyList<string> folders;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<MediaScanOutcome>> work;
    private readonly Action<Action> post;
    private readonly ILogger log;

    /// <param name="work">Does the scan; every scan counts as a change (the pages rebuild after it).</param>
    public BackgroundMediaScan(IReadOnlyList<string> folders, Func<IReadOnlyList<string>, CancellationToken, Task> work, Action<Action> post, ILogger log)
        : this(folders, async (f, ct) => { await work(f, ct).ConfigureAwait(false); return MediaScanOutcome.Unknown; }, post, log) { }

    /// <param name="work">Does the scan and says what changed (<see cref="Real"/>), so a look that found nothing new rebuilds nothing.</param>
    public BackgroundMediaScan(IReadOnlyList<string> folders, Func<IReadOnlyList<string>, CancellationToken, Task<MediaScanOutcome>> work, Action<Action> post, ILogger log)
    {
        this.folders = folders;
        this.work = work;
        this.post = post;
        this.log = log;
    }

    /// <summary>
    /// The settings were read and really name no folder: <see cref="Start"/> then runs the scan
    /// once with none, which clears the films of the last folder taken out. Never set when the
    /// settings could not be read: that would forget every watched mark.
    /// </summary>
    public bool ClearsWithoutFolders { get; init; }

    public ScanStatus Status { get; private set; } = ScanStatus.NotStarted;

    public bool HasFolders => folders.Any(f => !string.IsNullOrWhiteSpace(f));

    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>The media folders this scan looks through.</summary>
    public IReadOnlyList<string> Folders => folders;

    /// <summary>A look again (<see cref="RescanAsync"/>) is running; the pages keep showing the library meanwhile.</summary>
    public bool IsRescanning { get; private set; }

    /// <summary>The last look found the online details service (TMDB) unreachable; Home's quiet note says so.</summary>
    public bool DetailsUnreachable { get; set; }

    /// <summary>On the UI thread, when a scan has finished (also after a failure: the library is as it was).</summary>
    public event Action? Finished;

    /// <summary>On the UI thread, when a look again (<see cref="RescanAsync"/>) added or removed films or episodes (the quiet toast).</summary>
    public event Action<MediaScanOutcome>? UpdatedInBackground;

    /// <summary>
    /// Looks through the folders again for the library keeping itself up to date
    /// (LibraryAutoRefresh): the status stays as it is (no "Scanning" placeholders), and
    /// <see cref="Finished"/> is raised only when something changed, so a look at an unchanged
    /// library rebuilds no page. Joins the first scan when it is still running.
    /// </summary>
    public Task RescanAsync()
    {
        if (Status == ScanStatus.Running || IsRescanning) return Completion;
        if (Status is ScanStatus.NotStarted or ScanStatus.NoFolders) { Start(); return Completion; }
        IsRescanning = true;
        var ct = _cancel.Token;
        Completion = Task.Run(async () =>
        {
            MediaScanOutcome outcome = MediaScanOutcome.Unknown;
            bool failed = false;
            try { outcome = await work(folders, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { log.Line("media: look again cancelled"); return; }
            catch (Exception ex)
            {
                failed = true;
                log.Warn($"media: look again failed: {ex.GetType().Name}: {ex.Message}; the library is as it was");
            }
            post(() =>
            {
                IsRescanning = false;
                if (failed) return;
                bool recovered = Status == ScanStatus.Failed; // the page says it could not be read: it is told, changed or not
                if (!outcome.Changed && !recovered)
                {
                    log.Debug("{Line:l}", "media: looked again: nothing changed; the screens are left as they are");
                    return;
                }
                log.Line($"media: looked again: {outcome}");
                Status = ScanStatus.Done;
                LastOutcome = outcome;
                Finished?.Invoke();
                if (outcome.Added > 0 || outcome.Removed > 0) UpdatedInBackground?.Invoke(outcome);
            });
        }, CancellationToken.None);
        return Completion;
    }

    /// <summary>Takes the films of folders no longer set out of the library, in the background.</summary>
    private void Clear()
    {
        var ct = _cancel.Token;
        Completion = Task.Run(async () =>
        {
            MediaScanOutcome outcome;
            try { outcome = await work([], ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.Warn($"media: the library could not be cleared: {ex.GetType().Name}: {ex.Message}");
                return;
            }
            if (outcome.Changed) post(() => { LastOutcome = outcome; Finished?.Invoke(); });
        }, CancellationToken.None);
    }

    /// <summary>Starts the scan and returns at once.</summary>
    public void Start()
    {
        if (Status == ScanStatus.Running) return;
        if (!HasFolders)
        {
            Status = ScanStatus.NoFolders;
            log.Line("media: no media folders set; nothing to scan (add them in Settings)");
            if (ClearsWithoutFolders) Clear();
            return;
        }
        Status = ScanStatus.Running;
        log.Line($"media: background scan of {folders.Count} folder(s) started");
        var ct = _cancel.Token;
        Completion = Task.Run(async () =>
        {
            ScanStatus result;
            MediaScanOutcome outcome = MediaScanOutcome.Unknown;
            try
            {
                outcome = await work(folders, ct).ConfigureAwait(false);
                result = ScanStatus.Done;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                log.Line("media: background scan cancelled");
                return;
            }
            catch (Exception ex)
            {
                log.Warn($"media: background scan failed: {ex.GetType().Name}: {ex.Message}");
                result = ScanStatus.Failed;
            }
            post(() =>
            {
                Status = result;
                LastOutcome = outcome;
                Finished?.Invoke();
            });
        }, CancellationToken.None);
    }

    /// <summary>What the last scan that raised <see cref="Finished"/> changed (Unknown after a failure or a scan that does not say).</summary>
    public MediaScanOutcome LastOutcome { get; private set; } = MediaScanOutcome.Unknown;

    public void Cancel() => _cancel.Cancel();

    /// <summary>The real work: index the folders into the database, then match details and artwork.</summary>
    /// <param name="ratingCountry">The RatingCountry setting (read when the scan runs); null or empty = Tmdb:Region, else Canada.</param>
    /// <param name="unreachable">Told after matching whether the details service could not be reached.</param>
    /// <param name="shares">
    /// Network shares, read when the scan runs: how long they may take
    /// (ShareLimits), and what connects the ones with a saved credential first (ShareConnector);
    /// null: the defaults, and nothing is connected.
    /// </param>
    public static Func<IReadOnlyList<string>, CancellationToken, Task<MediaScanOutcome>> Real(string databasePath, ILogger log, Func<string?>? ratingCountry = null, Action<bool>? unreachable = null,
        Func<(Couch.Media.Scanning.ShareLimits Limits, Couch.Core.Shares.ShareConnector? Connector)>? shares = null) => async (folders, ct) =>
    {
        var share = shares?.Invoke();
        if (share?.Connector is { } connector)
        {
            var missing = connector.Prepare(folders);
            if (missing.Count > 0) log.Line($"media: not connected before the scan: {string.Join("; ", missing)}");
        }
        ct.ThrowIfCancellationRequested();
        var indexed = MediaScan.Run(folders, databasePath, log, share?.Limits);
        ct.ThrowIfCancellationRequested();
        var tmdb = TmdbOptions.Resolve(Settings.ApiKeyAccess.Store(), TmdbOptions.UserSecrets());
        if (ratingCountry?.Invoke() is { Length: 2 } country) tmdb = tmdb with { Region = country };
        log.Line($"media: TMDB key: {tmdb.KeySource}; ratings for {tmdb.CertificationCountry} (else US)");
        using var http = tmdb.HasKey ? new HttpClient() : null;
        IMetadataClient client = http is not null ? new TmdbClient(http, tmdb, log) : new OfflineMetadataClient();
        using var db = MediaDatabase.Open(databasePath, log);
        var matched = await new MediaMatcher(db, client, new PhysicalMediaFileSystem(), log) { CertificationCountry = tmdb.CertificationCountry }
            .MatchAsync(ct).ConfigureAwait(false);
        unreachable?.Invoke(matched.WentOffline);
        // The scores already known go in now. Others are fetched after the scan, so a slow line
        // never holds the library back; ImdbScores.Changed says when they have come.
        var scores = ImdbScores.Shared;
        var ids = db.ImdbIds();
        int scored = db.SetImdbRatings(scores.Known(ids));
        _ = scores.FetchAsync(ids, ct);
        var outcome = MediaScanOutcome.From(indexed, matched);
        return scored > 0 ? outcome with { Changed = true } : outcome;
    };
}

/// <summary>What one media scan changed: files added and removed, and whether anything a page shows differs.</summary>
public sealed record MediaScanOutcome(bool Changed, int Added, int Removed)
{
    /// <summary>Not known (a scan that does not say): counted as a change.</summary>
    public static readonly MediaScanOutcome Unknown = new(true, 0, 0);

    public static MediaScanOutcome From(IndexResult indexed, MatchResult matched)
    {
        int added = indexed.FilmFiles + indexed.EpisodeFiles;
        int removed = indexed.Scan.Removed.Count;
        // LocalArtworkFound counts every film with art on every pass, so it says nothing about change.
        bool changed = indexed.Scan.HasChanges || indexed.Pruned > 0 || matched.FilmsMatched > 0 || matched.ShowsMatched > 0;
        return new(changed, added, removed);
    }

    /// <summary>The quiet toast's words, or null when nothing was added or went.</summary>
    public string? Toast()
    {
        if (Added == 0 && Removed == 0) return null;
        var parts = new List<string>();
        if (Added > 0) parts.Add($"{Added} added");
        if (Removed > 0) parts.Add($"{Removed} removed");
        return "Films and shows updated: " + string.Join(", ", parts);
    }

    public override string ToString() => $"{Added} file(s) added, {Removed} removed{(Changed ? "" : ", nothing changed")}";
}

/// <summary>
/// The films and shows side of the shell: the library (one database connection on the UI
/// thread), artwork, the player, and the background scan. One per shell.
/// </summary>
public sealed class MediaShell : IDisposable
{
    private readonly MediaDatabase _db;

    public MediaShell(MediaDatabase db, BackgroundMediaScan scan, IPlayerFactory players, ArtworkLoader artwork, ILogger log)
        : this(db, new DatabaseMediaLibrary(db), scan, players, artwork, log) { }

    /// <summary>
    /// Over another library than the database's (a Plex server's, Pages/Plex): <paramref name="db"/>
    /// then only keeps what the player remembers per file while the shell runs.
    /// </summary>
    public MediaShell(MediaDatabase db, IMediaLibrary library, BackgroundMediaScan scan, IPlayerFactory players, ArtworkLoader artwork, ILogger log)
    {
        _db = db;
        // Every play state saved (the player) and every watched mark tells Changes, so Home's
        // film rows are built again when it is shown.
        // A Kids profile sees only the films and shows its limits allow.
        Library = new Profiles.ProfileMediaLibrary(new NotifyingMediaLibrary(library, what => Changes.Changed(what)),
            () => Profile?.Invoke() ?? Couch.Core.Profiles.ProfileScope.Everyone);
        Scan = scan;
        Players = players;
        Artwork = artwork;
        Log = log;
    }

    /// <summary>
    /// A library that lives elsewhere (a Plex server): nothing on this PC to identify, look up
    /// subtitles for by its file, or keep a title's picture and sound under (its ids last only
    /// while the shell runs), so those choices are not offered.
    /// </summary>
    public bool Remote { get; init; }

    /// <summary>Where a streamed file (Plex) opens from and at what quality (the player's Quality tab); null: none.</summary>
    public IStreamChoices? Streams { get; init; }

    /// <summary>The request headers a streamed file needs (a Plex server's token, Pages/Plex), by its address; null: none.</summary>
    public Func<string, IReadOnlyList<string>>? RequestHeaders { get; init; }

    /// <summary>
    /// The libraries Watch holds beside the media folders (every Plex server read so far, when
    /// PlexInWatch is on), for Search; null: none.
    /// </summary>
    public Func<IReadOnlyList<IMediaLibrary>>? Remotes { get; init; }

    /// <summary>What the Watch page says instead of rows, when this library has its own words (Plex's); null keeps the media folders' words.</summary>
    public Func<MediaHomeState, Host.EmptyState?>? EmptyStates { get; init; }

    /// <summary>The one for the running shell (set by <see cref="MediaRoute.Start"/>), or null in capture mode.</summary>
    public static MediaShell? Current { get; internal set; }

    public IMediaLibrary Library { get; }

    /// <summary>The profile in use (Pages/Profiles/ProfilesShell); null: Everyone (captures and tests).</summary>
    public Func<Couch.Core.Profiles.ProfileScope>? Profile { get; init; }

    /// <summary>A film's or show's own picture and sound; null: X has no Picture and sound.</summary>
    public Profiles.TitleProfilesShell? TitleProfiles { get; init; }

    /// <summary>
    /// "Remove from Continue", the same removals as Home's (GamesContext.Continue), asked for when
    /// needed: Home's side may not be made yet. Null (captures, most tests): X does not offer it.
    /// </summary>
    public Func<Home.ContinueRemovals>? Removals { get; init; }

    /// <summary>The item as the profile in use last played it (as Home's row has it), else as the library says.</summary>
    private Couch.Core.Browse.ContinueCandidate Seen(Couch.Core.Browse.ContinueCandidate item) => Profile?.Invoke().Continue(item) ?? item;

    /// <summary>Removed from Continue, on Home or in Watch, and not played since.</summary>
    public bool IsRemoved(Couch.Core.Browse.ContinueCandidate item) => Couch.Core.Browse.ContinueRule.IsDismissed(Seen(item), Removals?.Invoke().All);

    /// <summary>Puts an item aside until it is played again, on Home too (it is asleep under Watch and compares <see cref="Changes"/> when it wakes).</summary>
    public void RemoveFromContinue(Couch.Core.Browse.ContinueCandidate item)
    {
        if (Removals?.Invoke() is not { } removals) return;
        removals.Remove(Seen(item), UtcNow());
        Changes.Changed("removed from Continue");
    }

    /// <summary>A stretch of watching ended (kind, key, start, end): the profile in use keeps it for its Continue and stats.</summary>
    public Action<string, DateTime, DateTime>? Watched { get; init; }

    /// <summary>
    /// Told when what the films and shows rows show may have changed: a play state saved, a
    /// watched mark, a scan finished. Home listens (its film rows); the shell's is
    /// <see cref="MediaChanges.Shared"/>, a test's its own.
    /// </summary>
    public MediaChanges Changes { get; init; } = new();

    public BackgroundMediaScan Scan { get; }
    public IPlayerFactory Players { get; }
    public ArtworkLoader Artwork { get; }
    public ILogger Log { get; }
    public PlaybackRules Rules { get; init; } = PlaybackRules.Default;

    /// <summary>The playback rules the settings ask for (CountCreditsAsWatched).</summary>
    public static PlaybackRules RulesFor(Couch.Core.Settings.CouchSettings settings) =>
        PlaybackRules.Default with { WatchedInCredits = settings.CountCreditsAsWatched };
    public PlayerOptions PlayerOptions { get; init; } = PlayerOptions.Default;

    /// <summary>The SubtitleSize setting, read when the player opens.</summary>
    public Func<string> SubtitleSize { get; init; } = () => "medium";

    /// <summary>Saves a subtitle size chosen in the player (null: not saved, as in captures and tests).</summary>
    public Action<string>? SaveSubtitleSize { get; init; }

    /// <summary>The player's settings (CouchSettings.Player.cs), read when the player opens.</summary>
    public Func<PlayerPreferences> PlayerPreferences { get; init; } = () => Media.PlayerPreferences.Default;

    /// <summary>The MoreMediaSortOrders setting: Recently watched and Shortest first in the grids' Sort sheet.</summary>
    public Func<bool> MoreSortOrders { get; init; } = () => false;

    /// <summary>The HideSpoilers setting: unwatched episodes on a show's page show a blurred still and no synopsis.</summary>
    public Func<bool> HideSpoilers { get; init; } = () => false;

    /// <summary>The ShuffleShows setting: Shuffle in a show's options (X).</summary>
    public Func<bool> ShuffleShows { get; init; } = () => false;

    /// <summary>Saves "Stereo on all speakers" switched in the player (null: not saved).</summary>
    public Action<bool>? SaveUpmixStereo { get; init; }

    /// <summary>Saves night mode switched in the player (null: not saved, as in captures and tests).</summary>
    public Action<bool>? SaveNightMode { get; init; }

    /// <summary>Saves Voice boost switched in the player (null: not saved, as in captures and tests).</summary>
    public Action<bool>? SaveVoiceBoost { get; init; }

    /// <summary>LB/RB in the player: the TV's own volume (-1 down, +1 up), true when it went to the TV (ShellTvVolume); null: never.</summary>
    public Func<int, bool>? TvVolume { get; init; }

    /// <summary>The library's one connection (interface thread), for Search's films and shows.</summary>
    internal MediaDatabase Database => _db;

    /// <summary>The scrub thumbnails' maker. Null: none (capture, tests).</summary>
    public Trickplay.TrickplayService? Trickplay { get; init; }

    /// <summary>The openings found by their sound (the FindIntros setting). Null: none (capture, tests).</summary>
    public Intros.IntroService? Intros { get; init; }

    /// <summary>Matching the TV's refresh rate to each film (P8). Null: never (capture, tests).</summary>
    public IRefreshMatch? RefreshMatch { get; init; }

    /// <summary>The processor kept quiet while a film plays (setting QuietPlayback). Null: never (capture, tests).</summary>
    public QuietPlaybackHook? Quiet { get; init; }

    /// <summary>Where the player keeps each file's tracks, offsets and speed: the library's file_settings table.</summary>
    public IFileSettingsStore FileMemory => _db;

    /// <summary>
    /// The online details service for Identify (P4), asked when the page opens: TMDB with the
    /// key resolved as a scan resolves it (the key itself is never seen here), or offline.
    /// </summary>
    public Func<IMetadataClient> Metadata { get; init; } = () => new OfflineMetadataClient();

    /// <summary>The media folders as Identify's matcher reads them (local artwork, .nfo files).</summary>
    public IMediaFileSystem Files { get; init; } = new PhysicalMediaFileSystem();

    /// <summary>The RatingCountry setting, for the full record fetched after an Identify.</summary>
    public Func<string?> RatingCountry { get; init; } = () => null;

    /// <summary>Identify over this shell's library connection (on the UI thread, like every page's reads).</summary>
    public MediaIdentify Identify() => new(_db, Metadata(), Files, Log, UtcNow) { CertificationCountry = RatingCountry() };


    /// <summary>Rendering offscreen for screenshots: changes land at once.</summary>
    public bool Capture { get; init; }

    /// <summary>Opens a page on top (the shell's frame).</summary>
    public Action<Avalonia.Controls.Control> Navigate { get; init; } = _ => { };

    /// <summary>Back one page.</summary>
    public Action GoBack { get; init; } = () => { };

    /// <summary>Opens Settings (an empty state's action: "No media folders yet").</summary>
    public Action OpenSettings { get; init; } = () => { };

    /// <summary>Media folders saved in Settings since this start, which read none: they are read at the next one.</summary>
    public Func<bool> FoldersWaiting { get; init; } = () => false;

    /// <summary>
    /// Shows one of the shared error screens (the shell's error route): the player missing is
    /// that screen, the same wherever it is met. Null in capture mode and tests.
    /// </summary>
    public Action<Couch.Core.Support.CouchErrorKind>? ShowError { get; init; }

    /// <summary>The shell's window, for the player's overlay window; null in capture mode.</summary>
    public Func<Avalonia.Controls.Window?> Window { get; init; } = () => null;

    /// <summary>Called with the current time; a setting so tests and captures can fix it.</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>Where the films and shows grids remember their sort and filter (the shell's views.json; in memory otherwise).</summary>
    public Couch.Core.Browse.ViewMemory Views { get; init; } = Couch.Core.Browse.ViewMemory.InMemory();

    public void Dispose()
    {
        Trickplay?.Dispose();
        Intros?.Dispose();
        Quiet?.EndNow("the shell closed");
        Scan.Cancel();
        _db.Dispose();
    }
}

/// <summary>
/// That the films and shows library changed, for pages that are built from it but not shown
/// right now (Home's film rows): <see cref="Version"/> counts the changes, so a page compares it
/// when it is shown again, and <see cref="Updated"/> tells a page that is on screen. Raised on the
/// interface thread only. One shared instance in the shell (<see cref="Shared"/>), because Home
/// is built before the media library opens.
/// </summary>
public sealed class MediaChanges
{
    /// <summary>The shell's: the media library and Home both use it.</summary>
    public static MediaChanges Shared { get; } = new();

    /// <summary>The change said when the media library has opened (Home may have its films already: HomeFilmsPreload).</summary>
    public const string LibraryOpened = "media library opened";

    /// <summary>How many changes so far.</summary>
    public int Version { get; private set; }

    /// <summary>What changed last ("play state saved", "scan finished"), for the log.</summary>
    public string? Last { get; private set; }

    public event Action? Updated;

    public void Changed(string what)
    {
        Version++;
        Last = what;
        Updated?.Invoke();
    }
}

/// <summary>An <see cref="IMediaLibrary"/> that says when a play state or a watched mark was written (<see cref="MediaShell.Changes"/>).</summary>
public sealed class NotifyingMediaLibrary(IMediaLibrary inner, Action<string> changed) : IMediaLibrary
{
    public IReadOnlyList<FilmItem> Films() => inner.Films();
    public IReadOnlyList<ShowItem> Shows() => inner.Shows();
    public FilmItem? Film(long id) => inner.Film(id);
    public ShowItem? Show(long id) => inner.Show(id);
    public PlayState GetPlayState(long fileId) => inner.GetPlayState(fileId);

    public void SavePlayState(long fileId, PlayState state)
    {
        inner.SavePlayState(fileId, state);
        changed("play state saved");
    }

    public void SetWatched(IReadOnlyList<long> fileIds, bool watched)
    {
        inner.SetWatched(fileIds, watched);
        changed(watched ? "marked watched" : "marked unwatched");
    }

    public IReadOnlyList<WatchlistEntry> Watchlist() => inner.Watchlist();
    public IReadOnlyList<CastLink> Cast(string kind, long id) => inner.Cast(kind, id);

    public void SetOnWatchlist(string kind, long id, bool on)
    {
        inner.SetOnWatchlist(kind, id, on);
        changed(on ? "added to the watchlist" : "taken off the watchlist");
    }
}

/// <summary>
/// Where a films and shows target leads, from any page (the Watch pages, and Home's Watch rows):
/// a film's or show's page, a grid, or the player. The player missing is one screen everywhere:
/// the shared error screen, never a player page.
/// </summary>
public static class MediaNavigation
{
    public static void Go(MediaShell shell, MediaTarget target)
    {
        if (target is SetWatched w)
        {
            shell.Library.SetWatched(w.FileIds, w.Watched);
            return;
        }
        if (target is SetOnWatchlist l)
        {
            shell.Library.SetOnWatchlist(l.Kind, l.Id, l.On);
            return;
        }
        if (target is Play && shell.ShowError is { } showError && shell.Players.Check() is { Kind: { } kind })
        {
            showError(kind);
            return;
        }
        if (target is OpenPlex plex)
        {
            if (Host.ShellHost.Current is { } host)
                host.Navigate(plex.MachineId is null ? Plex.PlexRoute.SignInKey : Plex.PlexRoute.Key, plex.MachineId);
            return;
        }
        // Made ahead while the cursor rested on it (ReadyPage); those are the shell's own library's.
        var ready = ReferenceEquals(shell, MediaShell.Current) ? Host.ShellHost.Current?.ReadyPage?.Take(target) : null;
        shell.Navigate(ready ?? PageFor(shell, target) ?? throw new ArgumentOutOfRangeException(nameof(target)));
    }

    /// <summary>The page a target opens, or null when it opens none.</summary>
    public static Avalonia.Controls.Control? PageFor(MediaShell shell, MediaTarget target) => target switch
    {
        OpenFilm f => new FilmDetailsPage(shell, f.FilmId),
        OpenShow s => new ShowPage(shell, s.ShowId),
        Play p => new PlayerPage(shell, p.Request),
        _ => null,
    };

    /// <summary>The target when it opens a page worth making ahead (a film's or show's), else null: never a player.</summary>
    public static object? MadeAhead(object? target) => target is OpenFilm or OpenShow ? target : null;
}
