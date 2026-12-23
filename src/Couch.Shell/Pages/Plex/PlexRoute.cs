using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Media.Plex;
using Couch.Shell.Host;
using Couch.Shell.Pages.Media;
using Serilog;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// Plex in the shell: route <see cref="Key"/> opens a server's films and shows (the argument is
/// its machine id) on the very Watch page the media folders use, and <see cref="SignInKey"/>
/// opens the sign-in. Each server gets a media side of its own (<see cref="MediaShell"/> over a
/// <see cref="PlexLibrary"/>), made the first time it is opened and kept while the shell runs.
/// </summary>
public static class PlexRoute
{
    public const string Key = "plex";
    public const string SignInKey = "plex/sign-in";

    /// <summary>The name everywhere words point here: the sign-in page's title, Settings' button.</summary>
    public const string Name = "Plex";

    // plex.tv and the servers: one client for the account, its sign-in and the pictures.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly Dictionary<string, (MediaShell Shell, PlexLibrary Library)> Shells = new(StringComparer.Ordinal);

    // One library per server and sign-in, shared by Watch (CombinedMediaLibrary) and the server's own page.
    private static readonly PlexLibraryKeeper Kept = NewKeeper();

    private static PlexLibraryKeeper NewKeeper()
    {
        var keeper = new PlexLibraryKeeper();
        // A server's page built on a library let go is built again on the next visit.
        keeper.Dropped += id => Dispatcher.UIThread.Post(() =>
        {
            if (Shells.TryGetValue(id, out var built) && !ReferenceEquals(Kept.Find(id), built.Library)) Shells.Remove(id);
        });
        return keeper;
    }

    public static void Register(ShellRoutes routes)
    {
        routes.Add(SignInKey, (host, _) => SignInPage(host));
        routes.Add(Key, (host, arg) => arg is string machineId && Account(host).Servers.FirstOrDefault(s => s.MachineId == machineId) is { } server
            ? new WatchPage(For(host, server))
            : SignInPage(host));
        // The servers are read once the shell is up, when a sign-in is kept, for the Watch page's Plex row.
        Dispatcher.UIThread.Post(() =>
        {
            if (ShellHost.Current is not { } host) return;
            var account = Account(host);
            if (account.SignedIn) _ = account.RefreshAsync();
            // Read again now and then, so a film watched in another Plex app moves in Continue watching,
            // but only at a moment that disturbs nothing (PlexReadSchedule).
            var look = new DispatcherTimer { Interval = LookEvery };
            look.Tick += (_, _) => Look(account, host);
            look.Start();
        }, DispatcherPriority.Background);
    }

    private static PlexSignInPage SignInPage(ShellHost host) => new(Account(host), server => host.Navigate(Key, server.MachineId));

    /// <summary>The Plex account for this shell, made the first time it is needed.</summary>
    public static PlexAccount Account(ShellHost host)
    {
        if (PlexAccount.Current is { } existing) return existing;
        var keys = Settings.ApiKeyAccess.Store();
        var account = new PlexAccount(keys, Http, Settings.AboutInfo.Version(), a => Dispatcher.UIThread.Post(a), host.Log);
        PlexAccount.Current = account;
        // The Watch page's Plex row follows the servers, and each server's films and shows are read
        // for Watch's own rows (PlexInWatch) once plex.tv has said which servers there are.
        account.Changed += () =>
        {
            // Signed out, or another sign-in: the last one's libraries (films, play states, the
            // servers' tokens for it) are let go, and the lists kept for next time removed.
            if (!account.SignedIn)
            {
                Kept.KeepOnly([], host.Log);
                ForgetLists(host.Log);
            }
            else if (!account.Refreshing && account.Problem is null) Kept.KeepOnly(account.Servers, host.Log);
            MediaChanges.Shared.Changed("plex servers");
            if (account.Refreshing) return;
            // The servers' addresses are new: one that did not answer is asked again without the wait.
            foreach (var library in Kept.All)
                if (!library.IsLoading && library.LastReadFailed) library.AskedUtc = null;
            LoadAll(account, host);
        };
        return account;
    }

