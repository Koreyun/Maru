using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Library.Windows;
using Couch.Platform.Windows;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// Registers the home screen, the Games space, the game grid and the game details page, and builds what they
/// share once per shell: the library (%LOCALAPPDATA%\Maru\library.db, scanned in the
/// background on first run), the artwork cache and the Play controller.
/// </summary>
public static class HomeRoutes
{
    private static readonly ConditionalWeakTable<ShellHost, GamesContext> Contexts = new();
    private static readonly ConditionalWeakTable<ShellHost, HomeStatus> Statuses = new();

    /// <summary>How often Home's status reads the network and the media folders again.</summary>
    public static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(5);

    /// <summary>The same look while the shell is not in front (nothing shows the note then).</summary>
    public static readonly TimeSpan StatusAwayInterval = TimeSpan.FromSeconds(60);

    public static void Register(ShellRoutes routes) => routes
        .Add(ShellRoutes.Home, (host, _) => new HomePage(For(host), StatusFor(host)))
        .Add(ShellRoutes.Games, (host, _) => new GamesSpacePage(For(host)))
        .Add(ShellRoutes.GameGrid, (host, arg) => new GameGridPage(For(host), arg as Couch.Library.Games.GameView))
        .Add(ShellRoutes.GameDetails, (host, arg) => new GameDetailsPage(For(host), arg as string ?? ""));

    public static GamesContext For(ShellHost host) => Contexts.GetValue(host, Create);

    /// <summary>
    /// Ondol, the TV's home screen, chose something of Maru's (Core Link/OndolLink): a game plays
    /// at once (its details page when it cannot), a film or episode resumes in the player where it
    /// stopped (the Continue row's own target), else Home. Logged.
    /// </summary>
    public static void OpenFromLink(ShellHost host, string kind, string id) => OpenFromLink(host, kind, id, waited: false);

