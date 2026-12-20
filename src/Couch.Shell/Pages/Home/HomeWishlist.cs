using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Browse;
using Couch.Core.Logging;
using Couch.Library.Import;
using Serilog;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// Home's "Out this week" row: the Steam wishlist games
/// out within a week either way (Core OutThisWeek), each with its wide store picture kept on this
/// PC. Everything is read off the interface thread: the copy kept on disk (SteamWishlistCache),
/// Steam only when that is older than six hours, and a picture only for a game the row shows and
/// only once. Home is told (<see cref="Changed"/>) only when the row's games or words change, so
/// tonight, with nothing out, Home is never built again for it. A tile says where to find the game
/// (a notice): steam://store opens Steam's desktop store window, which on the TV lands behind Maru
/// or in front of it with no way back on the controller, and Big Picture has no store address of its
/// own that Maru could open and come back from.
/// </summary>
public sealed class HomeWishlist
{
    private readonly Func<string?> _steamId;
    private readonly Func<string, CancellationToken, Task<SteamWishlistResult>> _read;
    private readonly SteamWishlistCache? _cache;
    private readonly Func<string, string, CancellationToken, Task<bool>> _download;
    private readonly string? _artDirectory;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<DateTime, DateTime> _toLocal;
    private readonly Action<Action> _post;
    private readonly Action<string> _notice;
    private readonly ILogger _log;
    private int _running;

    /// <param name="steamId">The Steam ID to ask for (keys.dat, else loginusers.vdf), or null: no row. Called off the interface thread.</param>
    /// <param name="read">Asks Steam for that account's wishlist (Library SteamWishlist).</param>
    /// <param name="download">Saves a picture's address to a file; false when it could not.</param>
    /// <param name="post">Runs on the interface thread.</param>
    /// <param name="notice">Shows a line as a notice (the frame's toast).</param>
    public HomeWishlist(Func<string?> steamId, Func<string, CancellationToken, Task<SteamWishlistResult>> read, SteamWishlistCache? cache,
        Func<string, string, CancellationToken, Task<bool>> download, string? artDirectory, Func<DateTime> utcNow, Func<DateTime, DateTime> toLocal,
        Action<Action> post, Action<string> notice, ILogger log)
    {
        _steamId = steamId;
        _read = read;
        _cache = cache;
        _download = download;
        _artDirectory = artDirectory;
        _utcNow = utcNow;
        _toLocal = toLocal;
        _post = post;
        _notice = notice;
        _log = log;
    }

    /// <summary>No wishlist (pictures, most tests): the row never shows.</summary>
    public static HomeWishlist None() => new(() => null, (_, _) => Task.FromResult(SteamWishlistResult.NotAsked("none")), null,
        (_, _, _) => Task.FromResult(false), null, () => DateTime.UtcNow, t => t.ToLocalTime(), a => a(), _ => { }, Serilog.Core.Logger.None);

    /// <summary>The games out this week, in the row's order; empty: no row.</summary>
    public IReadOnlyList<OutThisWeekPick> Picks { get; private set; } = [];

    /// <summary>Counts each change of <see cref="Picks"/>, so Home builds again only for one.</summary>
    public int Version { get; private set; }

    /// <summary>Raised on the interface thread when <see cref="Picks"/> changed.</summary>
    public event Action? Changed;

    /// <summary>The wide picture kept on this PC for a game of the row, or null (the tile shows its name only).</summary>
    public string? ArtFor(string appId)
    {
        if (_artDirectory is null) return null;
        string file = Path.Combine(_artDirectory, appId + ".jpg");
        return File.Exists(file) ? file : null;
    }

    /// <summary>What a pressed tile says: where the game is (nothing opens on the TV).</summary>
    public static string WhereToFind(OutThisWeekPick pick) => $"{pick.Game.Name} is on your Steam wishlist. Open it in Steam on the desk.";

    /// <summary>A tile pressed: the notice (<see cref="WhereToFind"/>).</summary>
    public void Open(OutThisWeekPick pick)
    {
        _log.Line($"home: Out this week: {pick.Game.Name} ({pick.Game.AppId}) pressed; a notice says where to find it");
        _notice(WhereToFind(pick));
    }

