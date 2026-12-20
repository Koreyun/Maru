using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Library.Games;
using Couch.Library.Import;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// What Steam is doing, for the Games space: the Downloads row (what
/// is downloading, queued, paused or updating, from Steam's appmanifests), the update badge,
/// the Not installed row (the games you own that Steam has not installed: Library
/// SteamOwnedGames), and Install, handed to Steam through <see cref="ISteamClient"/> (a dry run
/// in tests, pictures and test instances). Reads run off the interface thread and come back
/// through <c>post</c>; <see cref="Changed"/> says when the rows should be built again.
/// </summary>
public sealed class SteamActivityState
{
    private readonly Func<SteamActivitySnapshot> _read;
    private readonly Func<CancellationToken, Task<SteamOwnedResult>>? _owned;
    private readonly ISteamClient _client;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly TimeSpan _ownedEvery;
    private readonly Func<string, GameArtwork?>? _artFor;
    private IReadOnlyDictionary<string, GameArtwork> _art = new Dictionary<string, GameArtwork>(StringComparer.Ordinal);
    private DateTime _ownedAt = DateTime.MinValue;
    private readonly Func<DateTime> _utcNow;
    private int _reading;

    /// <param name="read">Reads the manifests (SteamActivityReader.Read); runs off the interface thread.</param>
    /// <param name="owned">Asks Steam's Web API for the owned games; null without a key.</param>
    /// <param name="ownedEvery">The owned games are asked for at most this often (they change when you buy a game).</param>
    /// <param name="artFor">The pictures Steam's client already has for an app (Library SteamLocalArtwork), read off the interface thread.</param>
    public SteamActivityState(Func<SteamActivitySnapshot> read, Func<CancellationToken, Task<SteamOwnedResult>>? owned, ISteamClient client,
        Action<Action> post, ILogger log, TimeSpan? ownedEvery = null, Func<string, GameArtwork?>? artFor = null, Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _artFor = artFor;
        _read = read;
        _owned = owned;
        _client = client;
        _post = post;
        _log = log;
        _ownedEvery = ownedEvery ?? TimeSpan.FromHours(6);
    }

    /// <summary>A fixed state for pictures and tests: nothing is read, and Install is the given client's.</summary>
    public static SteamActivityState Fixed(SteamActivitySnapshot activity, IReadOnlyList<SteamOwnedGame> owned, ISteamClient client, ILogger? log = null,
        IReadOnlyDictionary<string, GameArtwork>? art = null)
    {
        var s = new SteamActivityState(() => activity, null, client, a => a(), log ?? Serilog.Core.Logger.None) { Activity = activity, Owned = owned };
        if (art is not null) s._art = art;
        return s;
    }

    public SteamActivitySnapshot Activity { get; private set; } = SteamActivitySnapshot.Empty;

    /// <summary>The owned games Steam's Web API listed last (empty without a key).</summary>
    public IReadOnlyList<SteamOwnedGame> Owned { get; private set; } = [];

    /// <summary>Counts each <see cref="Changed"/>, so a page that was away knows its Steam rows are old.</summary>
    public int Version { get; private set; }

    /// <summary>How soon the owned games are asked for again when Steam did not answer.</summary>
    public static readonly TimeSpan OwnedRetry = TimeSpan.FromMinutes(10);

    /// <summary>Raised on the interface thread when the downloads or the owned games changed.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised on the interface thread instead of <see cref="Changed"/> when only the downloads'
    /// progress moved (the same downloads, in the same order and states, the same updates waiting):
    /// what the 5 s poll sees on every turn while Steam downloads. The tiles are updated in place;
    /// building the Games space again for it held the interface thread every 5 s.
    /// </summary>
    public event Action? ProgressChanged;

    /// <summary>The Steam games owned and not installed, from the owned list and the library's own (A to Z).</summary>
    public IReadOnlyList<Game> NotInstalled(IReadOnlyList<Game> library) =>
        [.. SteamOwnedGames.NotInstalled(Owned, library, Activity.Known)
            .Select(g => g.Artwork.IsEmpty && _art.TryGetValue(g.StoreId, out var a) ? g with { Artwork = a } : g)];

    /// <summary>The pictures Steam's client has for an app (an owned game, a download not yet in the library), or null.</summary>
    public GameArtwork? ArtFor(string appId) => _art.TryGetValue(appId, out var a) ? a : null;

    public bool UpdatePending(Game game) => game.Store == GameStore.Steam && Activity.UpdatesPending.Contains(game.StoreId);

    /// <summary>The download tile's line under the name: "Downloading · 42 % · 3.3 of 7.9 GB", "Update queued", "Paused".</summary>
    public static string Describe(SteamAppStatus d)
    {
        string what = d.Activity switch
        {
            SteamAppActivity.Downloading => "Downloading",
            SteamAppActivity.Updating => "Updating",
            SteamAppActivity.Paused => "Paused",
            _ => "Waiting in Steam",
        };
        if (d.Progress is not { } p || d.Activity == SteamAppActivity.Queued) return what;
        string amount = SteamAppState.Amount(d.BytesDownloaded, d.BytesToDownload);
        return $"{what} · {Math.Floor(p * 100):0}%{(amount.Length > 0 ? " · " + amount : "")}";
    }

