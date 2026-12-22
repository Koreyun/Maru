using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Plex;
using Couch.Shell.Pages.Media;
using Serilog;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// One Plex server's films and shows as Maru's own library (<see cref="IMediaLibrary"/>), so the
/// Watch pages, the film and show pages and the player are the very same ones as for the media
/// folders. <see cref="LoadAsync"/> reads every film, show, season and episode in a few requests
/// (off the interface thread); the pages then read from memory. A play state the player saves,
/// and a watched mark, go to the server (<see cref="PlexPlayback.Reports"/>), so its other
/// players agree. Files stream from the server: their paths are web addresses without the token,
/// which the player sends as a header (<see cref="PlayerHeaders"/>).
/// </summary>
public sealed class PlexLibrary : IMediaLibrary
{
    private readonly PlexAccount _account;
    private readonly Func<DateTime> _now;
    private readonly ILogger _log;
    private readonly string? _watchlistFile;
    private readonly object _gate = new();

    public PlexLibrary(PlexAccount account, PlexServer server, ILogger log, Func<DateTime>? utcNow = null, string? watchlistFile = null, string? snapshotFile = null)
    {
        _snapshotFile = snapshotFile;
        _account = account;
        Server = server;
        _log = log;
        _now = utcNow ?? (() => DateTime.UtcNow);
        _watchlistFile = watchlistFile;
        _watchlist = ReadWatchlist();
    }

    /// <summary>The server as plex.tv last described it: the same sign-in always, its addresses the newest (PlexLibraryKeeper).</summary>
    public PlexServer Server { get; internal set; }

    public ILogger Log => _log;

    /// <summary>The server at the address in use, once reached.</summary>
    public PlexServerClient? Client { get; private set; }

    /// <summary>How the server is reached ("local", "internet", "relay"), once it is.</summary>
    public string? Route { get; private set; }

    /// <summary>Why the last load failed, in words for the screen, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>When the library was last read from the server.</summary>
    public DateTime? LoadedUtc { get; private set; }

    /// <summary>When the shell last began to read the server in the background; null: not yet, or the read was stopped for a video (PlexRoute).</summary>
    internal DateTime? AskedUtc { get; set; }

    /// <summary>The last read begun in the background did not get to its end.</summary>
    internal bool LastReadFailed => AskedUtc is { } asked && (LoadedUtc is not { } read || read < asked);

    /// <summary>Last time's list has been looked for (<see cref="Restore"/>), found or not.</summary>
    internal bool RestoreTried { get; set; }

    /// <summary>There are films or shows to show: read from the server, or kept from last time (<see cref="Restore"/>).</summary>
    public bool HasData { get { lock (_gate) return LoadedUtc is not null || _films.Count + _shows.Count > 0; } }

    // ---- what was read last time, kept on this PC so Watch has it at once on the next start ----

    private readonly string? _snapshotFile;
    private bool _provisional;

    private sealed record Snapshot(int Version, string? Address, string? Route, List<PlexItem> Films, List<PlexItem> Shows, List<PlexItem> Seasons, List<PlexItem> Episodes, string? Access = null);

    // 2: the list says whose it was (Access), so another account's never shows.
    private const int SnapshotVersion = 2;