    /// <summary>
    /// When to look again: in an hour, or just after the next local midnight if that comes first,
    /// so "Out tomorrow" turns into "Out today" when the day does (the look itself reads the kept copy).
    /// </summary>
    public static TimeSpan NextLook(DateTime nowLocal)
    {
        var toMidnight = nowLocal.Date.AddDays(1) - nowLocal + TimeSpan.FromSeconds(5);
        return toMidnight < TimeSpan.FromHours(1) ? toMidnight : TimeSpan.FromHours(1);
    }

    /// <summary>Reads the row again off the interface thread (one at a time): the kept copy, Steam when it is due, the pictures the row needs.</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return Task.CompletedTask;
        return Task.Run(async () =>
        {
            try { await RefreshCore(ct).ConfigureAwait(false); }
            catch (Exception ex) { _log.Line($"home: Out this week could not be read ({ex.GetType().Name}: {ex.Message}); the row stays as it was"); }
            finally { Interlocked.Exchange(ref _running, 0); }
        }, CancellationToken.None);
    }

    private async Task RefreshCore(CancellationToken ct)
    {
        if (_steamId() is not { Length: > 0 } id) { Show([]); return; }
        var kept = _cache?.Load(id);
        IReadOnlyList<WishlistGame> games = kept?.Games ?? [];
        var now = _utcNow();
        if (SteamWishlistCache.Due(kept?.ReadUtc, now))
        {
            var r = await _read(id, ct).ConfigureAwait(false);
            if (r.Answered)
            {
                games = r.Games;
                try { _cache?.Save(id, games, now); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Line($"home: the wishlist could not be kept on disk ({ex.Message})"); }
            }
        }
        var picks = OutThisWeek.Pick(games, _toLocal(now));
        if (_artDirectory is not null)
            foreach (var p in picks)
            {
                if (p.Game.WideUrl is not { } url || ArtFor(p.Game.AppId) is not null) continue;
                Directory.CreateDirectory(_artDirectory);
                string file = Path.Combine(_artDirectory, p.Game.AppId + ".jpg");
                if (!await _download(url, file, ct).ConfigureAwait(false)) _log.Line($"home: Out this week: no picture for {p.Game.Name} ({p.Game.AppId})");
            }
        if (_artDirectory is not null)
        {
            // Only the row's pictures are needed: the rest go once the folder passes a few megabytes.
            var keep = picks.Select(p => Path.Combine(_artDirectory, p.Game.AppId + ".jpg")).ToList();
            var gone = Couch.Core.IO.FolderBudget.Trim(_artDirectory, ArtBudgetBytes, keep);
            if (gone.Count > 0) _log.Line($"home: Out this week: removed {gone.Count} pictures of games no longer in the row");
        }
        Show(picks);
    }

    private string _shown = "";

    /// <summary>How much the wishlist's pictures may take (a row holds at most ten).</summary>
    public const long ArtBudgetBytes = 20L * 1024 * 1024;

    private void Show(IReadOnlyList<OutThisWeekPick> picks) => _post(() =>
    {
        // With its picture or without: one that could not be fetched at first came and was never shown.
        string key = string.Join("|", picks.Select(p => p.Game.AppId + ":" + p.When + (ArtFor(p.Game.AppId) is null ? "" : ":art")));
        if (key == _shown) return;
        _shown = key;
        Picks = picks;
        Version++;
        _log.Line(picks.Count == 0 ? "home: Out this week: nothing within a week; no row"
            : $"home: Out this week: {string.Join(", ", picks.Select(p => $"{p.Game.Name} ({p.When})"))}");
        Changed?.Invoke();
    });

    /// <summary>
    /// A picture from Steam's image CDN to a file: only https from steamstatic.com, at most 4 MB,
    /// written beside it first and moved in, so a half-written picture is never shown.
    /// </summary>
    public static async Task<bool> DownloadAsync(System.Net.Http.HttpClient http, string url, string file, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            using var response = await http.GetAsync(u, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 4 << 20) return false;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > 4 << 20) return false;
            string temp = file + ".part";
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