    /// <summary>Reads the manifests again (and the owned games when it is time); a read already running is joined.</summary>
    public Task RefreshAsync(bool askOwned = false)
    {
        if (Interlocked.Exchange(ref _reading, 1) == 1) return Task.CompletedTask;
        bool ask = _owned is not null && (askOwned || _utcNow() - _ownedAt > _ownedEvery);
        return Task.Run(async () =>
        {
            SteamActivitySnapshot? activity = null;
            SteamOwnedResult? owned = null;
            Dictionary<string, GameArtwork>? art = null;
            try
            {
                activity = _shown ?? _read();
                if (ask) owned = await _owned!(CancellationToken.None).ConfigureAwait(false);
                if (owned is { Games.Count: > 0 } && _artFor is not null)
                {
                    art = new(StringComparer.Ordinal);
                    foreach (var g in owned.Games)
                        if (_artFor(g.AppId) is { IsEmpty: false } found) art[g.AppId] = found;
                }
            }
            catch (Exception ex) { _log.Warn($"steam: the downloads could not be read: {ex.GetType().Name}: {ex.Message}"); }
            _post(() =>
            {
                Interlocked.Exchange(ref _reading, 0);
                Apply(activity, owned, art);
            });
        });
    }

    /// <summary>What a read found, on the interface thread: <see cref="Changed"/>, <see cref="ProgressChanged"/> or nothing.</summary>
    private void Apply(SteamActivitySnapshot? activity, SteamOwnedResult? owned, Dictionary<string, GameArtwork>? art)
    {
        bool changed = false, moved = false;
        if (activity is not null && !Same(activity, Activity))
        {
            if (SameButProgress(activity, Activity)) moved = true;
            else
            {
                _log.Line($"steam: downloads {Activity.Downloads.Count} -> {activity.Downloads.Count}, updates waiting {Activity.UpdatesPending.Count} -> {activity.UpdatesPending.Count}");
                changed = true;
            }
            Activity = activity;
        }
        if (owned is { Asked: true })
        {
            // No answer (the PC was not online yet when Maru started): soon again, not in six hours.
            _ownedAt = owned.Games.Count > 0 || _ownedEvery < OwnedRetry ? _utcNow() : _utcNow() - _ownedEvery + OwnedRetry;
            // A failed ask (no games) keeps what was known and changes nothing: counting it as a change
            // rebuilt the whole Games space for nothing. A real answer counts when its set of games differs.
            if (owned.Games.Count > 0)
            {
                changed |= !owned.Games.Select(g => g.AppId).ToHashSet(StringComparer.Ordinal).SetEquals(Owned.Select(g => g.AppId));
                Owned = owned.Games;
                if (art is not null) _art = art;
            }
        }
        if (changed)
        {
            Version++;
            Changed?.Invoke();
        }
        else if (moved) ProgressChanged?.Invoke();
    }

    /// <summary>
    /// Steam's activity as if a read had found it, through the same comparison as a real read: the
    /// navigation profile (Capture/NavProfile, a copy of the data only) and tests. Interface thread.
    /// Until <see cref="ShowReal"/>, later reads find it too, so the 5 s poll does not take it away.
    /// </summary>
    public void Show(SteamActivitySnapshot activity, IReadOnlyList<SteamOwnedGame>? owned = null)
    {
        _shown = activity;
        Apply(activity, owned is null ? null : new SteamOwnedResult(owned, Asked: true, Note: "the navigation profile"), null);
    }

    /// <summary>Back to Steam's own manifests after <see cref="Show"/>.</summary>
    public Task ShowReal()
    {
        _shown = null;
        return RefreshAsync();
    }

    private volatile SteamActivitySnapshot? _shown;

    private static bool Same(SteamActivitySnapshot a, SteamActivitySnapshot b) =>
        a.Downloads.Count == b.Downloads.Count && a.Downloads.Zip(b.Downloads).All(p => p.First == p.Second)
        && a.UpdatesPending.SetEquals(b.UpdatesPending) && a.Known.SetEquals(b.Known);

    /// <summary>The same downloads in the same order and states, the same updates waiting and apps known: only the byte counts moved.</summary>
    internal static bool SameButProgress(SteamActivitySnapshot a, SteamActivitySnapshot b) =>
        a.Downloads.Count == b.Downloads.Count
        && a.Downloads.Zip(b.Downloads).All(p => p.First.AppId == p.Second.AppId && p.First.Name == p.Second.Name && p.First.Activity == p.Second.Activity)
        && a.UpdatesPending.SetEquals(b.UpdatesPending) && a.Known.SetEquals(b.Known);

    /// <summary>Hands the install to Steam (steam://install/&lt;appid&gt;); logged before and after.</summary>
    public bool Install(Game game) => SteamInstall.Request(_client, game, _log);
}