    /// <summary>How long a film asked for by the TV waits for the media library to open in a shell that has just started.</summary>
    public static readonly TimeSpan LinkFilmWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The quiet card after a game (SessionBookends): how long, and the achievements and pictures
    /// that are new. The shell is already back when this runs; the files are read on a worker and
    /// the card shows when they are, so nothing waits for it.
    /// </summary>
    private static void ShowAfterPlay(ShellHost host, Game game, GameRunResult result)
    {
        if (result.PlayTime < SessionBookends.ShortestSession) return;
        var where = GameCaptureFolders.Current;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            (int Achievements, int Captures) found = (0, 0);
            try { found = SessionBookends.CountNew(game, result.LaunchedUtc, where); }
            catch (Exception ex) { host.Log.Warn($"games: counting what is new after {game.Name} failed ({ex.Message}); the card says the time only"); }
            if (SessionBookends.AfterPlay(game.Name, result.PlayTime, found.Achievements, found.Captures) is not { } card) return;
            Dispatcher.UIThread.Post(() =>
            {
                host.Log.Line($"games: after {game.Name}: {card}");
                host.Frame.ShowToast(card);
            });
        });
    }

    /// <summary>
    /// Home under what the TV asked for: the Home the shell opened with, not a second one on top.
    /// Pushing one left two Homes, so after the player the first B only took the top Home away
    /// (nothing visible) and the second asked "Return home?" (tonight's TV run, 2026-11-19).
    /// </summary>
    public static void ShowFirstHome(IShellNavigator shell)
    {
        var pages = shell.Frame.Pages.All;
        if (pages.Count > 0 && string.Equals(shell.RouteOf(pages[0]), ShellRoutes.Home, StringComparison.OrdinalIgnoreCase))
        {
            shell.Frame.CloseAllOverlays();
            shell.Frame.Pages.BackToRoot(); // nothing when Home is already the only page
            return;
        }
        shell.Navigate(ShellRoutes.Home);
    }

    private static void OpenFromLink(ShellHost host, string kind, string id, bool waited)
    {
        var ctx = For(host);
        // A shell started for this very request (couch mode from Ondol): the agent sends it as soon
        // as the shell connects, before the media library has opened (it opens right after Home's
        // first frame). Wait for it rather than give up on the film; the agent used to wait 1.5 s
        // blind instead, on every play from the TV.
        if (kind != "game" && !waited && ctx.Films() is null)
        {
            host.Log.Line($"link: the TV asked for {kind} {id} while the films are still opening; it opens with them");
            var changes = ctx.FilmChanges;
            bool done = false;
            void Go()
            {
                if (done) return;
                done = true;
                changes.Updated -= OnChanged;
                OpenFromLink(host, kind, id, waited: true);
            }
            void OnChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ctx.Films() is not null) Go(); });
            changes.Updated += OnChanged;
            Avalonia.Threading.DispatcherTimer.RunOnce(Go, LinkFilmWait);
            return;
        }
        // The TV asked again for what is already on (Ondol sent play twice, 2026-11-18): leave it
        // as it is. Reopening would restart the player and lose a pause.
        if (kind != "game" && long.TryParse(id, out long open) && host.Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage player && player.OpenFileId == open)
        {
            host.Log.Line($"link: the TV asked for {kind} {id}, which is already playing; left as it is");
            return;
        }
        if (kind == "game" && ctx.Play?.Current?.Id == id)
        {
            host.Log.Line($"link: the TV asked for game {id}, which is already running; left as it is");
            return;
        }
        ShowFirstHome(host);
        ShellStartup.Trip(ShellStartup.PickOpened);
        if (kind == "game")
        {
            var game = ctx.Library.Find(id);
            if (game is null) { host.Log.Line($"link: the TV asked for game {id}, which the library does not have; Home instead"); return; }
            if (ctx.Play is { IsPlaying: false } play && game.Installed && !game.Launch.IsEmpty)
            {
                host.Log.Line($"link: play {game.Id} for the TV");
                _ = play.PlayAsync(game);
            }
            else
            {
                host.Log.Line($"link: {game.Id} cannot start now (installed {game.Installed}, a game running {ctx.Play?.IsPlaying}); its details instead");
                ctx.Navigate(ShellRoutes.GameDetails, game.Id);
            }
            return;
        }
        if (!long.TryParse(id, out long fileId)) return;
        var films = ctx.Films();
        var item = films?.ContinueWatching().FirstOrDefault(f => f.Target is Media.Play p && p.Request.FileId == fileId);
        if (films is null || item is null) { host.Log.Line($"link: the TV asked for {kind} {id}, which is not in Continue watching; Home instead"); return; }
        host.Log.Line($"link: resume {kind} {id} for the TV");
        films.Open(item);
    }

    private static GamesContext Create(ShellHost host)
    {
        var log = host.Log;
        IGameLibrary library;
        IGameLibrary current = new InMemoryGameLibrary(); // the one in use: the saved library once it opens (Try again)
        Func<System.Threading.CancellationToken, LibraryScanResult>? scan = null;
        GamePlayController? play = null;
        SteamActivityState? steam = null;
        HomeWishlist? wishlist = null;
        string? unreadable = null;
        Func<IGameLibrary>? reopen = null;
        (CouchSettings Settings, LibraryScanOptions Scan)? keep = null;
        var images = new ArtworkImages();
        LazyScan? lazyScan = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            var paths = WindowsAppPaths.Create();
            library = OpenLibrary(paths, log, out unreadable);
            ShellStartup.Mark("games library opened");
            string dbPath = SqliteGameLibrary.DefaultPath(paths);
            reopen = () => new SqliteGameLibrary(dbPath, log);
            // Read only: store files and the registry in; nothing is started or changed.
            var load = new SettingsLoader(new PhysicalFileSystem(), paths).Load();
            var settings = load.Settings;
            // Decoded games pictures kept up to the named setting (logged; 0: no bound).
            images = ArtworkImages.From(settings);
            Design.ShellPerformance.ArtworkMemory = settings.ShellArtworkMemoryMb > 0 ? $"{settings.ShellArtworkMemoryMb} MB" : "no bound";
            log.Line($"artwork: decoded games pictures kept up to {Design.ShellPerformance.ArtworkMemory} (setting ShellArtworkMemoryMb)");
            // Stores plus the GameFolders setting (games installed outside any store).
            var scanOptions = LibraryScanOptions.From(load);
            // The scan with its online look (API keys, the details services) is made the first
            // time it is needed, off the interface thread, and once Home is drawn (below), never
            // before the first frame.
            current = library;
            lazyScan = new LazyScan(() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
                ? GameScanFactory.Create(paths, settings, scanOptions, () => current, log)
                : throw new PlatformNotSupportedException());
            scan = lazyScan.Run;
            var gameOptions = new ShellGameOptions { StepAsideWhileGameRuns = settings.ShellStepsAsideForGames };
            var runner = new GameRunner(new ShellGameLauncher(), new WindowsProcessWatcher(), new CurrentGameLibrary(() => current), new SystemClock(), GameExitOptions.From(settings), log);
            // Web apps ("webapp:" ids) run through the same controller, so they get the same hand-off (Pages/Apps).
            IGameRun run = new LibraryGameRun(runner);
            if (global::Couch.Shell.Pages.Apps.WebAppsShell.For(host).Run is { } webApps) run = new global::Couch.Shell.Pages.Apps.GameOrWebAppRun(run, webApps);
            play = new GamePlayController(run, new WindowPresence(host, images, gameOptions), host.SendToAgent,
                a => Dispatcher.UIThread.Post(a), gameOptions, log, askCover: m => AskCover(host, m));
            ShellStartup.Mark("games play ready");
            // What the library keeping itself up to date watches comes from the same options.
            keep = (settings, scanOptions);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && scanOptions.ImportSteam) steam = SteamFor(host, scanOptions, log);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && scanOptions.ImportSteam) wishlist = WishlistFor(paths, scanOptions, text => host.Frame.ShowToast(text), log);
            ShellStartup.Mark("games steam ready");
        }
        else library = new InMemoryGameLibrary();

        var state = new GameLibraryState(library, scan, () => DateTime.UtcNow, log, reopen);
        // FEATURE-RESEARCH item 20: the games as the profile in use sees them (a Kids profile's ratings, its own favourites).
        var profiles = global::Couch.Shell.Pages.Profiles.ProfilesShell.For(host);
        state.Profile = () => profiles.Scope;
        state.ProfileFavourite = profiles.SetFavourite;
        // Items 10 and 30: a game's own picture and sound around its run, and its saves backed up after.
        var titles = global::Couch.Shell.Pages.Profiles.TitleProfilesShell.For(host);
        GameSaves? saves = null;
        // Raised for real: the library's own notice says so, and the error screens use the same words.
        if (unreadable is not null) state.ReportUnreadable(unreadable);
        if (play is not null)
        {
            if (titles is not null)
            {
                play.BeforeLaunch = game => Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id)
                    ? titles.RestoreAsync($"{game.Name} is a web app")
                    : titles.ApplyAsync(Couch.Core.Profiles.TitleKeys.Game(game.Id), game.Name);
                play.AfterRun = (game, _) => titles.RestoreAsync($"{game.Name} ended");
            }
            saves = SavesFor(host, play, log);
            play.Finished += (game, result) =>
            {
                state.Reload(); // play time and last played changed
                // A web app says its own problem (WebAppsShell's toast); a game's error screen would offer Refresh library.
                if (!Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id)) ShowLaunchProblem(host, state, play, game, result);
                if (result.Launched && !Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id))
                {
                    profiles.Record(Couch.Core.Profiles.ProfileSession.Game, Couch.Core.Profiles.TitleKeys.Game(game.Id), result.LaunchedUtc, DateTime.UtcNow);
                    if (profiles.Scope.Profile.IsEveryone is false) state.Reload(); // its own last-played time
                }
                if (saves is not null) _ = saves.AfterPlayAsync(game, result.Launched, (text, kind) => host.Frame.ShowToast(text, kind));
                if (result.Launched && !Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id)) ShowAfterPlay(host, game, result);
            };
        }
        var ctx = new GamesContext
        {
            Library = state,
            Marks = MarksFor(library, log),
            Play = play,
            Navigate = (route, arg) => host.Navigate(route, arg),
            GoBack = () => host.Frame.GoBack(),
            SendToAgent = host.SendToAgent,
            Images = images,
            Covers = new Media.ArtworkLoader(log),
            // The media library starts on its own (MediaRoute); the Films row asks for it when Home builds.
            // Before it has opened, the films read ahead at start (HomeFilmsPreload), when ready.
            Films = () => Media.MediaShell.Current is { } media ? new MediaHomeFilms(media, () => host.Navigate(ShellRoutes.Media))
                : HomeFilmsPreload.Home(() => profiles.Scope, () => new MediaHomeFilms(Media.MediaShell.Current ?? Media.MediaRoute.For(host), () => host.Navigate(ShellRoutes.Media))),
            FilmChanges = Media.MediaChanges.Shared,
            // "Remove from Continue" is the profile in use's own (Everyone's in library.db as before).
            Continue = ContinueRemovals.For(library, log, profiles.Dismissals),
            // A Kids profile has no web apps (FEATURE-RESEARCH item 20).
            Apps = () => profiles.Scope.WebAppsHidden ? [] : global::Couch.Shell.Pages.Apps.WebAppsShell.For(host).HomeApps(),
            Profile = () => profiles.Scope,
            TitleProfiles = titles,
            Saves = saves,
            OpenApp = app => global::Couch.Shell.Pages.Apps.WebAppsShell.For(host).Open(app),
            Log = log,
            Views = ShellViews.Shared,
            Steam = steam,
            Wishlist = wishlist ?? HomeWishlist.None(),
        };
        state.Reopened += opened =>
        {
            current = opened;
            ctx.Marks.Use(opened);
            ctx.Continue.Use(opened, profiles.Dismissals);
        };
        // Another profile in use: its own Continue removals, its games, its films; every page builds again for it.
        profiles.Changed += () =>
        {
            ctx.Continue.Reload();
            state.Reload();
            Media.MediaChanges.Shared.Changed("the profile in use changed");
        };
        _ = state.LoadAsync();
        ShellStartup.Mark("games loaded");
        if (keep is { } k && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            // After Home's first frame: the library's own looks, the folder watchers and the
            // online look's set-up (the Edit page's art choices come from it) need not hold it up.
            ShellStartup.AfterFirstFrame(() =>
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) KeepUpToDate(host, state, play, k.Settings, k.Scan, steam);
                if (steam is not null) KeepSteamUpToDate(host, state, steam);
                if (wishlist is not null) KeepWishlistUpToDate(host, wishlist);
                if (lazyScan is { } lazy) System.Threading.Tasks.Task.Run(lazy.Prepare);
            });
        }
        return ctx;
    }

    /// <summary>
    /// Steam's downloads, updates and owned games for the Games space (FEATURE-RESEARCH item 19):
    /// the manifests read off the interface thread; the owned games from Steam's Web API only with
    /// the owner's key (keys.dat); Install handed to Steam, or only logged as a dry run in a test
    /// instance (MARU_INSTANCE) and a desk test, so a test never starts a download.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static SteamActivityState SteamFor(ShellHost host, LibraryScanOptions scanOptions, Serilog.ILogger log)
    {
        var files = new Couch.Library.Import.PhysicalLibraryFiles();
        var registry = new WindowsRegistryReader();
        var reader = new Couch.Library.Import.SteamActivityReader(files, registry, scanOptions.Steam);
        Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Couch.Library.Import.SteamOwnedResult>> owned = ct =>
        {
            // The keys are opened when the owned games are asked for (off the interface thread), not as Home is built.
            var keys = global::Couch.Shell.Pages.Settings.ApiKeyAccess.Store();
            if (keys.Get(Couch.Core.Secrets.ApiKeyNames.SteamWebApi) is not { } key)
                return System.Threading.Tasks.Task.FromResult(Couch.Library.Import.SteamOwnedResult.NotAsked("no Steam Web API key"));
            string? steamPath = new Couch.Library.Import.SteamImporter(files, registry, scanOptions.Steam).FindSteam();
            if (Couch.Library.Import.SteamOwnedGames.SteamIdFor(keys.Get(Couch.Core.Secrets.ApiKeyNames.SteamId), files, steamPath) is not { } id)
                return System.Threading.Tasks.Task.FromResult(Couch.Library.Import.SteamOwnedResult.NotAsked("no Steam ID"));
            return new Couch.Library.Import.SteamOwnedGames(SteamHttp.Value, key, id, log).GetAsync(ct);
        };
        bool dryRun = Couch.Core.TestInstance.Active || Environment.GetCommandLineArgs().Contains(ShellHost.DeskTestArg);
        Couch.Library.Import.ISteamClient client = dryRun ? new Couch.Library.Import.DryRunSteamClient(log) : new Couch.Library.Import.ShellSteamClient(log);
        log.Line($"steam: downloads and owned games for the Games space; install {(dryRun ? "is a dry run (test instance or desk test)" : "is handed to Steam")}");
        // The owned games' pictures from Steam's own library cache (no download): what the client already has.
        // Found on the first read (off the interface thread): looking for Steam reads the registry, which Home's first frame need not wait for.
        var localArt = new Lazy<Couch.Library.Artwork.SteamLocalArtwork>(() =>
            new Couch.Library.Artwork.SteamLocalArtwork(files, new Couch.Library.Import.SteamImporter(files, registry, scanOptions.Steam).FindSteam()));
        return new SteamActivityState(() => reader.Read(), owned, client, a => Dispatcher.UIThread.Post(a), log, artFor: id => localArt.Value.Find(id));
    }

    /// <summary>
    /// Home's Out this week (FEATURE-GAPS-2026-11-19, 10): the Steam wishlist, keyless, for the
    /// account keys.dat names, else the one Steam signed in last. Never in a test instance or a
    /// desk test (no call goes out from them). Nothing here runs before the first frame.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static HomeWishlist? WishlistFor(Couch.Core.IO.IAppPaths paths, LibraryScanOptions scanOptions, Action<string> notice, Serilog.ILogger log)
    {
        if (Couch.Core.TestInstance.Active || Environment.GetCommandLineArgs().Contains(ShellHost.DeskTestArg)) return null;
        var files = new Couch.Library.Import.PhysicalLibraryFiles();
        var registry = new WindowsRegistryReader();
        string? SteamId()
        {
            var keys = global::Couch.Shell.Pages.Settings.ApiKeyAccess.Store();
            string? steamPath = new Couch.Library.Import.SteamImporter(files, registry, scanOptions.Steam).FindSteam();
            return Couch.Library.Import.SteamOwnedGames.SteamIdFor(keys.Get(Couch.Core.Secrets.ApiKeyNames.SteamId), files, steamPath);
        }
        return new HomeWishlist(SteamId, (id, ct) => new Couch.Library.Import.SteamWishlist(SteamHttp.Value, id, log).GetAsync(ct),
            new Couch.Library.Import.SteamWishlistCache(new PhysicalFileSystem(), System.IO.Path.Combine(paths.DataDirectory, Couch.Library.Import.SteamWishlistCache.FileName)),
            (url, file, ct) => HomeWishlist.DownloadAsync(SteamHttp.Value, url, file, ct), System.IO.Path.Combine(paths.DataDirectory, "cache", "wishlist"),
            () => DateTime.UtcNow, t => t.ToLocalTime(), a => Dispatcher.UIThread.Post(a), notice, log);
    }

    /// <summary>
    /// The wishlist read once Home is drawn, then looked at every hour and just after local midnight
    /// (HomeWishlist.NextLook; Steam itself at most every six hours: SteamWishlistCache), so a new day's words follow.
    /// </summary>
    private static void KeepWishlistUpToDate(ShellHost host, HomeWishlist wishlist)
    {
        _ = wishlist.RefreshAsync();
        var look = new DispatcherTimer(DispatcherPriority.Background) { Interval = HomeWishlist.NextLook(DateTime.Now) };
        look.Tick += (_, _) =>
        {
            _ = wishlist.RefreshAsync();
            look.Interval = HomeWishlist.NextLook(DateTime.Now);
        };
        look.Start();
        host.Window.Closed += (_, _) => look.Stop();
    }

    /// <summary>
    /// Save backups through Ludusavi (FEATURE-RESEARCH item 30): ludusavi.exe looked for on every
    /// use (the LudusaviPath setting, PATH, the package managers' places), never run while a game
    /// runs; in a test instance or a desk test it is never run at all (only logged as missing).
    /// </summary>
    private static GameSaves SavesFor(ShellHost host, GamePlayController play, Serilog.ILogger log)
    {
        CouchSettings Settings() => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load();
        bool never = Couch.Core.TestInstance.Active || Environment.GetCommandLineArgs().Contains(ShellHost.DeskTestArg);
        string? Exe()
        {
            if (never) return null;
            var candidates = Couch.Core.Saves.LudusaviFinder.Candidates(Settings().LudusaviPath, Environment.GetEnvironmentVariable("PATH"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            return Couch.Core.Saves.LudusaviFinder.Find(candidates, System.IO.File.Exists);
        }
        if (never) log.Line("saves: Ludusavi is never run from a test instance or a desk test");
        Couch.Core.Saves.ILudusaviRunner runner = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? new Couch.Platform.Windows.Saves.LudusaviProcess() : new NoLudusavi();
        var backups = new Couch.Core.Saves.SaveBackups(runner, Exe, () => play.IsPlaying, log);
        return new GameSaves(backups, () => Settings().BackUpSavesAfterPlay, () => TimeZoneInfo.Local, log);
    }

    private sealed class NoLudusavi : Couch.Core.Saves.ILudusaviRunner
    {
        public System.Threading.Tasks.Task<Couch.Core.Saves.LudusaviRun> RunAsync(string exe, IReadOnlyList<string> arguments, System.Threading.CancellationToken cancel) =>
            System.Threading.Tasks.Task.FromResult(Couch.Core.Saves.LudusaviRun.Failed("not on Windows"));
    }

    private static readonly Lazy<System.Net.Http.HttpClient> SteamHttp =new(() => new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) });

    /// <summary>
    /// Reads Steam's manifests on start, after each look at the games (Steam's files changed:
    /// the watcher already sees appmanifest writes), and every few seconds while something
    /// downloads, so the progress moves; a finished download joins the library by the games'
    /// own look. One timer, stopped while nothing downloads.
    /// </summary>
    private static void KeepSteamUpToDate(ShellHost host, GameLibraryState state, SteamActivityState steam)
    {
        var poll = WaitingTimer.Every(TimeSpan.FromSeconds(5), DispatcherPriority.Background, () => _ = steam.RefreshAsync());
        bool wasBusy = false;
        steam.Changed += () =>
        {
            bool busy = steam.Activity.Busy;
            if (busy) poll.Start(); else poll.Stop();
            // A download that finished: look at the games now rather than at the watcher's next quiet spell.
            if (wasBusy && !busy) { host.Log.Line("steam: downloads finished; looking at the games"); _ = state.RefreshInBackgroundAsync(); }
            wasBusy = busy;
        };
        state.UpdatedInBackground += summary => { _ = steam.RefreshAsync(); };
        host.Window.Closed += (_, _) => poll.Stop();
        _ = steam.RefreshAsync(askOwned: true);
    }

    /// <summary>The games scan, made on first use (on the thread that first runs it, never the interface thread), then kept.</summary>
    private sealed class LazyScan(Func<Func<System.Threading.CancellationToken, LibraryScanResult>> make)
    {
        private readonly Lazy<Func<System.Threading.CancellationToken, LibraryScanResult>> _scan = new(make, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

        public LibraryScanResult Run(System.Threading.CancellationToken cancel) => _scan.Value(cancel);

        public void Prepare()
        {
            try { _ = _scan.Value; }
            catch (Exception) { /* the scan says so when it runs */ }
        }
    }

    private static GameMarksState MarksFor(IGameLibrary library, Serilog.ILogger log)
    {
        var marks = GameMarksState.For(library, log);
        ShellStartup.Mark("games marks read");
        return marks;
    }

    /// <summary>
    /// The library keeps itself up to date (LibraryKeeper): a look on start, once the saved
    /// library is on screen; on coming to the front; after Steam's files, the GameFolders or the
    /// MediaFolders change; and by the backstop. Never during play. Not in the navigation profile,
    /// whose frames must not share the PC with a scan.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static void KeepUpToDate(ShellHost host, GameLibraryState state, GamePlayController? play, CouchSettings settings, LibraryScanOptions scanOptions, SteamActivityState? steam = null)
    {
        var log = host.Log;
        if (Couch.Shell.Capture.NavProfile.FileFrom(Environment.GetCommandLineArgs()) is not null)
        {
            log.Line("library: not keeping itself up to date during the navigation profile");
            return;
        }
        var timings = Couch.Core.Browse.RefreshTimings.From(settings);
        var watcher = timings.WatchFolders ? new Couch.Platform.Windows.IO.FolderChangeWatcher(log) : null;
        var keeper = new LibraryKeeper(timings, state, () => Media.MediaShell.Current,
            () => play?.IsPlaying == true || LibraryKeeper.FilmPlaying(host.Frame),
            text =>
            {
                log.Line($"library: toast \"{text}\"");
                host.Frame.ShowToast(text);
            }, log, watcher);

        // What to watch: Steam's libraries and the GameFolders (read off the interface thread: the
        // registry, libraryfolders.vdf), again after each look at the games (a library added in
        // Steam), and the MediaFolders.
        void WatchGames() => System.Threading.Tasks.Task.Run(() =>
                LibraryWatchFolders.ForGames(new Couch.Library.Import.PhysicalLibraryFiles(), new WindowsRegistryReader(), scanOptions))
            .ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) Dispatcher.UIThread.Post(() => keeper.Watch(Couch.Core.Browse.LibraryPart.Games, t.Result));
                else log.Warn($"library: the game folders to watch could not be read: {t.Exception?.GetBaseException().Message}");
            }, System.Threading.Tasks.TaskScheduler.Default);
        if (timings.WatchFolders)
        {
            WatchGames();
            var shares = new Couch.Platform.Windows.Shares.WindowsNetworkShares(log);
            keeper.Watch(Couch.Core.Browse.LibraryPart.Films, LibraryKeeper.FilmFolders(settings, shares.IsNetworkDrive));
            // Network shares are not watched (WatchSharesByTimer): a look on their own timer instead.
            keeper.Auto.PollEvery(Couch.Core.Browse.LibraryPart.Films, LibraryKeeper.ShareLook(settings, shares.IsNetworkDrive));
            keeper.Auto.Looked += (part, _) => { if (part == Couch.Core.Browse.LibraryPart.Games) WatchGames(); };
            // Steam's manifests changed (a download started, moved on or ended): the Downloads row reads them again.
            keeper.Auto.Looked += (part, reason) => { if (part == Couch.Core.Browse.LibraryPart.Games && steam is not null) _ = steam.RefreshAsync(); };
        }

        host.AgentMessage += m => { if (m is Couch.Core.Ipc.ShowYourself) keeper.CameForward("a new couch session"); };
        host.Window.Activated += (_, _) => keeper.CameForward("the window came to the front");
        if (play is not null) play.Finished += (_, _) => keeper.Check();
        host.Frame.Changed += keeper.Check;
        host.Window.Closed += (_, _) => keeper.Dispose();
        // After the saved library is on screen (LoadAsync showed it first; a first scan, if one runs, is joined).
        Dispatcher.UIThread.Post(() =>
        {
            ShellStartup.Mark("library keeper started");
            keeper.Started();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// A game that did not start gets its error screen (CouchErrors' words), never a silent
    /// return: the game's files are gone (Refresh library), or it did not open (Try again).
    /// </summary>
    private static void ShowLaunchProblem(ShellHost host, GameLibraryState state, GamePlayController play, Game game, GameRunResult result)
    {
        if (HomeStatus.LaunchProblem(game, result, System.IO.File.Exists) is not { } kind) return;
        host.Log.Line($"games: {game.Name} did not start: {kind}");
        var settings = global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host);
        host.Frame.Push(settings.ErrorPage(kind, game.Name, () =>
        {
            host.Frame.GoBack();
            bool missing = kind == Couch.Core.Support.CouchErrorKind.GameMissing;
            host.Log.Line(missing ? "games: refresh the library after a missing game" : $"games: try {game.Name} again");
            if (missing) _ = state.RefreshAsync();
            else _ = play.PlayAsync(game);
        }));
    }

    /// <summary>Home's quiet note: the link to the background part, the network, the media folders (one per shell).</summary>
    public static HomeStatus StatusFor(ShellHost host) => Statuses.GetValue(host, CreateStatus);

    private static HomeStatus CreateStatus(ShellHost host)
    {
        var args = Environment.GetCommandLineArgs();
        // The shell has a link only when it is not a desk test or the setup window (ShellHost.Start).
        bool expected = !args.Contains(ShellHost.DeskTestArg) && !global::Couch.Shell.Pages.Settings.SettingsRoutes.IsSetupWindow(args);
        // Whether the PC is online, as last read off the interface thread: Windows' answer walks
        // every network adapter (about 7 ms on the desk PC), which held up a frame every 5 s.
        bool online = true;
        var status = new HomeStatus(expected, () => DateTime.UtcNow)
        {
            Online = () => online,
            DetailsUnreachable = () => Media.MediaShell.Current?.Scan.DetailsUnreachable == true || GameScanFactory.DetailsUnreachable,
        };
        host.Log.Line($"home: status watch started (background link {(expected ? "expected" : "not expected here")})");
        host.AgentConnectionChanged += up =>
        {
            host.Log.Line($"home: background link {(up ? "up" : "down")}");
            status.AgentLink(up);
        };
        string[] folders = [];
        var shareWait = TimeSpan.FromSeconds(10);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            try
            {
                var loaded = new SettingsLoader(new PhysicalFileSystem(), WindowsAppPaths.Create()).Load().Settings;
                folders = loaded.MediaFolders;
                shareWait = TimeSpan.FromSeconds(Math.Max(1, loaded.ShareTimeoutSeconds));
            }
            catch (Exception ex) { host.Log.Warn($"home: media folders could not be read for the status ({ex.Message})"); }
        }
        // A network share that does not answer within ShareTimeoutSeconds counts as not connected (Core ShareProbe).
        bool Reachable(string f) => Couch.Core.Shares.ShareRules.IsShare(f)
            ? Couch.Core.Shares.ShareProbe.Check(f, System.IO.Directory.Exists, shareWait) == Couch.Core.Shares.ShareState.Reachable
            : System.IO.Directory.Exists(f);
        bool checking = false;
        IReadOnlyList<string> lastMissing = [];
        void Check()
        {
            status.Recheck();
            if (checking) return;
            checking = true;
            // A network share that is down can take seconds to answer, and the network's state
            // walks every adapter: never on the interface thread.
            System.Threading.Tasks.Task.Run(() => (Online: System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(),
                    Missing: (IReadOnlyList<string>)[.. folders.Where(f => !string.IsNullOrWhiteSpace(f) && !Reachable(f))]))
                .ContinueWith(t => Dispatcher.UIThread.Post(() =>
                {
                    checking = false;
                    if (t.IsCompletedSuccessfully) online = t.Result.Online;
                    IReadOnlyList<string> missing = t.IsCompletedSuccessfully ? t.Result.Missing : [];
                    if (!missing.SequenceEqual(lastMissing, StringComparer.OrdinalIgnoreCase))
                        host.Log.Line($"home: media folders not connected: {(missing.Count == 0 ? "none" : string.Join("; ", missing))}");
                    lastMissing = missing;
                    status.FoldersChecked(missing);
                }), System.Threading.Tasks.TaskScheduler.Default);
        }
        // Every 5 s while the shell is in front (Home's note can show); every minute while it is not
        // (a game has the TV, the shell is hidden): the media folders on a network share were asked
        // every 5 s all through a game. Coming to the front looks at once.
        var timer = new DispatcherTimer(host.Window.IsActive ? StatusInterval : StatusAwayInterval, DispatcherPriority.Background, (_, _) => Check());
        timer.Start();
        host.Window.Activated += (_, _) =>
        {
            if (timer.Interval == StatusInterval) return;
            timer.Interval = StatusInterval;
            Check();
        };
        host.Window.Deactivated += (_, _) => timer.Interval = StatusAwayInterval;
        host.Window.Closed += (_, _) => timer.Stop();
        Check();
        return status;
    }

    private static IGameLibrary OpenLibrary(IAppPaths paths, Serilog.ILogger log, out string? problem)
    {
        problem = null;
        string path = SqliteGameLibrary.DefaultPath(paths);
        try
        {
            var lib = new SqliteGameLibrary(path, log);
            log.Line($"library: opened {path}");
            return lib;
        }
        catch (Exception ex)
        {
            // A database from a newer Couch, or a locked file: show nothing saved rather than change it.
            log.Warn($"library: could not open {path}: {ex.Message}; using an empty library in memory");
            problem = ex.Message;
            return new InMemoryGameLibrary();
        }
    }

    /// <summary>
    /// The shell window around a game: loading screen, step aside, come back (see
    /// GamePlayController). The window's activation tells the controller when the game has taken
    /// the front (Core LaunchCover).
    /// </summary>
    private sealed class WindowPresence : IShellPresence
    {
        private readonly ShellHost _host;
        private readonly ArtworkImages _images;
        private readonly Couch.Core.QuickMenu.IForegroundWindows? _foreground;
        private readonly DispatcherTimer _watch;
        private Action<bool>? _frontChanged;
        private bool _lastFront;
        private GameStartingPage? _starting;

        public WindowPresence(ShellHost host, ArtworkImages images, ShellGameOptions options)
        {
            _host = host;
            _images = images;
            // FrontFromWindows: Windows' own foreground window decides (Platform.Windows); the window's
            // activation alone is also reported when Windows refused it the focus.
            if (options.FrontFromWindows && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
                _foreground = new Couch.Platform.Windows.Desktop.WindowsForeground(tapAltForFocus: true);
            // While a game starts, the front is checked every 50 ms as well: Windows tells a window
            // it lost the activation, but not always that it never had the foreground.
            _watch = WaitingTimer.Every(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal, Check);
            host.Window.Activated += (_, _) => Check();
            host.Window.Deactivated += (_, _) => Check();
            // The menu over a game that minimizes shows this screen behind it: not "Starting" then.
            host.QuickMenu.Activated += () => { if (_behind) _starting?.ShowRunning(); };
        }

        private nint Handle => _host.Window.TryGetPlatformHandle()?.Handle ?? 0;

        // While the quick menu is open the game is only waiting: one that minimizes under it leaves the shell's
        // window in front for a moment, which is not a return from the game.
        public bool InFront => !_host.QuickMenu.IsOpen && _foreground is { } fg && Handle != 0 ? fg.Foreground() == Handle : !_host.QuickMenu.IsOpen && _host.Window.IsActive;

        public bool TakeFront() => _foreground is { } fg && Handle != 0 && fg.BringToFront(Handle);

        public event Action<bool>? FrontChanged
        {
            add
            {
                _frontChanged += value;
                _lastFront = InFront;
                _watch.Start();
            }
            remove
            {
                _frontChanged -= value;
                if (_frontChanged is null) _watch.Stop();
            }
        }

        private bool _behind;

        public void StayBehind(Game game)
        {
            _behind = true;
            _starting?.Pause(!InFront);
        }

        private void Check()
        {
            if (_behind) _starting?.Pause(!InFront);
            if (_frontChanged is null) return;
            bool now = InFront;
            if (now == _lastFront) return;
            _lastFront = now;
            _frontChanged(now);
        }

        public (string? Art, string? Logo) CoverArt(Game game) =>
            _starting is { } page && ReferenceEquals(page.Game, game) ? (page.FrostFile, page.LogoFile) : (null, null);

        public void ShowStarting(Game game)
        {
            _behind = false;
            _starting = new GameStartingPage(game, _images);
            _host.Frame.Push(_starting);
            // No loading tone: the owner asked for it gone (it kept playing over the game, 2026-11-25).
        }

        public void ShowClosing(Game game)
        {
            if (_starting is not { } page || !ReferenceEquals(page.Game, game)) return;
            _behind = false; // about to be seen again
            page.ShowClosing();
        }

        public void StepAside(Game game)
        {
            CouchSounds.Player.StopAmbient();
            _host.Window.StepAsideForGame();
        }

        public void Return(Game game, GameRunResult result, bool toFront)
        {
            CouchSounds.Player.StopAmbient();
            if (_starting is not null)
            {
                if (ReferenceEquals(_host.Frame.CurrentPage, _starting)) _host.Frame.GoBack();
                // Something opened over it while the game ran (the tray's Settings): take it out
                // from under, or Back later lands on a "Starting" page that takes every press.
                else _host.Frame.Pages.RemoveBelowTop(_starting);
            }
            _starting = null;
            _behind = false;
            if (toFront) _host.Window.ReturnAfterGame();
        }
    }

    /// <summary>
    /// Asks the agent for its loading screen (CoverForGame) and waits for its GameCovered; false
    /// when the agent is not connected. GamePlayController's own wait (CurtainWaitSeconds)
    /// decides how long that may take; this gives up after a while so nothing is left waiting.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> AskCover(ShellHost host, Couch.Core.Ipc.CoverForGame request)
    {
        var answer = new System.Threading.Tasks.TaskCompletionSource<bool>();
        void On(Couch.Core.Ipc.IpcMessage m)
        {
            if (m is Couch.Core.Ipc.GameCovered c && string.Equals(c.GameId, request.GameId, StringComparison.OrdinalIgnoreCase)) answer.TrySetResult(c.Shown);
        }
        host.AgentMessage += On;
        try
        {
            if (!await host.SendToAgent(request)) return false;
            var done = await System.Threading.Tasks.Task.WhenAny(answer.Task, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(30)));
            return done == answer.Task && answer.Task.Result;
        }
        finally { host.AgentMessage -= On; }
    }
}