    /// <summary>
    /// Whose list it is, without the token: a short hash of the server's token for this account
    /// (a shared server gives each account its own). A list kept by another account is not shown.
    /// </summary>
    public static string AccessTag(PlexServer server)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("maru-plex-list|" + server.AccessToken));
        return Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>
    /// Takes the films and shows read last time (no token is kept), so Continue watching and the
    /// rows have them before the server answers; <see cref="LoadAsync"/> then reads them again.
    /// The server's address from last time serves pictures and playback until then.
    /// </summary>
    public bool Restore()
    {
        if (_snapshotFile is null || HasData || !System.IO.File.Exists(_snapshotFile)) return false;
        try
        {
            var started = DateTime.UtcNow;
            Snapshot? snap;
            using (var stream = System.IO.File.OpenRead(_snapshotFile))
                snap = JsonSerializer.Deserialize<Snapshot>(stream);
            if (snap is null || snap.Version != SnapshotVersion) return false;
            if (snap.Access != AccessTag(Server))
            {
                _log.Line($"plex: {Server.Name}: last time's list belongs to another sign-in; waiting for the server");
                return false;
            }
            lock (_gate)
            {
                if (LoadedUtc is not null) return false; // the server answered first
                _films = Once(snap.Films); _shows = Once(snap.Shows); _seasons = Once(snap.Seasons); _episodes = Once(snap.Episodes);
                _states.Clear();
                foreach (var item in _films.Concat(_episodes)) _states[item.RatingKey] = PlexPlayback.State(item);
                if (snap.Address is { } a && Uri.TryCreate(a, UriKind.Absolute, out var uri) && Client is null)
                {
                    Client = new PlexServerClient(_account.Http, _account.Identity, Server, uri);
                    Route = snap.Route;
                    _provisional = true;
                }
                _built = null;
            }
            _log.Line($"plex: {Server.Name}: {_films.Count} films and {_shows.Count} shows from last time, in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms; the server is read again at a quiet moment");
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Warn($"plex: {Server.Name}: last time's list could not be read ({ex.Message}); waiting for the server");
            return false;
        }
    }

    /// <summary>Each item once: one added while the list is read page by page moves the last of a page to the next.</summary>
    private static List<PlexItem> Once(IEnumerable<PlexItem> items) => [.. items.DistinctBy(i => i.RatingKey)];

    private void SaveSnapshot()
    {
        if (_snapshotFile is null) return;
        try
        {
            Snapshot snap;
            lock (_gate) snap = new(SnapshotVersion, Client?.Address.ToString(), Route, [.. _films], [.. _shows], [.. _seasons], [.. _episodes], AccessTag(Server));
            if (System.IO.Path.GetDirectoryName(_snapshotFile) is { Length: > 0 } dir) System.IO.Directory.CreateDirectory(dir);
            using (var stream = System.IO.File.Create(_snapshotFile + ".new"))
                JsonSerializer.Serialize(stream, snap);
            System.IO.File.Move(_snapshotFile + ".new", _snapshotFile, overwrite: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Warn($"plex: {Server.Name}: the list could not be kept for next time ({ex.Message})");
        }
    }

    /// <summary>Where a file sits in its item, for the server's transcoder: the item, its version and its part.</summary>
    public (string RatingKey, int MediaIndex, int PartIndex)? Locate(long fileId)
    {
        Build();
        lock (_gate) return _filePlace.TryGetValue(fileId, out var place) ? place : null;
    }

    private readonly Dictionary<long, (string, int, int)> _filePlace = new();
    private readonly Dictionary<long, long> _filePart = new();

    /// <summary>The server's own id of a file's part (its subtitle files hang off it).</summary>
    public long? PartId(long fileId)
    {
        Build();
        lock (_gate) return _filePart.TryGetValue(fileId, out var id) ? id : null;
    }

    // ---- what was read ----

    private IReadOnlyList<PlexItem> _films = [], _shows = [], _seasons = [], _episodes = [];
    private readonly Dictionary<string, PlayState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> _fileItem = new();
    private readonly Dictionary<long, string> _itemKeys = new();
    private long _signature;
    private Built? _built;

    private sealed record Built(IReadOnlyList<FilmItem> Films, IReadOnlyList<ShowItem> Shows, Dictionary<long, FilmItem> FilmById, Dictionary<long, ShowItem> ShowById);

    // Ids for Maru's pages: negative, so they never meet a media.db row's, and the same for an
    // item on every start. They are kept on this PC under the profiles' Continue history, their
    // dismissed titles and the titles' own picture and sound ("film:-12"): numbered in the order the
    // films were first read, one start's -12 was another film the next.
    private static readonly ConcurrentDictionary<string, long> Ids = new(StringComparer.Ordinal);

    private long Id(string kind, string key) => Ids.GetOrAdd($"{Server.MachineId}|{kind}|{key}", StableId);

    /// <summary>
    /// A negative id from the server, the kind and the item's own key alone: the first 52 bits of
    /// its SHA-256 (exact as a double too), so two items meeting is about one in 10^11 even with
    /// a hundred thousand on the servers.
    /// </summary>
    public static long StableId(string name)
    {
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name), hash);
        long bits = (long)(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(hash) & ((1UL << 52) - 1));
        return -1 - bits;
    }

    /// <summary>
    /// Reads the server's films and shows libraries again (reaching it first, when it was not).
    /// Says what changed, so a look that found nothing new rebuilds no page.
    /// </summary>
    public Task<MediaScanOutcome> LoadAsync(CancellationToken ct)
    {
        // Watch and the server's own page may both ask at once: one read serves both.
        lock (_gate)
        {
            if (_loading is { IsCompleted: false } running) return running;
            return _loading = Load(ct);
        }
    }

    private Task<MediaScanOutcome>? _loading;

    /// <summary>A read of the server is running.</summary>
    public bool IsLoading { get { lock (_gate) return _loading is { IsCompleted: false }; } }

    private async Task<MediaScanOutcome> Load(CancellationToken ct)
    {
        await Task.Yield();
        long began;
        lock (_gate) began = ++_turn;
        try
        {
            if (Client is null || _provisional)
            {
                var connection = await PlexServerClient.Connect(_account.Http, _account.Identity, Server, _log, ct: ct, lastUsed: _failed ? null : Client?.Address).ConfigureAwait(false);
                if (connection is null)
                {
                    Problem = $"{Server.Name} could not be reached. It may be off, or not reachable from outside its home right now.";
                    throw new HttpRequestException($"none of {Server.Name}'s addresses answered");
                }
                Client = new PlexServerClient(_account.Http, _account.Identity, Server, connection.Uri);
                Route = PlexServerClient.Describe(connection);
                _provisional = false;
            }
            var client = Client;
            var sections = await client.SectionsAsync(ct).ConfigureAwait(false);
            var films = new List<PlexItem>();
            var shows = new List<PlexItem>();
            var seasons = new List<PlexItem>();
            var episodes = new List<PlexItem>();
            foreach (var s in sections)
            {
                if (s.IsFilms) films.AddRange(await client.AllAsync(s.Key, PlexServerClient.Film, ct).ConfigureAwait(false));
                if (!s.IsShows) continue;
                shows.AddRange(await client.AllAsync(s.Key, PlexServerClient.Show, ct).ConfigureAwait(false));
                seasons.AddRange(await client.AllAsync(s.Key, PlexServerClient.Season, ct).ConfigureAwait(false));
                episodes.AddRange(await client.AllAsync(s.Key, PlexServerClient.Episode, ct).ConfigureAwait(false));
            }
            (films, shows, seasons, episodes) = (Once(films), Once(shows), Once(seasons), Once(episodes));
            long signature = Signature(films.Concat(shows).Concat(episodes));
            int added, removed;
            bool first;
            lock (_gate)
            {
                var before = new HashSet<string>(_films.Concat(_shows).Concat(_episodes).Select(i => i.RatingKey));
                var after = new HashSet<string>(films.Concat(shows).Concat(episodes).Select(i => i.RatingKey));
                first = LoadedUtc is null;
                added = first ? 0 : after.Count(k => !before.Contains(k));
                removed = first ? 0 : before.Count(k => !after.Contains(k));
                _films = films; _shows = shows; _seasons = seasons; _episodes = episodes;
                _states.Clear();
                foreach (var item in films.Concat(episodes)) _states[item.RatingKey] = PlexPlayback.State(item);
                KeepNewer(began, films.Concat(episodes));
                _built = null;
            }
            _failed = false;
            bool changed = first || signature != _signature;
            _signature = signature;
            LoadedUtc = _now();
            Problem = null;
            _log.Line($"plex: {Server.Name} ({Route}): {sections.Count} libraries, {films.Count} films, {shows.Count} shows, {episodes.Count} episodes" + (changed ? "" : "; nothing changed"));
            if (changed) SaveSnapshot();
            _ = Logos.FetchAsync(films.Concat(shows), () => PlexLogos.Tmdb(_log), _log);
            // Titles whose score the server did not give from IMDb get it from IMDb's own list.
            _ = Scores.FetchAsync(films.Concat(shows).Where(i => i.ImdbRating is null).Select(i => i.ImdbId));
            return new MediaScanOutcome(changed, added, removed);
        }
        catch (PlexSignedOutException ex)
        {
            Problem = $"{Server.Name} no longer lets this account in. Its owner may have stopped sharing it.";
            _log.Warn($"plex: {Server.Name}: {ex.Message}");
            // The account is looked at once, then no sooner than a failed read is tried again: a server
            // that keeps refusing while plex.tv still lists it was otherwise asked without a pause
            // (the look ends with a read of the servers).
            if (_accountAsked is not { } asked || _now() - asked >= PlexRoute.RetryAfter - TimeSpan.FromSeconds(30))
            {
                _accountAsked = _now();
                _ = _account.RefreshAsync();
            }
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or System.IO.IOException && !ct.IsCancellationRequested)
        {
            // Another address next time: a laptop's server moves, a relay comes and goes. The one
            // in use stays until then: a film may be playing through it, and its progress goes there.
            _provisional = Client is not null;
            _failed = true;
            Problem ??= $"{Server.Name} could not be reached. It may be off, or not reachable from outside its home right now.";
            _log.Warn($"plex: {Server.Name} could not be read ({ex.GetType().Name}: {ex.Message})");
            throw;
        }
    }

    private bool _failed;

    /// <summary>The last read found the server at none of its addresses: plex.tv may know a new one.</summary>
    public bool Unreachable => _failed;
    private DateTime? _accountAsked;

    private static long Signature(IEnumerable<PlexItem> items)
    {
        long h = 17;
        foreach (var i in items)
            h = unchecked(h * 31 + HashCode.Combine(i.RatingKey, i.ViewCount, i.ViewOffsetMs, i.AddedAt, i.Title, i.TmdbId, i.ImdbId, i.ImdbRating));
        return h;
    }

    // ---- IMediaLibrary ----

    public IReadOnlyList<FilmItem> Films() => Build().Films;

    public IReadOnlyList<ShowItem> Shows() => Build().Shows;

    public FilmItem? Film(long id) => Build().FilmById.GetValueOrDefault(id);

    public ShowItem? Show(long id) => Build().ShowById.GetValueOrDefault(id);

    /// <summary>The file id is one of this server's.</summary>
    public bool HasFile(long fileId)
    {
        lock (_gate) return _fileItem.ContainsKey(fileId);
    }

    public PlayState GetPlayState(long fileId)
    {
        lock (_gate)
        {
            if (!_fileItem.TryGetValue(fileId, out var key)) return PlayState.None;
            var state = _states.GetValueOrDefault(key, PlayState.None);
            return _stretch.TryGetValue(fileId, out var part) ? part.Of(state) : state;
        }
    }

    public void SavePlayState(long fileId, PlayState state)
    {
        string? key;
        PlayState before;
        lock (_gate)
        {
            if (!_fileItem.TryGetValue(fileId, out key)) return;
            before = _states.GetValueOrDefault(key, PlayState.None);
            if (_stretch.TryGetValue(fileId, out var part)) state = part.ToWhole(state, before);
            _states[key] = state;
            _built = null;
        }
        Report(key, before, state);
    }

    public void SetWatched(IReadOnlyList<long> fileIds, bool watched)
    {
        var changes = new List<(string Key, PlayState Before, PlayState After)>();
        lock (_gate)
        {
            foreach (var key in fileIds.Select(f => _fileItem.GetValueOrDefault(f)).Where(k => k is not null).Select(k => k!).Distinct())
            {
                var before = _states.GetValueOrDefault(key, PlayState.None);
                var after = watched
                    ? new PlayState(null, before.DurationSeconds, before.Watched ? before.PlayCount : before.PlayCount + 1, _now())
                    : new PlayState(null, before.DurationSeconds, 0, before.LastPlayedUtc);
                _states[key] = after;
                changes.Add((key, before, after));
            }
            _built = null;
        }
        foreach (var (key, before, after) in changes) Report(key, before, after);
    }

    // ---- the watchlist, kept on this PC per server ----

    private sealed record ListEntry(string Kind, string Key, DateTime AddedUtc);

    private List<ListEntry> _watchlist;

    public IReadOnlyList<WatchlistEntry> Watchlist()
    {
        lock (_gate) return [.. _watchlist.OrderByDescending(e => e.AddedUtc).Select(e => new WatchlistEntry(e.Kind, Id("item", e.Key), e.AddedUtc))];
    }

    public void SetOnWatchlist(string kind, long id, bool on)
    {
        lock (_gate)
        {
            if (!_itemKeys.TryGetValue(id, out var key)) return;
            _watchlist.RemoveAll(e => e.Key == key);
            if (on) _watchlist.Add(new ListEntry(kind, key, _now()));
            SaveWatchlist();
        }
    }

    private List<ListEntry> ReadWatchlist()
    {
        try
        {
            if (_watchlistFile is not null && System.IO.File.Exists(_watchlistFile))
                return JsonSerializer.Deserialize<List<ListEntry>>(System.IO.File.ReadAllText(_watchlistFile)) ?? [];
        }
        catch (Exception ex) when (ex is System.IO.IOException or JsonException or UnauthorizedAccessException)
        {
            _log.Warn($"plex: {Server.Name}: the watchlist could not be read ({ex.Message}); empty");
        }
        return [];
    }

    private void SaveWatchlist()
    {
        if (_watchlistFile is null) return;
        try
        {
            if (System.IO.Path.GetDirectoryName(_watchlistFile) is { Length: > 0 } dir) System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(_watchlistFile + ".new", JsonSerializer.Serialize(_watchlist));
            System.IO.File.Move(_watchlistFile + ".new", _watchlistFile, overwrite: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _log.Warn($"plex: {Server.Name}: the watchlist could not be saved ({ex.Message})");
        }
    }

    // ---- telling the server ----

    private readonly object _sendGate = new();
    private Task _sending = Task.CompletedTask;

    /// <summary>The reports still on their way (tests wait for them).</summary>
    public Task Sending { get { lock (_sendGate) return _sending; } }

    /// <summary>What this PC saved for an item and the server may not know yet (under <see cref="_gate"/>).</summary>
    private sealed class Saved
    {
        public PlayState State { get; set; } = PlayState.None;
        public DateTime When { get; set; }

        /// <summary>What the server has still to hear, in order; empty once it has heard everything.</summary>
        public List<PlexReport> Unsent { get; } = [];

        /// <summary>The turn (<see cref="_turn"/>) the server had heard everything by.</summary>
        public long HeardAt { get; set; }
    }

    private readonly Dictionary<string, Saved> _saved = new(StringComparer.Ordinal);

    // Counts reads begun and reports heard, so a read knows which reports its answers hold.
    private long _turn;

    /// <summary>
    /// After a read begun at <paramref name="began"/>: what this PC saved meanwhile, or could not
    /// tell the server, stands over the server's older answer; a title watched elsewhere since does not.
    /// </summary>
    private void KeepNewer(long began, IEnumerable<PlexItem> read)
    {
        if (_saved.Count == 0) return;
        var items = read.ToDictionary(i => i.RatingKey, StringComparer.Ordinal);
        foreach (var (key, saved) in _saved.ToList())
        {
            bool heard = saved.Unsent.Count == 0;
            if (heard && saved.HeardAt < began
                || !items.TryGetValue(key, out var item)
                || !heard && item.LastViewedAt is { } at && DateTime.UnixEpoch.AddSeconds(at) > saved.When)
            {
                _saved.Remove(key);
                continue;
            }
            _states[key] = saved.State;
            if (!heard) Queue(key);
        }
    }

    private void Report(string key, PlayState before, PlayState after)
    {
        var reports = PlexPlayback.Reports(before, after);
        lock (_gate)
        {
            if (!_saved.TryGetValue(key, out var saved))
            {
                if (reports.Count == 0) return;
                _saved[key] = saved = new Saved();
            }
            saved.State = after;
            saved.When = _now();
            if (reports.Count == 0) return;
            // A view or no view says everything before it over again; a new resume point replaces the last.
            if (reports.Any(r => r.Kind != PlexReportKind.Resume)) saved.Unsent.Clear();
            else saved.Unsent.RemoveAll(r => r.Kind == PlexReportKind.Resume);
            saved.Unsent.AddRange(reports);
        }
        if (Client is null)
        {
            _log.Warn($"plex: {Server.Name}: item {key}: {string.Join(", ", reports)} kept until the server is reachable");
            return;
        }
        Queue(key);
    }

    // One after another, in order: a view, then the resume point after it.
    private void Queue(string key)
    {
        lock (_sendGate) _sending = _sending.ContinueWith(_ => Send(key), TaskScheduler.Default).Unwrap();
    }

    private async Task Send(string key)
    {
        while (true)
        {
            if (Client is not { } client) return;
            PlexReport r;
            TimeSpan? duration;
            lock (_gate)
            {
                if (!_saved.TryGetValue(key, out var saved) || saved.Unsent.Count == 0) return;
                r = saved.Unsent[0];
                duration = saved.State.DurationSeconds is { } d ? TimeSpan.FromSeconds(d) : null;
            }
            void Done()
            {
                lock (_gate)
                {
                    if (!_saved.TryGetValue(key, out var saved)) return;
                    saved.Unsent.Remove(r); // gone already when a newer one took its place meanwhile
                    if (saved.Unsent.Count == 0) saved.HeardAt = ++_turn;
                }
            }
            try
            {
                await (r.Kind switch
                {
                    PlexReportKind.Watched => client.WatchedAsync(key),
                    PlexReportKind.Unwatched => client.UnwatchedAsync(key),
                    _ => client.TimelineAsync(key, r.At, duration),
                }).ConfigureAwait(false);
                _log.Line($"plex: {Server.Name}: item {key}: {r} sent");
                Done();
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
            {
                _log.Warn($"plex: {Server.Name}: item {key}: {r} refused ({ex.Message}); not sent again");
                Done();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.IO.IOException or PlexSignedOutException)
            {
                _log.Warn($"plex: {Server.Name}: item {key}: {r} could not be sent ({ex.GetType().Name}: {ex.Message}); kept for the next save or read");
                return;
            }
        }
    }

    // ---- the player and the pictures ----

    /// <summary>What the player sends with each request for this server's files: its token and Maru's identity.</summary>
    public IReadOnlyList<string> PlayerHeaders() =>
        [$"X-Plex-Token: {Server.AccessToken}", $"X-Plex-Client-Identifier: {_account.Identity.ClientId}", $"X-Plex-Product: {PlexIdentity.Product}"];

    /// <summary>A picture's bytes for the artwork loader (a source made by <see cref="PlexPlayback.ArtSource"/>).</summary>
    public async Task<byte[]?> Picture(string source, CancellationToken ct)
    {
        if (PlexPlayback.ParseArt(source) is not { } art || art.MachineId != Server.MachineId || Client is not { } client) return null;
        return await client.PictureAsync(art.Path, art.Width, ct).ConfigureAwait(false);
    }

    /// <summary>Poster, backdrop and still widths asked of the server: the pixels the TV shows them at, at 4K.</summary>
    public static readonly int PosterWidth = ArtworkLoader.PixelsFor(Couch.Core.Design.DesignTokens.Size.TileWidth),
        BackdropWidth = ArtworkLoader.PixelsFor(Couch.Core.Design.DesignTokens.ReferenceWidth),
        StillWidth = ArtworkLoader.PixelsFor(Couch.Core.Design.DesignTokens.Size.TileWideWidth);

    private string? Art(string? path, int width) => PlexPlayback.ArtSource(Server.MachineId, path, width);

    // ---- building Maru's items ----

    private int _builtLogos = -1, _builtScores = -1;

    private Built Build()
    {
        lock (_gate)
        {
            // Logos (PlexLogos) and IMDb scores that arrived since are put in on the next read.
            int logos = Logos.Version, scores = Scores.Version;
            if (_built is { } kept && _builtLogos == logos && _builtScores == scores) return kept;
            _builtLogos = logos;
            _builtScores = scores;
            // _fileItem and _stretch stay: a file the server has replaced may still be playing.
            _filePlace.Clear();
            _filePart.Clear();
            var films = _films.Select(ToFilm).Where(f => f is not null).Select(f => f!)
                .OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            var seasonsByShow = _seasons.Where(s => s.ParentRatingKey is not null).ToLookup(s => s.ParentRatingKey!);
            var episodesByShow = _episodes.Where(e => e.GrandparentRatingKey is not null).ToLookup(e => e.GrandparentRatingKey!);
            var shows = _shows.Select(s => ToShow(s, seasonsByShow[s.RatingKey], episodesByShow[s.RatingKey]))
                .Where(s => s.Seasons.Count > 0)
                .OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            return _built = new Built(films, shows, films.ToDictionary(f => f.Id), shows.ToDictionary(s => s.Id));
        }
    }

    private static DateTime Utc(long? unix) => unix is { } s ? DateTime.UnixEpoch.AddSeconds(s) : DateTime.UnixEpoch;

    private MediaExtras Extras(PlexItem m) => new(
        RuntimeMinutes: m.DurationMs is > 0 and var d ? (int)Math.Round(d / 60000.0) : null,
        Certification: PlexPlayback.Certification(m.ContentRating),
        Rating: m.ImdbRating ?? Scores.Get(m.ImdbId),
        Cast: m.Cast.Count > 0 ? m.Cast : null,
        // Its title's logo from TMDB (PlexLogos), as a media folder's title has.
        LogoUrl: Logos.Get(m));

    private PlexLogos Logos => PlexLogos.Shared;

    private static Couch.Media.Metadata.ImdbScores Scores => Couch.Media.Metadata.ImdbScores.Shared;

    /// <summary>
    /// One file of a film in several (cd1, cd2): where it starts in the film and how long it is.
    /// Plex keeps one resume point and one view for the whole film; the player has one per file.
    /// </summary>
    private sealed record Stretch(double Start, double Length, bool Last)
    {
        /// <summary>Every part's, or null for a film in one file or with a part of unknown length.</summary>
        public static Stretch[]? Of(IReadOnlyList<PlexPart> parts)
        {
            if (parts.Count < 2 || parts.Any(p => p.DurationMs is not > 0)) return null;
            double at = 0;
            return [.. parts.Select((p, i) =>
            {
                double length = p.DurationMs!.Value / 1000.0, start = at;
                at += length;
                return new Stretch(start, length, i == parts.Count - 1);
            })];
        }

        /// <summary>The film's play state as this file's: its resume point when it lies in this file.</summary>
        public PlayState Of(PlayState film) => film with
        {
            // At its very start: no place in it yet, as a media folder's later part says it (AtLaterPart).
            ResumeSeconds = Holds(film) && film.ResumeSeconds > Start ? film.ResumeSeconds - Start : null,
            DurationSeconds = Length,
        };

        /// <summary>The film's resume point lies in this file.</summary>
        public bool Holds(PlayState film) => film.ResumeSeconds is { } r && r >= Start && (Last || r < Start + Length);

        /// <summary>
        /// This file's play state as the film's: played through, the film goes on at the next file. The
        /// player saves every few seconds, each time from the count read when the file opened, and the
        /// count goes up before the end: only the last file's makes the film watched, and the saves
        /// after that one do not take it back to this file's start.
        /// </summary>
        public PlayState ToWhole(PlayState part, PlayState film)
        {
            var whole = part with { DurationSeconds = film.DurationSeconds ?? Start + Length };
            if (!Last)
            {
                bool through = part.ResumeSeconds is null && part.PlayCount > film.PlayCount;
                return whole with { ResumeSeconds = through ? Start + Length : Start + (part.ResumeSeconds ?? 0) is > 0 and var at ? at : null, PlayCount = film.PlayCount };
            }
            if (part.ResumeSeconds is { } r) return whole with { ResumeSeconds = Start + r };
            bool ended = part.PlayCount > film.PlayCount || part.PlayCount > 0 && (film.ResumeSeconds is null || film.ResumeSeconds >= Start + Length / 2);
            return whole with { ResumeSeconds = ended ? null : Start };
        }
    }

    private readonly Dictionary<long, Stretch> _stretch = new();

    private FilmItem? ToFilm(PlexItem m)
    {
        if (m.Versions.Count == 0) return null;
        long id = Id("item", m.RatingKey);
        _itemKeys[id] = m.RatingKey;
        var state = _states.GetValueOrDefault(m.RatingKey, PlayState.None);
        var added = Utc(m.AddedAt);
        var versions = m.Versions.Select((parts, mediaIndex) =>
        {
            var stretches = Stretch.Of(parts);
            var files = parts.Select((p, i) =>
            {
                long fileId = Id("part", p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _fileItem[fileId] = m.RatingKey;
                _filePlace[fileId] = (m.RatingKey, mediaIndex, i);
                _filePart[fileId] = p.Id;
                if (stretches is not null) _stretch[fileId] = stretches[i];
                else _stretch.Remove(fileId); // the film is in one file now
                return new MediaFile(fileId, Client?.StreamAddress(p) ?? p.Key, p.Size, added, id, parts.Count > 1 ? i + 1 : null, added);
            }).ToList();
            // The name of the server's own file says the version (4K, an edition), as for a file here.
            var info = Couch.Media.Versions.FilmVersions.Parse(parts[0].File ?? files[0].Path, parts.Sum(p => p.Size));
            int now = stretches is null ? 0 : Math.Max(0, Array.FindIndex(stretches, s => s.Holds(state)));
            return new FilmVersionItem(files, stretches is null ? state : stretches[now].Of(state), files[now], info);
        }).ToList();
        return new FilmItem(id, m.Title, m.Year, m.Summary, Art(m.Thumb, PosterWidth), Art(m.Art, BackdropWidth), versions[0].Files, versions[0].State, added)
        {
            CurrentFile = versions[0].CurrentFile,
            Genres = m.Genres,
            Extras = Extras(m),
            Versions = versions,
            Preferred = 0,
            RowIds = [id],
        };
    }

    private ShowItem ToShow(PlexItem show, IEnumerable<PlexItem> seasonItems, IEnumerable<PlexItem> episodeItems)
    {
        long showId = Id("item", show.RatingKey);
        _itemKeys[showId] = show.RatingKey;
        var seasonPosters = seasonItems.Where(s => s.Index is not null).GroupBy(s => s.Index!.Value).ToDictionary(g => g.Key, g => g.First());
        var episodes = episodeItems.Where(e => e.Versions.Count > 0 && e.Index is not null).Select(e =>
        {
            var part = e.Versions[0][0];
            long fileId = Id("part", part.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _fileItem[fileId] = e.RatingKey;
            _filePlace[fileId] = (e.RatingKey, 0, 0);
            _filePart[fileId] = part.Id;
            var added = Utc(e.AddedAt);
            return new EpisodeItem(Id("item", e.RatingKey), showId, e.ParentIndex ?? 0, e.Index!.Value, e.Title, e.Summary, Art(e.Thumb, StillWidth), e.Aired,
                fileId, Client?.StreamAddress(part) ?? part.Key, _states.GetValueOrDefault(e.RatingKey, PlayState.None), added);
        }).ToList();
        var seasons = episodes.GroupBy(e => e.Season)
            .Select(g => new SeasonItem(seasonPosters.TryGetValue(g.Key, out var s) ? Id("item", s.RatingKey) : Id("season", $"{show.RatingKey}/{g.Key}"), g.Key,
                seasonPosters.TryGetValue(g.Key, out var p) ? Art(p.Thumb, PosterWidth) : null, [.. g.OrderBy(e => e.Number)]))
            // Specials last, as for the media folders.
            .OrderBy(s => s.IsSpecials ? int.MaxValue : s.Number).ToList();
        return new ShowItem(showId, show.Title, show.Year, show.Summary, Art(show.Thumb, PosterWidth), Art(show.Art, BackdropWidth), seasons, Utc(show.AddedAt))
        {
            Genres = show.Genres,
            Extras = Extras(show),
        };
    }
}
