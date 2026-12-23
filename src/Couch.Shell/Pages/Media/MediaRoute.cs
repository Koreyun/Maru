using System;
using System.Linq;
using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Media.Data;
using Couch.Shell.Host;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The films and shows screens in the shell: route <see cref="ShellRoutes.Media"/> ("media")
/// opens the media home. Registering also starts the background library scan once the shell
/// is up (when MediaFolders is set), so new files are found without opening the page.
/// </summary>
public static class MediaRoute
{
    public const string Key = ShellRoutes.Media;

    private static readonly HttpClient ArtworkHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>One line in PageRegistrations.AddAll.</summary>
    public static void Register(ShellRoutes routes)
    {
        routes.Add(Key, (host, _) => new WatchPage(For(host)));
        // The same page, opened on its films or its shows.
        routes.Add(ShellRoutes.Films, (host, _) => new WatchPage(For(host), WatchView.Films));
        routes.Add(ShellRoutes.Shows, (host, _) => new WatchPage(For(host), WatchView.Shows));
        // ShellHost.Current is set right after the host registers its routes.
        Dispatcher.UIThread.Post(() => { if (ShellHost.Current is { } host) For(host); }, DispatcherPriority.Background);
    }

    /// <summary>The media side of this shell, made (and its scan started) the first time it is needed.</summary>
    public static MediaShell For(ShellHost host)
    {
        if (MediaShell.Current is { } existing) return existing;
        var log = host.Log;
        string[] folders = [];
        bool foldersKnown = false;
        string dbPath;
        IAppPaths? appPaths = null;
        try
        {
            var paths = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
                ? Couch.Platform.Windows.WindowsAppPaths.Create()
                : new AppPaths(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            appPaths = paths;
            dbPath = MediaDatabase.DefaultPath(paths);
            var read = new SettingsLoader(new PhysicalFileSystem(), paths).Load();
            folders = read.Settings.MediaFolders;
            // A settings file that is missing, held, damaged or holds folders written wrong says nothing about them.
            foldersKnown = !read.FileUnreadable && read.NotValid.Count == 0 && System.IO.File.Exists(paths.SettingsFile);
        }
        catch (Exception ex)
        {
            log.Warn($"media: settings could not be read ({ex.Message}); no media folders");
            dbPath = MediaDatabase.DefaultPath(new AppPaths(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        }
        log.Line($"media: library {dbPath}; folders: {(folders.Length == 0 ? "none" : string.Join("; ", folders))}");

        MediaDatabase db;
        try { db = MediaDatabase.Open(dbPath, log); }
        catch (Exception ex)
        {
            // A media.db from a newer Maru, or one that is damaged: the Watch tab opens empty
            // instead of the crash screen on every press (the games side does the same), and
            // nothing is scanned into it. The file is left as it is.
            log.Warn($"media: could not open {dbPath}: {ex.GetType().Name}: {ex.Message}; Watch is empty this time and the file is left alone");
            db = MediaDatabase.OpenInMemory(log);
            folders = [];
            foldersKnown = false;
        }
        ShellStartup.Mark("media opened");
        // Read again only when settings.json changed: the trickplay maker asks before every look
        // (twice every 2 s, all day, even during a game), the player for each film.
        var stamped = appPaths is null ? null
            : StampedSettings.Of(new PhysicalFileSystem(), appPaths);
        string? RatingCountry()
        {
            try { return appPaths is null ? null : new SettingsLoader(new PhysicalFileSystem(), appPaths).Load().Settings.RatingCountry; }
            catch (Exception ex) { log.Warn($"media: settings could not be read for the rating country ({ex.Message}); Canada"); return null; }
        }
        BackgroundMediaScan? scanned = null;
        var scan = new BackgroundMediaScan(folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToList(),
            BackgroundMediaScan.Real(dbPath, log, RatingCountry, offline => { if (scanned is not null) scanned.DetailsUnreachable = offline; }, () => Shares(Settings(), log)),
            a => Dispatcher.UIThread.Post(a), log) { ClearsWithoutFolders = foldersKnown };
        scanned = scan;
        string cacheDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dbPath)!, "cache");
        ScoresFrom(System.IO.Path.Combine(cacheDir, "imdb"), dbPath, () => Settings().UseImdbRatings, log);
        string? fonts = null;
        CouchSettings Settings()
        {
            try { if (stamped is not null) return stamped.Get(); }
            catch (Exception ex) { log.Warn($"media: settings could not be read for the player ({ex.Message}); defaults"); }
            return new CouchSettings();
        }
        Couch.Core.Audio.Surround.ISurroundSessions? surround = null;
        Couch.Media.Playback.Mpv.MpvPlayerOptions PlayerOptions()
        {
            Couch.Shell.Host.MusicSpreadHost.FilmOpens();
            fonts ??= SubtitleFonts.Prepare(cacheDir, log);
            var s = Settings();
            // MARU_MPV_OPTIONS adds mpv options for testing ("volume=10;mute=yes"); they are logged with the rest.
            var extra = Couch.Media.Playback.Mpv.MpvPlayerOptions.ParseExtra(Environment.GetEnvironmentVariable(Couch.Media.Playback.Mpv.MpvPlayerOptions.ExtraVariable));
            var defaults = new Couch.Media.Playback.Mpv.MpvPlayerOptions();
            // Sound to a receiver: per sound device, decided for the device Windows plays to now (read only).
            var output = Couch.Shell.Host.ShellSound.Output(log);
            var plan = Couch.Core.Audio.PassthroughRules.Decide(s.AudioPassthroughDevices, s.TvAudioPassthrough, output, s.CouchAudioDevice, s.PassthroughExclusiveForHd);
            return new Couch.Media.Playback.Mpv.MpvPlayerOptions
            {
                SubtitleSize = s.SubtitleSize, SubtitleFontsDirectory = fonts, Extra = extra,
                ShaderCacheDirectory = ShaderCache(),
                NightMode = s.NightMode,
                VoiceBoost = s.VoiceBoost,
                UpmixStereo = s.SurroundUpmixFilms,
                // mpv's own first choice follows the language settings too (the player page then applies them exactly).
                AudioLanguages = LanguageCodes(s.PreferredAudioLanguage) ?? defaults.AudioLanguages,
                SubtitleLanguages = LanguageCodes(s.PreferredSubtitleLanguage) ?? defaults.SubtitleLanguages,
                PassthroughFallbackToPcm = s.PassthroughFallbackToPcm,
                // RTX Video: the card read once (DXGI, read only); the screens' HDR read per film.
                Rtx = s.RtxVideoSuperResolution || s.RtxVideoHdr
                    ? new Couch.Media.Playback.Mpv.RtxVideoSetup(s.RtxVideoSuperResolution, s.RtxVideoHdr, Couch.Shell.Host.ShellSound.Gpu(log), () => Couch.Shell.Host.ShellSound.ScreensInHdr(log))
                    : null,
                // Surround from several speakers (setting SurroundAuto, experimental): the router starts with a 5.1 track.
                SurroundSettings = () => Couch.Core.Audio.Surround.SurroundAuto.From(Settings()),
                SurroundSessions = s.SurroundAuto ? (surround ??= new Couch.Platform.Windows.Audio.Surround.WindowsSurroundSessions(log)) : null,
            }.WithPassthrough(plan);
        }
        // mpv's compiled video shaders, kept between shell starts (the first film's 2 s).
        string? shaderDir = null;
        string? ShaderCache()
        {
            if (shaderDir is not null) return shaderDir;
            try
            {
                string dir = System.IO.Path.Combine(cacheDir, "mpv-shaders");
                System.IO.Directory.CreateDirectory(dir);
                log.Line($"player: compiled video shaders kept in {dir}");
                return shaderDir = dir;
            }
            catch (Exception ex) { log.Warn($"player: no folder for mpv's compiled shaders ({ex.Message}); compiled at each start"); return null; }
        }
        // "fra" -> "fra,fre,fr" for mpv's alang/slang; "auto" and "none" leave mpv's default.
        static string? LanguageCodes(string setting)
        {
            if (setting is Couch.Media.Playback.TrackChoice.Automatic or Couch.Media.Playback.TrackChoice.Off || string.IsNullOrWhiteSpace(setting)) return null;
            try
            {
                var c = System.Globalization.CultureInfo.GetCultureInfo(setting);
                string bibliographic = setting switch { "fra" => "fre", "deu" => "ger", _ => "" };
                return string.Join(',', new[] { setting, bibliographic, c.TwoLetterISOLanguageName }.Where(x => x.Length > 0).Distinct());
            }
            catch (System.Globalization.CultureNotFoundException) { return setting; }
        }
        PlayerPreferences Preferences()
        {
            var s = Settings();
            return new PlayerPreferences
            {
                AudioLanguage = s.PreferredAudioLanguage, SubtitleLanguage = s.PreferredSubtitleLanguage, NightMode = s.NightMode, VoiceBoost = s.VoiceBoost, UpmixStereo = s.SurroundUpmixFilms,
                SkipIntro = s.SkipIntro, SkipIntroAutomatically = s.SkipIntroAutomatically, FindIntros = s.FindIntros, RememberPerFile = s.RememberTracksPerFile, OverlayInVideo = s.PlayerOverlayInVideo,
                VideoReadyAtFullSize = s.PlayerVideoReadyAtFullSize, PauseForWindowAbove = s.PlayerPauseForQuickMenu, PauseForOptions = s.PlayerPauseForOptions,
                StillWatching = Couch.Media.Playback.StillWatchingRule.ForSetting(s.AskStillWatchingAfterEpisodes), ShowEndTime = s.ShowEndTime,
                EpisodesInPanel = s.EpisodesInPlayerPanel, PickUpEarlier = s.ResumeAFewSecondsEarlier,
            };
        }
        // A change from the player is made to settings.json as it is now, never to the player's
        // cached copy, which holds all defaults after a read that failed:
        // saving that wrote every other setting away. A file that cannot be opened just now is left
        // alone; a damaged one is replaced as from the settings screen (kept as settings.json.unreadable).
        CouchSettings SettingsToChange()
        {
            var load = new SettingsLoader(new PhysicalFileSystem(), appPaths!).Load();
            if (load.ReadFailed) throw new System.IO.IOException("settings.json could not be read just now; not written over");
            return load.Settings;
        }
        void SaveNightMode(bool on) => SaveSwitch(nameof(CouchSettings.NightMode), "night mode", on);
        void SaveVoiceBoost(bool on) => SaveSwitch(nameof(CouchSettings.VoiceBoost), "voice boost", on);
        void SaveUpmixStereo(bool on) => SaveSwitch(nameof(CouchSettings.SurroundUpmixFilms), "stereo on all speakers", on);
        void SaveSwitch(string setting, string name, bool on)
        {
            if (appPaths is null) return;
            try
            {
                var r = new SettingsWriter(new PhysicalFileSystem(), appPaths).Save(SettingsCatalog.With(SettingsToChange(), setting, on));
                log.Line($"media: {name} {(on ? "on" : "off")} from the player: {r.Message}");
            }
            catch (Exception ex) { log.Warn($"media: {name} could not be saved ({ex.Message})"); }
        }
        void SaveSubtitleSize(string size)
        {
            if (appPaths is null) return;
            try
            {
                var r = new SettingsWriter(new PhysicalFileSystem(), appPaths).Save(SettingsCatalog.With(SettingsToChange(), nameof(CouchSettings.SubtitleSize), size));
                log.Line($"media: subtitle size {size} from the player: {r.Message}");
            }
            catch (Exception ex) { log.Warn($"media: the subtitle size could not be saved ({ex.Message})"); }
        }
        var artworkCache = new Couch.Media.Metadata.TmdbArtworkCache(System.IO.Path.Combine(cacheDir, "tmdb"), log);
        // Decoded posters and backdrops kept up to the same named setting as the games' (0: no bound).
        long artworkBytes = Couch.Core.Design.PictureMemory.BytesFor(Settings().ShellArtworkMemoryMb) ?? long.MaxValue;
        log.Line($"media: credits count as watched: {(Settings().CountCreditsAsWatched ? "on" : "off")} (setting CountCreditsAsWatched)");
        // Watch holds the films and shows of every Plex server the account is on too (setting
        // PlexInWatch), read in the background once signed in; a title also in the folders shows once.
        bool plexInWatch = Settings().PlexInWatch;
        log.Line($"media: Plex servers' films and shows in Watch: {(plexInWatch ? "on" : "off")} (setting PlexInWatch)");
        IMediaLibrary library = plexInWatch
            ? new Plex.CombinedMediaLibrary(new DatabaseMediaLibrary(db), Plex.PlexRoute.Loaded)
            : new DatabaseMediaLibrary(db);
        var artwork = new ArtworkLoader(log, ArtworkHttp, artworkBytes, diskCache: artworkCache)
        {
            Fetch = plexInWatch ? (Couch.Media.Plex.PlexPlayback.ArtScheme + "://", Plex.PlexRoute.Picture) : null,
        };
        var shell = new MediaShell(db, library, scan, new MpvPlayerFactory(log, PlayerOptions), artwork, log)
        {
            RequestHeaders = plexInWatch ? Plex.PlexRoute.HeadersFor : null,
            Streams = plexInWatch ? Plex.PlexRoute.Streams : null,
            Remotes = plexInWatch ? () => Plex.PlexRoute.Loaded() : null,
            Navigate = page => host.Frame.Push(page),
            GoBack = () => host.Frame.GoBack(),
            OpenSettings = () => host.Navigate(ShellRoutes.Settings, Couch.Core.Settings.SettingGroup.Watching),
            ShowError = kind => host.Navigate(ShellRoutes.Error, kind),
            FoldersWaiting = () => foldersKnown && Settings().MediaFolders.Any(f => !string.IsNullOrWhiteSpace(f)),
            Window = () => host.Window,
            Views = ShellViews.Shared,
            SubtitleSize = () => Settings().SubtitleSize,
            SaveSubtitleSize = SaveSubtitleSize,
            Rules = MediaShell.RulesFor(Settings()),
            PlayerPreferences = Preferences,
            MoreSortOrders = () => Settings().MoreMediaSortOrders,
            HideSpoilers = () => Settings().HideSpoilers,
            ShuffleShows = () => Settings().ShuffleShows,
            SaveNightMode = SaveNightMode,
            SaveVoiceBoost = SaveVoiceBoost,
            SaveUpmixStereo = SaveUpmixStereo,
            // LB/RB held in the player: the TV's own volume, when it applies.
            TvVolume = direction => host.TvVolume.Step(direction, direction > 0 ? "RB in the player" : "LB in the player"),
            // Identify (P4): the same key resolution as the scan (saved in Settings, built in, user-secrets).
            Metadata = () =>
            {
                var tmdb = Couch.Media.Metadata.TmdbOptions.Resolve(Couch.Shell.Pages.Settings.ApiKeyAccess.Store(), Couch.Media.Metadata.TmdbOptions.UserSecrets());
                if (RatingCountry() is { Length: 2 } country) tmdb = tmdb with { Region = country };
                log.Line($"media: identify: TMDB key {tmdb.KeySource}");
                return tmdb.HasKey ? new Couch.Media.Metadata.TmdbClient(ArtworkHttp, tmdb, log) : new Couch.Media.Metadata.OfflineMetadataClient();
            },
            RatingCountry = RatingCountry,
            // Item 10: a film's or show's own picture and sound around the refresh-rate match (it wins when it sets the mode).
            RefreshMatch = Profiles.TitleProfilesShell.For(host) is { } titles ? titles.Around(RefreshMatchFor(host, appPaths, Settings, log)) : RefreshMatchFor(host, appPaths, Settings, log),
            TitleProfiles = Profiles.TitleProfilesShell.For(host),
            // Item 20: a Kids profile sees only what its limits allow; each stretch of watching is the profile in use's.
            Profile = () => Profiles.ProfilesShell.For(host).Scope,
            Watched = (key, start, end) => Profiles.ProfilesShell.For(host).Record(Couch.Core.Profiles.ProfileSession.Watch, key, start, end),
            Changes = MediaChanges.Shared,
            Removals = () => Home.HomeRoutes.For(host).Continue,
            Trickplay = TrickplayFor(host, cacheDir, Settings, log),
            Intros = IntrosFor(host, cacheDir, Settings, log),
            Quiet = QuietFor(appPaths, Settings, log),
        };
        MediaShell.Current = shell;
        host.Window.Closed += (_, _) => shell.Dispose();
        scan.Finished += () => ShellStartup.Mark("media first scan finished");
        // Home is built before the media library opens: its film rows come now, and again after
        // every scan that changed something.
        shell.Changes.Changed(MediaChanges.LibraryOpened);
        scan.Finished += () =>
        {
            // The first scan of an unchanged library (most starts) found nothing: Home was built
            // with the films a moment ago ("media library opened") and building it again cost the
            // interface 15 to 25 ms in the first second.
            if (!scan.LastOutcome.Changed) { log.Debug("{Line:l}", "media: first scan found nothing new; Home is left as it is"); return; }
            shell.Changes.Changed("scan finished");
        };
        // The library's films and episodes get scrub thumbnails while idle, most recent first.
        if (shell.Trickplay is { } trick)
        {
            void Library() => trick.SetLibrary(TrickplayLibrary(shell));
            // Not on "play state saved": the player saves every 10 s, and listing every film and
            // episode on the interface thread each time made the overlay hitch on a large library.
            // What needs strips changes with a scan, an Identify or a watched mark, not a checkpoint.
            shell.Changes.Updated += () => { if (shell.Changes.Last != "play state saved") Library(); };
            Library();
        }
        // The library's seasons get their openings looked for while idle, newest first.
        if (shell.Intros is { } intros)
        {
            void Seasons() => intros.SetLibrary(IntroLibrary(shell));
            shell.Changes.Updated += () => { if (shell.Changes.Last != "play state saved") Seasons(); };
            Seasons();
        }
        // The posters, fetched before anyone scrolls to them (a named setting, logged).
        bool keepPosters = Settings().KeepPostersReady;
        log.Line($"media: posters are fetched ahead while nothing else happens: {(keepPosters ? "on" : "off")} (setting KeepPostersReady)");
        if (keepPosters)
        {
            var keeper = new CoverKeeper(artwork, () => [.. shell.Library.Films().Select(f => f.Poster), .. shell.Library.Shows().Select(s => s.Poster)], () =>
            {
                var at = host.ArtWhere();
                return !at.ShellInFront ? "Maru is not in front" : at.VideoOnScreen ? "a film is on" : at.GameRunning ? "a game is on"
                    : Environment.TickCount64 - Input.InputRouter.LastInputTick < CoverKeeper.Still.TotalMilliseconds ? "someone is moving about" : null;
            }, log);
            shell.Changes.Updated += () => { if (shell.Changes.Last != "play state saved") _ = keeper.Look(); };
            _ = keeper.Look();
        }
        scan.Start();
        return shell;
    }

    /// <summary>
    /// The shell's IMDb scores. When some arrive they are put on the media folders' titles here
    /// (a Plex server's library asks for them as it builds), and the pages are told once.
    /// </summary>
    private static void ScoresFrom(string folder, string dbPath, Func<bool> enabled, Serilog.ILogger log)
    {
        var scores = new Couch.Media.Metadata.ImdbScores(folder, ScoresHttp, log, enabled);
        scores.Changed += () =>
        {
            try
            {
                using var db = MediaDatabase.Open(dbPath, log);
                int scored = db.SetImdbRatings(scores.Known(db.ImdbIds()));
                log.Line($"media: IMDb scores: {scored} film(s) and show(s) in the media folders updated");
            }
            catch (Exception ex) { log.Warn($"media: IMDb scores could not be saved ({ex.GetType().Name}: {ex.Message}); the next scan puts them in"); }
            Dispatcher.UIThread.Post(() => MediaChanges.Shared.Changed("IMDb scores"));
        };
        Couch.Media.Metadata.ImdbScores.Shared = scores;
    }

    /// <summary>For IMDb's list: 9 MB, so a slow line gets longer than a picture does.</summary>
    private static readonly HttpClient ScoresHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>
    /// The scrub thumbnail maker for this shell: strips in the cache folder's "trickplay" folder,
    /// made by a second, silent libmpv (vo=null, ao=null, mute, volume 0) found where the player's
    /// is; never while a game started from Maru runs (the games screens' Play controller).
    /// </summary>
    private static Trickplay.TrickplayService? TrickplayFor(ShellHost host, string cacheDir, Func<CouchSettings> settings, Serilog.ILogger log)
    {
        if (!OperatingSystem.IsWindows()) return null;
        Pages.Games.GamePlayController? play = null;
        Dispatcher.UIThread.Post(() =>
        {
            try { play = Pages.Home.HomeRoutes.For(host).Play; }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException) { log.Warn($"trickplay: the games' Play controller is not known ({ex.Message}); thumbnails wait"); }
        }, DispatcherPriority.Background);
        Trickplay.TrickplaySettings Read()
        {
            var s = settings();
            return new Trickplay.TrickplaySettings(s.Trickplay, s.TrickplayIntervalSeconds, s.TrickplayDiskBudgetMb);
        }
        var cache = new Couch.Media.Trickplay.TrickplayCache(System.IO.Path.Combine(cacheDir, "trickplay"), log);
        var generator = new Couch.Media.Trickplay.TrickplayGenerator(() => Couch.Media.Playback.Mpv.LibMpv.Create(), new Trickplay.SkiaTrickplaySheetWriter(), cache, log);
        // The idle clock follows every press the shell's router handles.
        // Until the Play controller is known (or if it never is), a game counts as running: the
        // log above says "thumbnails wait", and they do.
        return new Trickplay.TrickplayService(cache, generator, Read, () => play is null || play.IsPlaying, a => Dispatcher.UIThread.Post(a), log,
            lastInput: () => Couch.Shell.Input.InputRouter.LastInputTick);
    }