/// <summary>
/// The loading screen while a game starts: "Starting Cyberpunk 2077" over the game's frosted art
/// and its logo, drawn by the design system's LoadingScreen (the agent's curtain draws the same
/// from the same numbers, and is handed the same art and logo files: CoverArt). It takes no
/// presses: nothing on it can be used, and Back must not uncover Home while the game starts.
/// </summary>
public sealed class GameStartingPage : UserControl, IHidesHintBar, Couch.Shell.Input.INavActionHandler
{
    private readonly LoadingScreen _screen;

    public GameStartingPage(Game game, ArtworkImages? images = null)
    {
        Game = game;
        // Session bookends: when it was last played, for a moment under "Starting …" (SessionBookends).
        _screen = new LoadingScreen { Text = GamePlayController.StartingText(game), Detail = SessionBookends.LastTime(game.LastPlayedUtc, DateTime.UtcNow) };
        Content = _screen;
        string? art = GameArt.Shelf(game);
        if (art is not null)
        {
            var frame = Couch.Core.Design.LoadingLook.ArtFrame;
            var blur = Couch.Shell.Design.Glass.BlurCache.Shared;
            blur.FromFile(art, frame.Width, frame.Height, frame).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (!t.IsCompletedSuccessfully || t.Result is not { } frosted) return;
                _screen.Art = frosted;
                FrostFile = blur.FileFor(art, frame.Width, frame.Height, frame);
            }), System.Threading.Tasks.TaskScheduler.Default);
        }
        string? logo = GameArt.Logo(game);
        if (logo is not null && images is not null)
            images.LoadLogoInto(logo, Couch.Core.Design.LoadingLook.LogoMaxWidth, bmp =>
            {
                if (bmp is null) return;
                _screen.Logo = bmp;
                LogoFile = logo;
            });
    }

    public Game Game { get; }

    /// <summary>The frosted art's file once it is made (for the agent's loading screen), or null.</summary>
    public string? FrostFile { get; private set; }

    /// <summary>The logo's file once it is known to read on the dark, or null.</summary>
    public string? LogoFile { get; private set; }

    /// <summary>The game runs, minimized under the quick menu: "Overcooked is running".</summary>
    public void ShowRunning()
    {
        _screen.Text = GamePlayController.RunningText(Game);
        _screen.Busy = false;
        _screen.Detail = null;
    }

    /// <summary>The game is closing: "Closing …" instead of "Starting …", and no "last played" line.</summary>
    public void ShowClosing()
    {
        _screen.Text = GamePlayController.ClosingText(Game);
        _screen.Busy = true;
        _screen.Detail = null;
        _screen.Paused = false;
    }

    /// <summary>The game is in front of it: it holds still until it can be seen again.</summary>
    public void Pause(bool paused) => _screen.Paused = paused;

    /// <summary>What it says (tests).</summary>
    public string Says => _screen.Text;

    /// <summary>It is moving (tests).</summary>
    public bool Moving => _screen.Moving;

    public bool HandleAction(Couch.Shell.Input.NavAction action) => true;
}
