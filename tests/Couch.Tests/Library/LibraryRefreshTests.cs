using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Shell.Pages.Games;

namespace Couch.Tests.Library;

/// <summary>
/// P1, the library keeps itself up to date: when to look again (RefreshRule on a fake clock),
/// the folder reports debounced into one look (LibraryAutoRefresh with a fake watcher), and what
/// the settings say.
/// </summary>
public sealed class RefreshRuleTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
    private static TimeSpan M(double minutes) => TimeSpan.FromMinutes(minutes);

    private static readonly RefreshTimings Timings = new()
    {
        FrontGap = M(5), Debounce = S(4), MaxWait = S(60), FolderGap = S(30), Backstop = M(60), PlayingRecheck = M(1),
    };

    [Fact]
    public void The_start_asks_for_a_look_at_once_and_only_one_runs_at_a_time()
    {
        var rule = new RefreshRule(Timings);
        Assert.True(rule.Started(S(0)));
        Assert.Equal(RefreshReason.Start, rule.Take(S(0), playing: false));
        Assert.True(rule.Running);
        Assert.Null(rule.Due(S(1), playing: false));
        Assert.Null(rule.NextCheck(S(1), playing: false)); // nothing to wake for while it runs
        rule.Finished(S(3));
        Assert.Null(rule.Due(S(4), playing: false));
    }

    [Fact]
    public void A_window_activated_before_the_start_does_not_make_the_start_look_twice()
    {
        // Seen on the desk: the window's first activation came before the posted start.
        var rule = new RefreshRule(Timings);
        Assert.True(rule.CameForward(S(0)));
        rule.Take(S(0), false);
        Assert.False(rule.Started(S(1)));   // running
        rule.Finished(S(2));
        Assert.False(rule.Started(S(3)));   // already looked
        Assert.Null(rule.Due(S(3), false));
    }

    [Fact]
    public void Coming_to_the_front_is_throttled_by_the_gap()
    {
        var rule = new RefreshRule(Timings);
        rule.Started(S(0));
        rule.Take(S(0), false);
        rule.Finished(S(2));

        Assert.False(rule.CameForward(M(4)));      // the start's look began 4 minutes ago
        Assert.Null(rule.Due(M(4), false));
        Assert.True(rule.CameForward(M(5) + S(1))); // a new couch session after the gap
        Assert.Equal(RefreshReason.Front, rule.Take(M(5) + S(1), false));
    }

    [Fact]
    public void Folder_changes_wait_until_quiet_then_one_look_covers_them_all()
    {
        var rule = new RefreshRule(Timings with { FolderGap = TimeSpan.Zero });
        rule.FolderChanged(S(10));
        rule.FolderChanged(S(12));
        rule.FolderChanged(S(13));
        Assert.Equal(S(17), rule.NextCheck(S(13), false)); // 4 s after the last change
        Assert.Null(rule.Due(S(16), false));
        Assert.Equal(RefreshReason.Folders, rule.Take(S(17), false));
        rule.Finished(S(18));
        Assert.Null(rule.Due(S(30), false)); // every change was covered
        Assert.False(rule.ChangesWaiting);
    }

    [Fact]
    public void A_folder_that_never_goes_quiet_is_still_looked_at_after_the_longest_wait()
    {
        var rule = new RefreshRule(Timings with { FolderGap = TimeSpan.Zero });
        for (int t = 0; t <= 70; t += 2) rule.FolderChanged(S(t)); // a download writing its manifest every 2 s
        Assert.Equal(RefreshReason.Folders, rule.Due(S(60), false));
    }

    [Fact]
    public void A_look_for_changes_keeps_its_distance_from_the_last_look()
    {
        var rule = new RefreshRule(Timings);
        rule.Started(S(0));
        rule.Take(S(0), false);
        rule.Finished(S(5));
        rule.FolderChanged(S(6));
        Assert.Null(rule.Due(S(10), false));            // quiet, but only 5 s after the last look
        Assert.Equal(S(35), rule.NextCheck(S(10), false)); // 30 s after the look ended
        Assert.Equal(RefreshReason.Folders, rule.Due(S(35), false));
    }

    [Fact]
    public void A_change_seen_during_a_look_is_looked_at_after_it()
    {
        var rule = new RefreshRule(Timings with { FolderGap = S(10) });
        rule.Started(S(0));
        rule.Take(S(0), false);
        rule.FolderChanged(S(2)); // a game finished installing while the start's look ran
        rule.Finished(S(8));
        Assert.True(rule.ChangesWaiting);
        Assert.Equal(S(18), rule.NextCheck(S(8), false));
        Assert.Equal(RefreshReason.Folders, rule.Take(S(18), false));
    }

    [Fact]
    public void Never_while_a_game_or_film_plays_the_due_look_waits_for_the_end()
    {
        var rule = new RefreshRule(Timings);
        rule.Started(S(0));
        Assert.Null(rule.Due(S(0), playing: true));
        Assert.Null(rule.Take(S(0), playing: true));
        Assert.Equal(S(60), rule.NextCheck(S(0), playing: true)); // checked again in a minute, not polled
        rule.FolderChanged(S(30));
        Assert.Null(rule.Take(M(30), playing: true));
        Assert.Equal(RefreshReason.Start, rule.Take(M(31), playing: false)); // play ended
        Assert.False(rule.ChangesWaiting); // the one look covers the change too
    }

    [Fact]
    public void The_backstop_looks_again_after_a_long_quiet_spell()
    {
        var rule = new RefreshRule(Timings);
        rule.Started(S(0));
        rule.Take(S(0), false);
        rule.Finished(S(10));
        Assert.Equal(M(60) + S(10), rule.NextCheck(M(1), false));
        Assert.Null(rule.Due(M(59), false));
        Assert.Equal(RefreshReason.Backstop, rule.Due(M(60) + S(10), false));
    }

    [Fact]
    public void Switched_off_it_only_looks_when_asked()
    {
        var off = new RefreshRule(Timings with { Automatic = false, WatchFolders = false });
        Assert.False(off.Started(S(0)));
        Assert.False(off.CameForward(M(10)));
        off.FolderChanged(M(11));
        Assert.Null(off.Due(M(500), false));
        Assert.Null(off.NextCheck(M(500), false)); // no backstop either: nothing ever wakes

        var watchOnly = new RefreshRule(Timings with { Automatic = false });
        watchOnly.FolderChanged(S(0));
        Assert.Equal(RefreshReason.Folders, watchOnly.Due(S(30), false));
    }

    [Fact]
    public void The_settings_turn_into_the_rules_times()
    {
        var defaults = RefreshTimings.From(TestPc.Settings);
        Assert.True(defaults.Automatic);
        Assert.True(defaults.WatchFolders);
        Assert.Equal(M(60), defaults.Backstop);
        Assert.Equal(M(5), defaults.FrontGap);
        var off = RefreshTimings.From(TestPc.After(new CouchSettings { AutoRefreshLibrary = false, WatchLibraryFolders = false, LibraryRefreshMinutes = 0, LibraryRefreshGapMinutes = 15 }));
        Assert.False(off.Automatic);
        Assert.False(off.WatchFolders);
        Assert.Null(off.Backstop);
        Assert.Equal(M(15), off.FrontGap);
        Assert.Contains("AutoRefreshLibrary", off.ToString()); // the log line names the settings
    }
}

