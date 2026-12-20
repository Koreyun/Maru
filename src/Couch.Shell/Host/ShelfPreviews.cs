using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.VisualTree;
using Couch.Core.Logging;
using Couch.Core.Previews;
using Couch.Core.Settings;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Couch.Media.Previews;
using Couch.Shell.Design.Controls;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The ambient previews for the whole shell: one
/// <see cref="ShelfPreview"/> per shelf, what the rules need to know about where the shell is,
/// and where each item's trailer comes from (a Steam game: SteamPreviewClips; a film: its own
/// "-trailer" file, Media Trailers). Off where <see cref="Current"/> is null: tests, screenshots
/// and the gallery never start one by themselves. ShellHost.Start installs it.
/// </summary>
public sealed class ShelfPreviews
{
    private readonly ShellHost? _host;
    private readonly Func<CouchSettings> _settings;
    private readonly Func<IPreviewSource> _sources;
    private readonly SteamPreviewClips? _steam;
    private readonly ILogger _log;
    private readonly ConditionalWeakTable<TopShelf, ShelfPreview> _shelves = new();

    public ShelfPreviews(ShellHost? host, Func<CouchSettings> settings, Func<IPreviewSource> sources, SteamPreviewClips? steam, ILogger log)
    {
        _host = host;
        // settings.json is read again at most every few seconds, not on every look (a tick is every half second while one plays).
        CouchSettings? cached = null;
        long readAt = 0;
        _settings = () =>
        {
            long now = Environment.TickCount64;
            if (cached is null || now - readAt > 3000) { cached = settings(); readAt = now; }
            return cached;
        };
        _sources = sources;
        _steam = steam;
        _log = log;
        // Any press stops the preview playing (the move it makes is answered first).
        if (host is not null) host.ActionDispatched += (_, _) => Pressed();
    }

    /// <summary>
    /// Installs the shell's previews: a second, small mpv per preview, Steam
    /// trailers cached under cache\previews within PreviewCacheMb, settings from settings.json.
    /// <paramref name="synthetic"/> (the navigation profile without libmpv): made-up frames, nothing read or downloaded.
    /// </summary>
    public static ShelfPreviews Install(ShellHost host, Func<CouchSettings> settings, ILogger log, bool synthetic = false, TimeSpan? settle = null)
    {
        SteamPreviewClips? steam = null;
        Func<IPreviewSource> sources;
        if (synthetic) sources = () => new SyntheticPreviewSource();
        else
        {
            sources = () => new MpvPreviewSource(() => Couch.Media.Playback.Mpv.LibMpv.Create(), log);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            {
                var paths = Couch.Platform.Windows.WindowsAppPaths.Create();
                var s = settings();
                var cache = new PreviewCache(PreviewCache.DefaultDirectory(paths), (long)Math.Max(50, s.PreviewCacheMb) * 1024 * 1024);
                var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName);
                steam = new SteamPreviewClips(http, new SteamStoreCache(SteamStoreCache.DefaultDirectory(paths)), cache, log);
                _ = Task.Run(() => { foreach (var gone in cache.Trim()) log.Line($"preview: removed {System.IO.Path.GetFileName(gone)} (over the {cache.BudgetBytes / 1048576} MB budget, setting PreviewCacheMb)"); });
            }
        }
        var s0 = settings();
        log.Line($"preview: ambient previews {(s0.Previews ? "on" : "off")} (setting Previews), {(s0.PreviewSound ? "with sound" : "muted")} (setting PreviewSound); start after focus rests {(settle ?? Couch.Core.Design.DesignTokens.Preview.Settle).TotalSeconds:0.#} s{(synthetic ? "; made-up frames (navigation profile)" : "")}");
        return Current = new ShelfPreviews(host, settings, sources, steam, log) { Settle = settle, Synthetic = synthetic };
    }

    /// <summary>The shell's previews; null (none) until ShellHost.Start installs them.</summary>
    public static ShelfPreviews? Current { get; set; }

    /// <summary>Made-up frames for every game (the navigation profile).</summary>
    public bool Synthetic { get; init; }

    /// <summary>The settle before a preview starts.</summary>
    public TimeSpan? Settle { get; init; }

    /// <summary>The preview for a shelf (made on first use).</summary>
    public ShelfPreview For(TopShelf shelf) => _shelves.GetValue(shelf, s => new ShelfPreview(s, Where, _sources, () => _settings().PreviewSound, _log, settle: Settle));

    /// <summary>A press anywhere: every shelf's preview stops.</summary>
    public void Pressed()
    {
        foreach (var (_, preview) in _shelves) preview.Pressed();
    }

    /// <summary>Where the shelf is, for the rules: the settings, the screensaver, what covers the page, compact or full.</summary>
    public PreviewWhere Where(TopShelf shelf)
    {
        var s = _settings();
        bool screensaver = _host?.ArtMode.State.Showing == true;
        bool inFront = _host is null || (_host.Window.IsActive && !_host.Frame.HasOverlay && !_host.QuickMenu.IsOpen
            && _host.Frame.CurrentPage is { } page && (ReferenceEquals(page, shelf) || page.IsVisualAncestorOf(shelf)));
        return new PreviewWhere(s.Previews, Design.ShellAccessibility.Current.ReduceMotion || s.ReduceMotion, screensaver, inFront, !shelf.Compact);
    }

    /// <summary>A game's preview: Steam games only (the store's trailers); null for the rest.</summary>
    public PreviewSubject? Game(Game game)
    {
        // The navigation profile's made-up frames: every game has one, and nothing is read.
        if (Synthetic) return new PreviewSubject("game:" + game.Id, _ => Task.FromResult<string?>("synthetic"));
        if (_steam is not { } steam || game.Store != GameStore.Steam || string.IsNullOrWhiteSpace(game.StoreId) || !game.StoreId.All(char.IsAsciiDigit)) return null;
        string appId = game.StoreId;
        return new PreviewSubject(SteamPreviewClips.KeyFor(appId), ct =>
        {
            // Downloads only with Steam store details on: the privacy statement lists trailers under it.
            var s = _settings();
            return steam.ClipFor(appId, online: s.Previews && s.UseSteamStoreMetadata, ct);
        });
    }

    /// <summary>A film's preview: its own "-trailer" file beside it (read off the interface thread; never downloaded).</summary>
    public static PreviewSubject Film(long filmId, System.Collections.Generic.IReadOnlyList<string> filmPaths) =>
        new("film:" + filmId, ct => Task.Run(() => Couch.Media.Playback.Trailers.Find(filmPaths, Couch.Media.Playback.Trailers.OnDisk), ct));
}