    /// <summary>The library of one server, made the first time it is asked for.</summary>
    public static PlexLibrary Library(PlexAccount account, PlexServer server, ILogger log)
    {
        return Kept.Get(server, () =>
        {
            string folder = PlexFolder;
            if (!_logosReady)
            {
                // The titles' logos, kept beside the servers' lists; Watch builds again as they come.
                _logosReady = true;
                PlexLogos.Shared = new PlexLogos(System.IO.Path.Combine(folder, "logos.json"));
                PlexLogos.Shared.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => Couch.Shell.Pages.Media.MediaChanges.Shared.Changed("plex logos"));
            }
            return new PlexLibrary(account, server, log, watchlistFile: System.IO.Path.Combine(folder, $"watchlist-{Safe(server.MachineId)}.json"),
                snapshotFile: System.IO.Path.Combine(folder, $"library-{Safe(server.MachineId)}.json"));
        }, log);
    }

    private static bool _logosReady;

    private static string PlexFolder => System.IO.Path.Combine(Couch.Platform.Windows.WindowsAppPaths.Create().DataDirectory, "plex");

    /// <summary>Signed out: the servers' lists kept for a quick start (library-*.json) are removed. Each also says whose it is (PlexLibrary.AccessTag).</summary>
    private static void ForgetLists(ILogger log)
    {
        try
        {
            if (!System.IO.Directory.Exists(PlexFolder)) return;
            int n = 0;
            foreach (var file in System.IO.Directory.EnumerateFiles(PlexFolder, "library-*.json")) { System.IO.File.Delete(file); n++; }
            if (n > 0) log.Line($"plex: signed out; {n} server list(s) kept for next time removed");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            log.Warn($"plex: the servers' lists kept for next time could not be removed ({ex.Message}); another sign-in still never sees them");
        }
    }

    /// <summary>
    /// The servers' libraries that have been read, the account's own servers first, for Watch's
    /// rows; none while signed out (a server dropped from the account drops out too).
    /// </summary>
    public static IReadOnlyList<PlexLibrary> Loaded()
    {
        if (PlexAccount.Current is not { SignedIn: true } account) return [];
        var servers = account.Servers;
        var loaded = new List<PlexLibrary>();
        foreach (var server in servers)
            if (Kept.Find(server.MachineId) is { HasData: true } library && PlexLibraryKeeper.SameSignIn(library.Server, server)) loaded.Add(library);
        return loaded;
    }

    /// <summary>How often the shell looks whether a read is due and nothing is disturbed by it.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

    private static readonly PlexReadRules Rules = PlexReadRules.Default;

    /// <summary>How long a server that did not answer, or refused, is left alone.</summary>
    public static TimeSpan RetryAfter => Rules.RetryAfter;

    // On the interface thread only: the reads running, what each waits for (logged once per reason),
    // and when plex.tv was last asked for a server that cannot be reached.
    private static readonly Dictionary<PlexLibrary, System.Threading.CancellationTokenSource> Reading = [];
    private static readonly Dictionary<PlexLibrary, string> Waiting = [];
    private static DateTime _accountLooked = DateTime.UtcNow;

    private static PlexReadConditions Conditions(ShellHost host, PlexLibrary? library)
    {
        var at = host.ArtWhere();
        return new PlexReadConditions
        {
            HasList = library?.HasData == true,
            LoadedUtc = library?.LoadedUtc,
            AskedUtc = library?.AskedUtc,
            VideoOnScreen = at.VideoOnScreen,
            GameRunning = at.GameRunning,
            SinceLastInput = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - Input.InputRouter.LastInputTick)),
        };
    }

    private static void Look(PlexAccount account, ShellHost host)
    {
        // A video or a game opened during a read: the read gives way, and is made again later.
        if (Reading.Count > 0 && PlexReadSchedule.Disturbs(Conditions(host, null)) is { } why)
            foreach (var (library, stop) in Reading)
                if (library.HasData && !stop.IsCancellationRequested)
                {
                    host.Log.Line($"plex: {library.Server.Name}: reading its list stopped ({why}); read again later");
                    stop.Cancel();
                }
        // A server at none of its addresses may have a new one, which only plex.tv knows.
        if ((account.NeedsLook || account.SignedIn && !account.Refreshing && Kept.All.Any(l => l.Unreachable))
            && DateTime.UtcNow - _accountLooked >= RetryAfter)
        {
            var now = Conditions(host, null);
            if (PlexReadSchedule.Disturbs(now) is null && now.SinceLastInput >= Rules.IdleAfter)
            {
                _accountLooked = DateTime.UtcNow;
                _ = account.RefreshAsync();
                return;
            }
        }
        if (!account.Refreshing) LoadAll(account, host);
    }

    /// <summary>
    /// Every server's films and shows: last time's list at once, and the server's own when it is
    /// due and disturbs nothing (<see cref="PlexReadSchedule"/>). Watch builds again after each.
    /// </summary>
    private static void LoadAll(PlexAccount account, ShellHost host)
    {
        if (!account.SignedIn) return;
        var log = host.Log;
        foreach (var server in account.Servers)
        {
            var library = Library(account, server, log);
            if (library.IsLoading || Reading.ContainsKey(library)) continue;
            if (!library.RestoreTried)
            {
                // Last time's list first, so Continue watching has Plex's films at once.
                library.RestoreTried = true;
                var restoring = new System.Threading.CancellationTokenSource();
                Reading[library] = restoring;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    bool restored = library.Restore();
                    Dispatcher.UIThread.Post(() =>
                    {
                        Reading.Remove(library);
                        restoring.Dispose();
                        if (restored) MediaChanges.Shared.Changed("plex library restored");
                        LoadAll(account, host);
                    });
                });
                continue;
            }
            var verdict = PlexReadSchedule.Decide(Conditions(host, library), DateTime.UtcNow, Rules);
            if (!verdict.Read)
            {
                if (verdict.Due && Waiting.GetValueOrDefault(library) != verdict.Why)
                {
                    Waiting[library] = verdict.Why;
                    log.Line($"plex: {server.Name}: its list is due to be read again; waiting ({verdict.Why})");
                }
                continue;
            }
            Waiting.Remove(library);
            log.Line($"plex: {server.Name}: reading its list ({verdict.Why})");
            library.AskedUtc = DateTime.UtcNow;
            var stop = new System.Threading.CancellationTokenSource();
            Reading[library] = stop;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                bool read = false;
                try
                {
                    await library.LoadAsync(stop.Token).ConfigureAwait(false);
                    read = true;
                }
                catch (Exception) when (stop.IsCancellationRequested) { } // said in Look
                catch (Exception ex) { log.Warn($"plex: {server.Name} is left out of Watch for now ({ex.GetType().Name})"); }
                Dispatcher.UIThread.Post(() =>
                {
                    Reading.Remove(library);
                    // Stopped, not failed: the next quiet moment reads it, with no wait.
                    if (!read && stop.IsCancellationRequested) library.AskedUtc = null;
                    stop.Dispose();
                    if (read) MediaChanges.Shared.Changed("plex library read");
                });
            });
        }
    }

    /// <summary>The player's Quality tab and stream addresses for every server's files.</summary>
    public static PlexStreams Streams { get; } = new(
        fileId => Kept.All.FirstOrDefault(l => l.HasFile(fileId)),
        System.IO.Path.Combine(Couch.Platform.Windows.WindowsAppPaths.Create().DataDirectory, "plex", "quality.txt"));

    /// <summary>A picture from any server's library (the artwork loader's Fetch for Watch).</summary>
    public static System.Threading.Tasks.Task<byte[]?> Picture(string source, System.Threading.CancellationToken ct)
    {
        if (PlexPlayback.ParseArt(source) is not { } art) return System.Threading.Tasks.Task.FromResult<byte[]?>(null);
        var library = Kept.Find(art.MachineId);
        return library?.Picture(source, ct) ?? System.Threading.Tasks.Task.FromResult<byte[]?>(null);
    }

    /// <summary>The token and identity headers for a file streamed from one of the servers, by its address; empty for any other.</summary>
    public static IReadOnlyList<string> HeadersFor(string path)
    {
        return Kept.All.FirstOrDefault(l => l.Client is { } c && path.StartsWith(c.Address.ToString().TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))?.PlayerHeaders() ?? [];
    }

    /// <summary>The media side for one server: its library, its own pictures, and the shell's player and settings.</summary>
    public static MediaShell For(ShellHost host, PlexServer server)
    {
        // Built on this sign-in's library: another sign-in's page is built again (PlexLibraryKeeper).
        if (Shells.TryGetValue(server.MachineId, out var kept) && PlexLibraryKeeper.SameSignIn(kept.Library.Server, server)) return kept.Shell;
        var local = MediaRoute.For(host);
        var log = host.Log;
        var account = Account(host);
        string folder = System.IO.Path.Combine(Couch.Platform.Windows.WindowsAppPaths.Create().DataDirectory, "plex");
        var library = Library(account, server, log);
        var scan = new BackgroundMediaScan([$"plex:{server.Name}"], (_, ct) => library.LoadAsync(ct), a => Dispatcher.UIThread.Post(a), log);
        var cache = new Couch.Media.Metadata.TmdbArtworkCache(System.IO.Path.Combine(folder, "artwork"), log);
        var artwork = new ArtworkLoader(log, null, 256L * 1024 * 1024, cache)
        {
            Fetch = (PlexPlayback.ArtScheme + "://" + server.MachineId + "/", library.Picture),
        };
        var shell = new MediaShell(MediaDatabase.OpenInMemory(log), library, scan, local.Players, artwork, log)
        {
            Remote = true,
            // Watch and Home show the same titles: what is watched here moves there.
            Changes = MediaChanges.Shared,
            Removals = local.Removals,
            RequestHeaders = HeadersFor,
            Streams = Streams,
            EmptyStates = state => Empty(state, server, library),
            Navigate = local.Navigate,
            GoBack = local.GoBack,
            OpenSettings = local.OpenSettings,
            ShowError = local.ShowError,
            Window = local.Window,
            SubtitleSize = local.SubtitleSize,
            SaveSubtitleSize = local.SaveSubtitleSize,
            Rules = local.Rules,
            // No intro finder here: it would read every episode's sound from the server.
            PlayerPreferences = () => local.PlayerPreferences() with { FindIntros = false },
            MoreSortOrders = local.MoreSortOrders,
            HideSpoilers = local.HideSpoilers,
            ShuffleShows = local.ShuffleShows,
            SaveNightMode = local.SaveNightMode,
            SaveVoiceBoost = local.SaveVoiceBoost,
            SaveUpmixStereo = local.SaveUpmixStereo,
            TvVolume = local.TvVolume,
            RefreshMatch = local.RefreshMatch,
            Quiet = local.Quiet,
            Profile = local.Profile,
            Watched = local.Watched,
            UtcNow = local.UtcNow,
        };
        Shells[server.MachineId] = (shell, library);
        host.Window.Closed += (_, _) => shell.Dispose();
        log.Line($"plex: opening {server}");
        scan.Start();
        return shell;
    }

    private static string Safe(string id) => new(id.Where(char.IsLetterOrDigit).Take(40).ToArray());

    /// <summary>The Watch page's words for a server with nothing to show yet.</summary>
    internal static EmptyState? Empty(MediaHomeState state, PlexServer server, PlexLibrary library) => state switch
    {
        MediaHomeState.Scanning => new("Opening " + server.Name, "Reading its films and shows. They appear here in a moment.", Design.Controls.NoticeKind.Busy),
        MediaHomeState.Empty when library.Problem is { } problem => new("Can't reach " + server.Name, problem, Design.Controls.NoticeKind.Error, EmptyAction.Back),
        MediaHomeState.Empty or MediaHomeState.NoFolders => new("Nothing to watch here", server.Name + " has no films or shows shared with this account.", Design.Controls.NoticeKind.Info, EmptyAction.Back),
        _ => null,
    };
}