/// <summary>The rules with their runners and a fake watcher, on a fake clock: what the shell's LibraryKeeper drives.</summary>
public sealed class LibraryAutoRefreshTests
{
    private TimeSpan _now = TimeSpan.FromHours(1);
    private readonly LogLines _log = new();
    private readonly FakeFolderChanges _watcher = new();
    private readonly List<(LibraryPart Part, RefreshReason Reason)> _runs = [];
    private bool _playing;

    private LibraryAutoRefresh Make(RefreshTimings? timings = null)
    {
        var auto = new LibraryAutoRefresh(timings ?? new RefreshTimings { FolderGap = TimeSpan.Zero }, () => _now, a => a(), _log.Logger, _watcher)
        {
            Playing = () => _playing,
        };
        auto.SetRunner(LibraryPart.Games, r => { _runs.Add((LibraryPart.Games, r)); return Task.CompletedTask; });
        auto.SetRunner(LibraryPart.Films, r => { _runs.Add((LibraryPart.Films, r)); return Task.CompletedTask; });
        return auto;
    }

    private void Advance(LibraryAutoRefresh auto, TimeSpan by)
    {
        _now += by;
        // What the shell's one timer does: fires at WakeAt, and only then.
        if (auto.WakeAt is { } at && at <= _now) auto.Check();
    }