    /// <summary>
    /// The opening finder for this shell: records in the cache folder's "intros" folder, the sound
    /// read by a second, silent libmpv (no picture, ao=pcm to a scratch file: nothing is heard)
    /// found where the player's is; never while a game started from Maru runs.
    /// </summary>
    private static Intros.IntroService? IntrosFor(ShellHost host, string cacheDir, Func<CouchSettings> settings, Serilog.ILogger log)
    {
        if (!OperatingSystem.IsWindows()) return null;
        Pages.Games.GamePlayController? play = null;
        Dispatcher.UIThread.Post(() =>
        {
            try { play = Pages.Home.HomeRoutes.For(host).Play; }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException) { log.Warn($"intros: the games' Play controller is not known ({ex.Message}); finding intros waits"); }
        }, DispatcherPriority.Background);
        string root = System.IO.Path.Combine(cacheDir, "intros");
        var reader = new Couch.Media.Intros.IntroReader(() => Couch.Media.Playback.Mpv.LibMpv.Create(), root, log);
        var finder = new Couch.Media.Intros.IntroFinder(reader, new Couch.Media.Intros.IntroCache(root, log), log);
        return new Intros.IntroService(finder, () => settings().FindIntros, () => play is null || play.IsPlaying, a => Dispatcher.UIThread.Post(a), log,
            lastInput: () => Couch.Shell.Input.InputRouter.LastInputTick);
    }

    /// <summary>The seasons to look for openings in: shows newest first, each season's episodes with files in order (specials left out).</summary>
    internal static System.Collections.Generic.IReadOnlyList<Couch.Media.Intros.IntroSeason> IntroLibrary(MediaShell shell)
    {
        try
        {
            return shell.Library.Shows().OrderByDescending(s => s.LastAddedUtc)
                .SelectMany(show => show.Seasons.Where(se => !se.IsSpecials).Select(se => new Couch.Media.Intros.IntroSeason(show.Id, se.Number, $"{show.Title} S{se.Number}",
                    // Streamed episodes (Plex) are never read for their sound.
                    se.Episodes.Where(e => e.FileId is not null && e.Path is not null && !PlayRequest.IsRemotePath(e.Path)).DistinctBy(e => e.FileId).OrderBy(e => e.Number)
                        .Select(e => new Couch.Media.Intros.IntroEpisode(e.FileId!.Value, e.Path!, e.Number)).ToList())))
                .Where(s => s.Episodes.Count >= 2).ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            shell.Log.Warn($"intros: the library could not be listed ({ex.Message})");
            return [];
        }
    }

    /// <summary>The files to make strips for: films (newest played or added first), then episodes.</summary>
    internal static System.Collections.Generic.IReadOnlyList<(long Id, string Path)> TrickplayLibrary(MediaShell shell)
    {
        try
        {
            var films = shell.Library.Films()
                .OrderByDescending(f => f.LastPlayedUtc ?? DateTime.MinValue).ThenByDescending(f => f.LastAddedUtc)
                .SelectMany(f => f.AllFiles).Select(f => (f.Id, f.Path));
            var episodes = shell.Library.Shows().SelectMany(s => s.Episodes)
                .Where(e => e.FileId is not null && e.Path is not null).OrderByDescending(e => e.FileAddedUtc ?? DateTime.MinValue)
                .Select(e => (e.FileId!.Value, e.Path!));
            // Streamed files (Plex) get no strips: they would be read whole from the server.
            return films.Concat(episodes).Where(x => !PlayRequest.IsRemotePath(x.Item2)).DistinctBy(x => x.Item1).ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            shell.Log.Warn($"trickplay: the library could not be listed ({ex.Message})");
            return [];
        }
    }
    /// <summary>
    /// Network shares for a scan: the time limits from settings, and
    /// on Windows the connector that connects a share with a credential saved in Windows'
    /// Credential Manager before it is listed.
    /// </summary>
    internal static (Couch.Media.Scanning.ShareLimits Limits, Couch.Core.Shares.ShareConnector? Connector) Shares(CouchSettings s, Serilog.ILogger log)
    {
        var answer = TimeSpan.FromSeconds(Math.Max(1, s.ShareTimeoutSeconds));
        var listing = TimeSpan.FromMinutes(Math.Max(1, s.ShareScanTimeoutMinutes));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return (new Couch.Media.Scanning.ShareLimits(f => Couch.Core.Shares.ShareRules.IsShare(f), answer, listing), null);
        return OnWindows(answer, listing, log);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static (Couch.Media.Scanning.ShareLimits, Couch.Core.Shares.ShareConnector?) OnWindows(TimeSpan answer, TimeSpan listing, Serilog.ILogger log)
    {
        var network = new Couch.Platform.Windows.Shares.WindowsNetworkShares(log);
        Func<char, bool> networkDrive = network.IsNetworkDrive;
        var limits = new Couch.Media.Scanning.ShareLimits(f => Couch.Core.Shares.ShareRules.IsShare(f, networkDrive), answer, listing);
        return (limits, new Couch.Core.Shares.ShareConnector(new Couch.Platform.Windows.Shares.WindowsCredentialVault(log), network, System.IO.Directory.Exists, answer, log));
    }

    /// <summary>
    /// P8's refresh-rate match for this shell: the TV's real modes, read for real; a mode is
    /// applied only when the agent says it runs --live (else DryRun.DisplayModes logs it), only in
    /// couch mode, and refresh-rate.json goes in the folder the agent's session uses (its dry-run
    /// folder in a dry run), so leaving couch mode and the recovery on start find it.
    /// </summary>
    /// <summary>
    /// Quiet playback for this shell: the processor's boost off while a film plays, put back when
    /// it stops. quiet-playback.json sits in the data folder (not the dry-run one: this is the
    /// PC's own power plan, never the TV), so a crash is put right on the next start, here.
    /// </summary>
    private static QuietPlaybackHook? QuietFor(IAppPaths? appPaths, Func<CouchSettings> settings, Serilog.ILogger log)
    {
        if (appPaths is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        var quiet = new Couch.Core.Power.QuietPlayback(settings, new Couch.Platform.Windows.Performance.WindowsProcessorPower(),
            new PhysicalFileSystem(), System.IO.Path.Combine(appPaths.DataDirectory, "quiet-playback.json"), log);
        var hook = new QuietPlaybackHook(quiet, log);
        hook.Recover();
        return hook;
    }

    private static IRefreshMatch? RefreshMatchFor(ShellHost host, IAppPaths? appPaths, Func<CouchSettings> settings, Serilog.ILogger log)
    {
        if (appPaths is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        var real = new Couch.Platform.Windows.Displays.WindowsDisplayModes();
        var dryRun = new Couch.Core.Session.DryRun.DisplayModes(real, log);
        // As the agent last said (TitleProfilesShell does the same): a short drop of the link must not
        // send a restore to dry-run\ and leave the TV at the film's rate.
        bool lastLive = false;
        bool Live() => host.AgentConnected ? (lastLive = host.AgentLive) : lastLive;
        string Folder() => Live() ? appPaths.DataDirectory : System.IO.Path.Combine(appPaths.DataDirectory, "dry-run");
        var switcher = new Couch.Core.Displays.RefreshRateSwitcher(settings,
            () => Live() ? real : dryRun,
            () => host.AgentConnected && host.Watchdog.InCouch,
            new PhysicalFileSystem(),
            () => new Couch.Core.Session.SessionFiles(Folder()).RefreshRate,
            log);
        return new RefreshRateHook(switcher, () => settings().RefreshMatchPauseSeconds, log);
    }
}