    [Fact]
    public void A_burst_of_folder_reports_makes_one_look_at_the_right_library_after_the_quiet_spell()
    {
        using var auto = Make();
        auto.Watch(LibraryPart.Films, LibraryWatchFolders.ForFilms([@"D:\movies"]));
        Assert.Equal(@"D:\movies", Assert.Single(_watcher.Watched).Path);

        for (int i = 0; i < 20; i++)
        {
            _watcher.Raise(new FolderChange("films", @"D:\movies", FolderChangeKind.Changed, 50, "Alien (1979).mkv"));
            Advance(auto, TimeSpan.FromMilliseconds(500));
        }
        Assert.Empty(_runs); // still copying
        Assert.Equal(_now + TimeSpan.FromSeconds(3.5), auto.WakeAt);
        Advance(auto, TimeSpan.FromSeconds(4));
        Assert.Equal([(LibraryPart.Films, RefreshReason.Folders)], _runs);
        Assert.True(_log.Any("library: films: 50 change(s) in D:\\movies (Alien (1979).mkv); looking once it has been quiet for 4 s"));
    }

    [Fact]
    public void A_folder_lost_waits_and_a_folder_back_is_looked_at()
    {
        using var auto = Make();
        _watcher.Raise(new FolderChange("films", @"\\nas\films", FolderChangeKind.Lost));
        Advance(auto, TimeSpan.FromMinutes(1));
        Assert.Empty(_runs);
        Assert.True(_log.Any(@"\\nas\films is not connected any more"));
        _watcher.Raise(new FolderChange("films", @"\\nas\films", FolderChangeKind.Reconnected));
        Advance(auto, TimeSpan.FromSeconds(5));
        Assert.Equal([(LibraryPart.Films, RefreshReason.Folders)], _runs);
    }

    [Fact]
    public void Start_looks_at_both_coming_forward_soon_after_does_not_and_play_holds_everything()
    {
        using var auto = Make();
        auto.Started();
        Assert.Equal([(LibraryPart.Games, RefreshReason.Start), (LibraryPart.Films, RefreshReason.Start)], _runs);
        _runs.Clear();

        Advance(auto, TimeSpan.FromMinutes(2));
        auto.CameForward("the window came to the front");
        Assert.Empty(_runs);

        _playing = true;
        Advance(auto, TimeSpan.FromMinutes(10));
        auto.CameForward("a new couch session");
        _watcher.Raise(new FolderChange("games", @"C:\Steam\steamapps", FolderChangeKind.Changed));
        Advance(auto, TimeSpan.FromMinutes(5));
        Assert.Empty(_runs); // a game plays: nothing is looked at
        _playing = false;
        auto.Check(); // the game ended
        Assert.Equal([(LibraryPart.Games, RefreshReason.Front), (LibraryPart.Films, RefreshReason.Front)], _runs);
    }

    [Fact]
    public void With_watching_off_the_folders_are_not_watched_at_all()
    {
        using var auto = Make(new RefreshTimings { WatchFolders = false });
        auto.Watch(LibraryPart.Games, [new FolderWatch(@"D:\Games", "games", Subfolders: true)]);
        Assert.Empty(_watcher.Watched);
        Assert.False(_watcher.HasListener);
    }

    [Fact]
    public void The_same_folders_again_are_not_armed_again()
    {
        using var auto = Make();
        auto.Watch(LibraryPart.Games, [new FolderWatch(@"D:\Games", "games", Subfolders: true)]);
        auto.Watch(LibraryPart.Games, [new FolderWatch(@"D:\Games", "games", Subfolders: true)]);
        Assert.Equal(1, _watcher.Calls);
    }

    [Fact]
    public void A_failed_look_is_logged_and_the_next_one_still_comes()
    {
        using var auto = new LibraryAutoRefresh(new RefreshTimings { FolderGap = TimeSpan.Zero }, () => _now, a => a(), _log.Logger, _watcher);
        int runs = 0;
        auto.SetRunner(LibraryPart.Games, _ => { runs++; return Task.FromException(new IOException("disk gone")); });
        auto.Started();
        Assert.True(_log.Any("library: games: the look failed: disk gone"));
        auto.FolderChanged(LibraryPart.Games, "a change");
        Advance(auto, TimeSpan.FromSeconds(5));
        Assert.Equal(2, runs);
    }

    public sealed class FakeFolderChanges : IFolderChanges
    {
        public IReadOnlyList<FolderWatch> Watched { get; private set; } = [];
        public int Calls { get; private set; }
        public IReadOnlyList<string> NotConnected => [];
        public event Action<FolderChange>? Changed;
        public bool HasListener => Changed is not null;
        public void Watch(IReadOnlyList<FolderWatch> folders) { Watched = folders; Calls++; }
        public void Raise(FolderChange c) => Changed?.Invoke(c);
        public void Dispose() { }
    }
}

/// <summary>Which folders are watched for games: Steam's libraries (manifests and libraryfolders.vdf) and the GameFolders.</summary>
public sealed class LibraryWatchFoldersTests
{
    [Fact]
    public void Every_steam_library_and_every_game_folder_is_watched_once()
    {
        var files = new FakeLibraryFiles()
            .Add(@"C:\Steam\steamapps\libraryfolders.vdf", "\"libraryfolders\"\n{\n \"0\" { \"path\" \"C:\\\\Steam\" }\n \"1\" { \"path\" \"E:\\\\SteamLibrary\" }\n}")
            .AddDir(@"E:\SteamLibrary\steamapps");
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", "C:/Steam");
        var watches = LibraryWatchFolders.ForGames(files, registry, new LibraryScanOptions { GameFolders = [@"D:\Games", @"D:\Games\"] });

        Assert.Equal([@"C:\Steam\steamapps", @"E:\SteamLibrary\steamapps", @"D:\Games"], watches.Select(w => w.Path));
        Assert.All(watches, w => Assert.Equal("games", w.Tag));
        Assert.Equal(LibraryWatchFolders.SteamPatterns, watches[0].Patterns);
        Assert.False(watches[0].Subfolders);
        Assert.True(watches[2].Subfolders); // a game copied in: its .exe arrives in a subfolder
    }

    [Fact]
    public void No_steam_and_no_game_folders_means_nothing_to_watch()
    {
        Assert.Empty(LibraryWatchFolders.ForGames(new FakeLibraryFiles(), new NoRegistry(), new LibraryScanOptions()));
        Assert.Empty(LibraryWatchFolders.ForFilms(["", "  "]));
        var films = Assert.Single(LibraryWatchFolders.ForFilms([@"D:\movies\", @"D:\movies"]));
        Assert.True(films.Subfolders && films.Writes); // a film still copying counts
    }
}

/// <summary>One game from two sources is one tile (LibraryScan.KeepOneOfEachGame), and the other copy keeps its history.</summary>
public sealed class DuplicateGameTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly LogLines _log = new();

    private static Game G(GameStore store, string id, string name, TimeSpan storePlay = default) => new()
    {
        Id = Game.MakeId(store, id), Store = store, StoreId = id, Name = name, InstallDirectory = $@"X:\{store}\{id}", StorePlayTime = storePlay,
    };

    private static ImportResult R(GameStore store, params Game[] games) => new(store, true, games, [], []);

    [Fact]
    public void A_steam_copy_and_a_folder_copy_with_no_play_time_keep_the_steam_one()
    {
        var steam = G(GameStore.Steam, "1145360", "Hades");
        var folder = G(GameStore.Folder, @"d:\games\hades", "HADES ");
        var kept = LibraryScan.KeepOneOfEachGame([R(GameStore.Steam, steam), R(GameStore.Folder, folder)], null, _log.Logger);
        Assert.Equal([steam.Id], kept.SelectMany(r => r.Games).Select(g => g.Id));
        Assert.True(_log.Any("library: duplicate: Hades is in Steam and Folder; kept the Steam copy (steam:1145360) because neither has more play time"));
        Assert.True(_log.Any("the Folder copy (folder:d:\\games\\hades) is left out and kept only for its history"));
    }

    [Fact]
    public void The_copy_with_play_time_wins_whether_the_store_or_the_library_counted_it()
    {
        var steam = G(GameStore.Steam, "1", "The Witcher 3: Wild Hunt");
        var folder = G(GameStore.Folder, @"d:\games\witcher", "The Witcher 3 Wild Hunt");
        // Played through Maru from the folder: the saved library has the time.
        var kept = LibraryScan.KeepOneOfEachGame([R(GameStore.Steam, steam), R(GameStore.Folder, folder)],
            id => id == folder.Id ? TimeSpan.FromHours(30) : TimeSpan.Zero, _log.Logger);
        Assert.Equal([folder.Id], kept.SelectMany(r => r.Games).Select(g => g.Id));
        Assert.True(_log.Any("because it has the play time (30 h against 0 min)"));

        // GOG's own figure against an unplayed Epic copy.
        var epic = G(GameStore.Epic, "x", "Cyberpunk 2077");
        var gog = G(GameStore.Gog, "y", "Cyberpunk 2077™", storePlay: TimeSpan.FromHours(2));
        kept = LibraryScan.KeepOneOfEachGame([R(GameStore.Epic, epic), R(GameStore.Gog, gog)], null, _log.Logger);
        Assert.Equal([gog.Id], kept.SelectMany(r => r.Games).Select(g => g.Id));
    }

    [Fact]
    public void Different_games_and_two_apps_in_one_store_are_left_alone()
    {
        var a = G(GameStore.Steam, "1", "Hades");
        var b = G(GameStore.Steam, "2", "Hades"); // a demo or a test branch: Steam's own business
        var c = G(GameStore.Folder, @"d:\games\hades ii", "Hades II");
        var results = new List<ImportResult> { R(GameStore.Steam, a, b), R(GameStore.Folder, c) };
        Assert.Same(results, LibraryScan.KeepOneOfEachGame(results, null, _log.Logger));
        Assert.Equal("hadesii", LibraryScan.SameGameKey("Hades II"));
        Assert.Equal("", LibraryScan.SameGameKey("™"));
    }

    [Fact]
    public void A_folder_copy_saved_before_is_marked_not_installed_and_keeps_its_history()
    {
        var folder = G(GameStore.Folder, @"d:\games\hades", "Hades");
        var lib = new InMemoryGameLibrary();
        lib.Merge([R(GameStore.Folder, folder)], Now);
        lib.RecordPlay(folder.Id, Now, TimeSpan.FromMinutes(5));
        var steam = G(GameStore.Steam, "1145360", "Hades", storePlay: TimeSpan.FromHours(12)); // the Steam copy is the one played

        var scan = LibraryScan.KeepOneOfEachGame([R(GameStore.Steam, steam), R(GameStore.Folder, folder)], id => lib.Find(id)?.TotalPlayTime ?? TimeSpan.Zero, _log.Logger);
        var summary = lib.Merge(scan, Now.AddDays(1));

        Assert.Equal(1, summary.Added);
        Assert.Equal(1, summary.NoLongerInstalled);
        var kept = lib.Find(folder.Id)!;
        Assert.False(kept.Installed);                       // no second tile
        Assert.Equal(TimeSpan.FromMinutes(5), kept.PlayTime); // its history stays
        Assert.True(lib.Find(steam.Id)!.Installed);
    }

    [Fact]
    public void The_scan_runs_the_duplicate_step_with_the_saved_play_time()
    {
        var steamFiles = new FakeLibraryFiles().Add(@"D:\Games\Portal 2\portal2.exe");
        var steam = new FixedImporter(GameStore.Steam, G(GameStore.Steam, "620", "Portal 2"));
        var scan = LibraryScan.Run([steam, new FolderImporter(steamFiles, [@"D:\Games"])], _log.Logger,
            id => id.StartsWith("folder:", StringComparison.Ordinal) ? TimeSpan.FromHours(1) : TimeSpan.Zero);
        Assert.Equal([GameStore.Folder], scan.Games.Select(g => g.Store));
    }

    private sealed class FixedImporter(GameStore store, params Game[] games) : IGameImporter
    {
        public GameStore Store => store;
        public bool Experimental => false;
        public ImportResult Import() => new(store, true, games, [], []);
    }
}

/// <summary>The games' background refresh: unchanged is invisible, changed shows once, with the quiet toast.</summary>
public sealed class BackgroundRefreshTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private static Game Steam(string id, string name) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name, InstallDirectory = @"C:\Steam\" + name,
        Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    [Fact]
    public async Task An_unchanged_library_raises_nothing_and_a_changed_one_once_with_the_quiet_toast()
    {
        var games = new List<Game> { Steam("1", "A"), Steam("2", "B") };
        var state = new GameLibraryState(new InMemoryGameLibrary(), _ => new LibraryScanResult([new ImportResult(GameStore.Steam, true, [.. games], [], [])]),
            () => Now, Serilog.Core.Logger.None);
        await state.RefreshAsync();
        int version = state.Version, changes = 0;
        var toasts = new List<string?>();
        state.Changed += () => changes++;
        state.UpdatedInBackground += s => toasts.Add(GameLibraryState.QuietToast(s));

        var task = state.RefreshInBackgroundAsync();
        Assert.False(state.IsRefreshing); // nothing on screen says so
        await task;
        Assert.Equal(version, state.Version);
        Assert.Equal(0, changes);
        Assert.Empty(toasts);

        games.RemoveAt(0);
        games.Add(Steam("3", "C"));
        await state.RefreshInBackgroundAsync();
        Assert.Equal(1, changes);
        Assert.Equal(["Library updated: 1 added, 1 removed"], toasts);
        Assert.False(state.Find("steam:1")!.Installed);
    }

    [Fact]
    public async Task Refresh_library_pressed_during_a_background_look_joins_it_and_shows()
    {
        var gate = new TaskCompletionSource();
        var state = new GameLibraryState(new InMemoryGameLibrary(), _ => { gate.Task.Wait(); return new LibraryScanResult([]); }, () => Now, Serilog.Core.Logger.None);
        var quiet = state.RefreshInBackgroundAsync();
        int changes = 0;
        state.Changed += () => changes++;
        var loud = state.RefreshAsync();
        Assert.Same(quiet, loud);
        Assert.True(state.IsRefreshing);
        Assert.Equal(1, changes); // the button now says Refreshing…
        gate.SetResult();
        await loud;
        Assert.False(state.IsRefreshing);
        Assert.Equal(2, changes); // and is put back
    }

    [Theory]
    [InlineData(0, 3, 0, null)]
    [InlineData(2, 0, 0, "Library updated: 2 added")]
    [InlineData(0, 0, 1, "Library updated: 1 removed")]
    public void The_quiet_toast_names_only_what_came_and_went(int added, int updated, int gone, string? expected) =>
        Assert.Equal(expected, GameLibraryState.QuietToast(new LibraryMergeSummary(added, updated, gone, 10)));
}
