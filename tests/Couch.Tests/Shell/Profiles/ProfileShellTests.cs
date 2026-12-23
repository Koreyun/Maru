using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Browse;
using Couch.Core.Displays;
using Couch.Core.Power;
using Couch.Core.Profiles;
using Couch.Library.Games;
using Couch.Media.Data;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Profiles;
using Couch.Shell.Pages.Search;
using Couch.Tests.Fakes;
using Couch.Tests.Shell.Media;
using Couch.Tests.Shell.Ui;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Profiles;

/// <summary>
/// Item 20 in the shell: a Kids profile's limits on every screen (games, films, shows, Search,
/// Continue, the smart rows), each profile's own favourites and Continue, the PIN pad and
/// "Who's watching?", and a Kids profile without Settings, web apps or Shut down. Item 10's
/// precedence: a film's own picture settings over matching the TV to the film.
/// </summary>
public class ProfileShellTests
{
    private static readonly UserProfile Mia = new() { Id = "mia", Name = "Mia", Picture = "teal", Kids = true, Limits = new RatingLimits { Esrb = "E10+", Pegi = "7", CanadianFilm = "PG" } };
    private static readonly UserProfile Sam = new() { Id = "sam", Name = "Sam", Picture = "blue" };

    private static Game Rated(string id, string name, string? board, string? label, DateTime? played = null) =>
        Steam(id, name, lastPlayed: played) with { Info = new GameInfo { AgeRating = board is null ? null : new AgeRating(board, label!) } };

    private static readonly Game[] Library =
    [
        Rated("1", "Mario Kart", "PEGI", "3", Now.AddHours(-1)),
        Rated("2", "Doom Eternal", "PEGI", "18", Now.AddHours(-2)),
        Rated("3", "Minecraft", "ESRB", "E10+", Now.AddDays(-2)),
        Rated("4", "Halo", "ESRB", "M"),
        Rated("5", "No rating", null, null, Now.AddDays(-3)),
    ];

    private static (GameLibraryState State, ProfilesShell Profiles) Games(string current)
    {
        var profiles = ProfilesShell.InMemory([Mia, Sam], current);
        var state = State(Library);
        state.Profile = () => profiles.Scope;
        state.ProfileFavourite = profiles.SetFavourite;
        state.Reload();
        return (state, profiles);
    }

    // ---- a Kids profile's limits ----

    [Fact]
    public void A_Kids_profile_sees_only_games_inside_its_limits_on_every_games_screen()
    {
        var (state, _) = Games("mia");
        Assert.Equal(["Mario Kart", "Minecraft"], state.Games.Select(g => g.Name));
        Assert.Null(state.Find("steam:2"));
        // Search reads the same games.
        Assert.Equal(["Mario Kart", "Minecraft"], SearchSources.Games(state.Games).Select(i => i.Title));
        // So do the smart rows.
        Assert.DoesNotContain(GameSmartCollections.Games(SmartCollection.RecentlyPlayed, state.Games, null, Now), g => g.Name == "Doom Eternal");
        Assert.Contains(GameSmartCollections.Games(SmartCollection.RecentlyPlayed, State(Library).Games, null, Now), g => g.Name == "Doom Eternal");
    }

    [Fact]
    public void Everyone_sees_the_whole_library_and_an_adult_profile_too()
    {
        Assert.Equal(5, Games(UserProfile.EveryoneId).State.Games.Count);
        Assert.Equal(5, Games("sam").State.Games.Count);
    }

    [Fact]
    public void Kids_Continue_holds_only_what_the_child_played_inside_its_limits()
    {
        var (state, profiles) = Games("mia");
        Assert.Empty(new HomeViewModel(state, profile: () => profiles.Scope).ContinueItems()); // Mia has played nothing yet

        profiles.Record(ProfileSession.Game, TitleKeys.Game("steam:3"), Now.AddMinutes(-50), Now.AddMinutes(-20));
        profiles.Record(ProfileSession.Game, TitleKeys.Game("steam:2"), Now.AddMinutes(-90), Now.AddMinutes(-60)); // somehow; still hidden
        state.Reload();
        var row = new HomeViewModel(state, profile: () => profiles.Scope).ContinueItems();
        Assert.Equal(["Minecraft"], row.Select(i => i.Game!.Name));
        Assert.Equal(Now.AddMinutes(-20), row[0].About.ActivityUtc);
    }

    [Fact]
    public void Favourites_are_each_profile_own_and_Everyone_keeps_the_library_mark()
    {
        var (state, profiles) = Games("sam");
        state.SetFavourite("steam:1", true);
        Assert.True(state.Find("steam:1")!.Favourite);

        profiles.Choose(UserProfile.Everyone, "test");
        state.Reload();
        Assert.False(state.Find("steam:1")!.Favourite); // the library's own mark was never touched
    }

    [Fact]
    public void Continue_removals_are_each_profile_own()
    {
        var profiles = ProfilesShell.InMemory([Sam], "sam");
        var everyone = new InMemoryContinueDismissals();
        var store = profiles.Dismissals(everyone);
        store.Dismiss("film:4", Now);
        Assert.Empty(everyone.All());
        Assert.True(store.All().ContainsKey("film:4"));
        profiles.Choose(UserProfile.Everyone, "test");
        Assert.Empty(store.All());
        store.Dismiss("film:5", Now);
        Assert.True(everyone.All().ContainsKey("film:5"));
    }

    private static MediaDatabase? _lastDb;

    private static MediaShell Media(Func<ProfileScope> scope)
    {
        var world = new MediaWorld().Add(@"Films\Alien (1979)\Alien (1979).mkv", @"Films\Moana (2016)\Moana (2016).mkv", @"Films\Heat (1995)\Heat (1995).mkv",
            @"Shows\Bluey\Season 1\Bluey S01E01.mkv", @"Shows\Severance\Season 1\Severance S01E01.mkv");
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), world.Logger);
        scan.Start();
        scan.Completion.Wait();
        foreach (var f in world.Db.Films())
            world.Db.SetFilmExtras(f.Id, new MediaExtras(Certification: f.Title switch { "Alien" => new AgeRating("CA", "18A"), "Moana" => new AgeRating("CA", "G"), _ => null }));
        foreach (var s in world.Db.Shows())
            world.Db.SetShowExtras(s.Id, new MediaExtras(Certification: s.Title == "Bluey" ? new AgeRating("CA", "C") : new AgeRating("US", "TV-MA")));
        _lastDb = world.Db;
        return new MediaShell(world.Db, scan, new NoPlayers(), new ArtworkLoader(world.Logger), world.Logger) { Capture = true, Profile = scope };
    }

    private sealed class NoPlayers : IPlayerFactory
    {
        public PlayerProblem? Check() => null;
        public Couch.Media.Playback.IPlayer Create(long windowHandle) => throw new NotSupportedException();
    }

    [Fact]
    public void A_Kids_profile_sees_only_films_and_shows_inside_its_limits_in_the_library_and_in_Search()
    {
        var profiles = ProfilesShell.InMemory([Mia], "mia");
        var shell = Media(() => profiles.Scope);
        var db = _lastDb!;
        Assert.Equal(["Moana"], shell.Library.Films().Select(f => f.Title));
        Assert.Equal(["Bluey"], shell.Library.Shows().Select(s => s.Title));
        var alien = db.Films().Single(f => f.Title == "Alien").Id;
        Assert.Null(shell.Library.Film(alien)); // its details page cannot open either
        Assert.Equal(["Moana", "Bluey"], SearchSources.Media(db, profiles.Scope.AllowsWatch).Select(i => i.Title));

        profiles.Choose(UserProfile.Everyone, "test");
        Assert.Equal(3, shell.Library.Films().Count);
        Assert.Equal(5, SearchSources.Media(db, profiles.Scope.AllowsWatch).Count());
    }

    [Fact]
    public void Unrated_films_follow_the_setting()
    {
        var files = new Couch.Core.IO.MemoryFileSystem();
        var store = new ProfileStore(files, @"M:\p.json", Serilog.Core.Logger.None);
        store.Save(new ProfileList { Profiles = [UserProfile.Everyone, Mia], Last = "mia" });
        bool unrated = true;
        var profiles = new ProfilesShell(store, new ProfileDataStore(files, @"M:\p", Serilog.Core.Logger.None),
            new PinLock(new Couch.Tests.Profiles.ProfileRulesTests.FakeDpapi(), () => Now), () => unrated, () => Now, Serilog.Core.Logger.None);
        var shell = Media(() => profiles.Scope);
        Assert.Equal(["Heat", "Moana"], shell.Library.Films().Select(f => f.Title).Order());
    }

    // ---- switching ----

    [Fact]
    public void Leaving_a_Kids_profile_needs_the_PIN_and_wrong_tries_lock_the_pad()
    {
        var now = Now;
        var profiles = ProfilesShell.InMemory([Mia, Sam], "mia", () => now, pin: "2468");
        Assert.True(profiles.NeedsPin(Sam));
        Assert.True(profiles.NeedsPin(UserProfile.Everyone));
        Assert.False(profiles.NeedsPin(Mia));
        Assert.Equal(PinOutcome.Wrong, profiles.TryPin("1111").Outcome);
        Assert.Equal(PinOutcome.Wrong, profiles.TryPin("1111").Outcome);
        Assert.Equal(PinOutcome.Locked, profiles.TryPin("1111").Outcome);
        Assert.Equal(PinOutcome.Locked, profiles.TryPin("2468").Outcome);
        now += PinLock.FirstLock;
        Assert.True(profiles.TryPin("2468").Ok);

        profiles.Choose(Sam, "test");
        Assert.False(profiles.NeedsPin(Mia)); // into a Kids profile needs nothing
    }

    [Fact]
    public void The_PIN_pad_checks_the_fourth_digit_and_says_what_went_wrong() => Headless.Run(() =>
    {
        var profiles = ProfilesShell.InMemory([Mia, Sam], "mia", pin: "2468");
        bool right = false;
        var page = new PinPage(profiles, Sam, () => right = true, capture: true);
        Assert.Equal(11, page.Keys.Count); // 1 to 9, 0, Delete
        page.TypeText("13");
        Assert.Equal(2, page.Typed);
        Assert.True(page.HandleAction(NavAction.Back)); // B deletes a digit first
        Assert.Equal(1, page.Typed);
        page.TypeText("579");
        Assert.False(right);
        Assert.Equal(0, page.Typed);
        Assert.Equal("That is not the PIN. 2 more tries.", page.Message);
        page.TypeText("2468");
        Assert.True(right);
        Assert.False(page.HandleAction(NavAction.Back)); // nothing typed: B goes back
    });

    [Fact]
    public void Who_is_watching_shows_every_profile_and_marks_the_ones_behind_the_PIN() => Headless.Run(() =>
    {
        var profiles = ProfilesShell.InMemory([Mia, Sam], "mia");
        var asked = new List<string>();
        var page = new WhoIsWatchingPage(profiles, p => asked.Add("chose " + p.Name), p => asked.Add("pin for " + p.Name), capture: true);
        Assert.Equal(["Everyone", "Mia", "Sam"], page.Avatars.Select(a => a.ProfileName));
        Assert.Equal(["PIN", "Kids", "PIN"], page.Avatars.Select(a => a.Note));
        page.Avatars[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        page.Avatars[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["pin for Sam", "chose Mia"], asked);
    });

    [Fact]
    public void With_only_Everyone_nobody_is_asked()
    {
        Assert.False(ProfilesShell.InMemory().AskWho);
        Assert.True(ProfilesShell.InMemory([Sam]).AskWho);
    }

    // ---- what a Kids profile does not have ----

    private sealed class PowerHost(bool kids) : IPowerHost
    {
        public bool TvControl => true;
        public Task<bool> Request(PowerAction action, string why) => Task.FromResult(true);
        public SleepTimer Timer { get; } = new(Serilog.Core.Logger.None);
        public PlayingNow? Playing => null;
        public DateTime UtcNow => Now;
        public bool ShutDownHidden => kids;
    }

    [Fact]
    public void A_Kids_profile_has_no_Shut_down_in_Power()
    {
        Assert.DoesNotContain(PowerChoice.ShutDown, new PowerMenuModel(new PowerHost(kids: true), Serilog.Core.Logger.None).Choices);
        Assert.Contains(PowerChoice.ShutDown, new PowerMenuModel(new PowerHost(kids: false), Serilog.Core.Logger.None).Choices);
        Assert.Contains(PowerChoice.Restart, new PowerMenuModel(new PowerHost(kids: true), Serilog.Core.Logger.None).Choices);
    }

    [Fact]
    public void A_Kids_profile_has_no_Settings_in_the_menu_nor_as_a_tab_and_Power_offers_Switch_profile() => Headless.Run(() =>
    {
        bool asked = false;
        using var ui = new ShellUi { SettingsHidden = true, Profiles = ("Mia", () => asked = true) };
        ui.Power = new ShellPower(ui.Frame, _ => Task.FromResult(true), () => true, Serilog.Core.Logger.None) { HideShutDown = () => true };
        ui.Route(ShellRoutes.Search, () => new Border());
        ui.Show(new Border(), ShellRoutes.Home);
        ui.Press(NavAction.Menu);
        ui.Choose("Go to");
        Assert.DoesNotContain("Settings", ui.MenuRows);
        ui.Menu!.Back();
        ui.Choose("Power");
        Assert.Equal(ProfileFlow.SwitchProfile, ui.MenuRows[0]);
        Assert.Equal("Mia", ui.Panel!.Pressables.OfType<CouchListRow>().First().Value);
        Assert.DoesNotContain("Shut down", ui.MenuRows);
        ui.Choose(ProfileFlow.SwitchProfile);
        Assert.True(asked);
        Assert.False(ui.Menu.IsOpen);
    });

    [Fact]
    public void Kids_Home_hides_the_web_apps_row()
    {
        var profiles = ProfilesShell.InMemory([Mia], "mia");
        Func<IReadOnlyList<Couch.Core.WebApps.WebApp>> apps = () => profiles.Scope.WebAppsHidden ? [] : Couch.Core.WebApps.WebAppCatalog.BuiltIns;
        Assert.DoesNotContain(new HomeViewModel(State(Library), apps: apps, profile: () => profiles.Scope).Rows, r => r.Space == HomeSpace.Apps);
        profiles.Choose(UserProfile.Everyone, "test");
        Assert.Contains(new HomeViewModel(State(Library), apps: apps).Rows, r => r.Space == HomeSpace.Apps);
    }

    // ---- sheets never hold more rows than they can ----

    [Fact]
    public void A_sheet_with_too_many_rows_folds_the_rest_behind_More()
    {
        var rows = Enumerable.Range(1, 10).Select(i => new MenuChoice("Row " + i, null, () => { })).ToList();
        IReadOnlyList<MenuChoice>? opened = null;
        var folded = Sheets.Fold(rows, rest => opened = rest);
        Assert.Equal(Sheets.MaxRows, folded.Count);
        Assert.Equal(Sheets.More, folded[^1].Title);
        Assert.Equal("4 more", folded[^1].Value);
        folded[^1].Choose();
        Assert.Equal(["Row 7", "Row 8", "Row 9", "Row 10"], opened!.Select(r => r.Title));
        Assert.Equal(7, Sheets.Fold(rows.Take(7).ToList(), _ => { }).Count);
    }

    // ---- item 10: a film's own picture settings and the refresh-rate match ----

    private sealed class FakeMatch : IRefreshMatch
    {
        public List<string> Calls { get; } = [];
        public bool Wanted() => true;
        public Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note) { Calls.Add("match"); return Task.FromResult(RefreshSwitch.None); }
        public Task RestoreAsync(string why) { Calls.Add("restore rate"); return Task.CompletedTask; }
    }

    private static (TitleProfilesShell Titles, FakeTvPicture Picture, FakeWorld World) Titles()
    {
        var w = new FakeWorld();
        w.Displays.Arrangement = "tv";
        var picture = new FakeTvPicture(w);
        var switcher = new TitleProfileSwitcher(() => w.Settings, () => picture, () => w.Audio, () => true, w.Files, () => w.Paths.TitleProfile, w.Log);
        return (new TitleProfilesShell(new InMemoryTitleProfiles(), switcher, () => picture.Tv.Modes, () => w.Audio.PlaybackDevices(), () => 0, w.Log), picture, w);
    }

    private static PlayRequest Film(long id) => new(1, @"D:\Media\Alien.mkv", "Alien", null, null) { FilmId = id };

    private sealed class ClosesMeanwhile : IRefreshMatch
    {
        public Func<Task>? Close;
        public int Switched;
        public bool Wanted() => true;
        public Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note) { Switched++; return Task.FromResult(RefreshSwitch.None); }
        public async Task RestoreAsync(string why) { if (Close is { } c) { Close = null; await c(); } }
    }

    [Fact]
    public async Task A_player_closed_while_the_last_films_rate_goes_back_leaves_the_TV_as_it_was()
    {
        var (titles, picture, _) = Titles();
        titles.Set(TitleKeys.Film(7), new TitleProfile { Rate = "24" });
        var inner = new ClosesMeanwhile();
        var hook = titles.Around(inner);
        hook.Opening(Film(7));
        inner.Close = () => hook.RestoreAsync("the player closed");

        await hook.SwitchAsync(23.976, "Alien", _ => { });

        Assert.Equal(new DisplayMode(3840, 2160, RefreshRate.Whole(60)), picture.Tv.Current);
        Assert.Equal(0, inner.Switched);
    }

    [Fact]
    public void Many_profiles_all_stay_on_the_screen() => Headless.Run(() =>
    {
        var many = Enumerable.Range(1, 10).Select(i => new UserProfile { Id = "p" + i, Name = "Person " + i }).ToArray();
        using var ui = new Couch.Tests.Shell.Ui.ShellUi();
        var page = (WhoIsWatchingPage)ui.Show(new WhoIsWatchingPage(ProfilesShell.InMemory(many), _ => { }, _ => { }, capture: true));
        Headless.Settle();
        var boxes = page.Avatars.Select(a => FocusController.LayoutBox(a, page)!.Value).ToList();
        Assert.Equal(11, boxes.Count);
        Assert.All(boxes, b => Assert.True(b.Left >= 0 && b.Right <= 1920 && b.Top >= 0 && b.Bottom <= 1080, b.ToString()));
    });

    [Fact]
    public async Task A_film_profile_that_sets_the_mode_wins_over_matching_the_TV_to_the_film()
    {
        var (titles, picture, _) = Titles();
        titles.Set(TitleKeys.Film(7), new TitleProfile { Rate = "24" });
        var inner = new FakeMatch();
        var hook = titles.Around(inner);
        hook.Opening(Film(7));
        Assert.True(hook.Wanted());

        await hook.SwitchAsync(23.976, "Alien", _ => { });

        Assert.Equal(["restore rate"], inner.Calls); // an earlier episode's rate goes first; no match
        Assert.Equal(new DisplayMode(3840, 2160, RefreshRate.Whole(24)), picture.Tv.Current);

        await hook.RestoreAsync("the film stopped");
        Assert.Equal(["restore rate", "restore rate"], inner.Calls);
        Assert.Equal(new DisplayMode(3840, 2160, RefreshRate.Whole(60)), picture.Tv.Current);
    }

    [Fact]
    public async Task A_film_profile_with_only_HDR_or_sound_leaves_the_match_to_run_after_it()
    {
        var (titles, picture, _) = Titles();
        titles.Set(TitleKeys.Film(7), new TitleProfile { Hdr = true });
        var inner = new FakeMatch();
        var hook = titles.Around(inner);
        hook.Opening(Film(7));
        await hook.SwitchAsync(23.976, "Alien", _ => { });
        Assert.Equal(["match"], inner.Calls);
        Assert.True(picture.Tv.Hdr.On);
        await hook.RestoreAsync("the film stopped");
        Assert.Equal(["match", "restore rate"], inner.Calls); // the film's rate first, then the profile
        Assert.False(picture.Tv.Hdr.On);
    }

    [Fact]
    public async Task A_film_without_a_profile_is_matched_as_before_and_a_trailer_has_none()
    {
        var (titles, picture, _) = Titles();
        var inner = new FakeMatch();
        var hook = titles.Around(inner);
        hook.Opening(Film(8));
        await hook.SwitchAsync(23.976, "Heat", _ => { });
        Assert.Equal(["match"], inner.Calls);
        Assert.Empty(picture.Changes);

        titles.Set(TitleKeys.Film(9), new TitleProfile { Rate = "24" });
        hook.Opening(Film(9) with { IsExtra = true });
        await hook.SwitchAsync(23.976, "Trailer", _ => { });
        Assert.Empty(picture.Changes);
    }

    [Fact]
    public void The_Picture_and_sound_sheet_shows_each_value_and_offers_the_TV_modes() => Headless.Run(() =>
    {
        var (titles, _, _) = Titles();
        var origin = new Border();
        string key = TitleKeys.Game("steam:1");
        Assert.Equal(["Resolution", "Refresh rate", "HDR", "Sound"], PictureAndSoundSheet.Rows(origin, titles, key, "A").Select(r => r.Title));
        Assert.Equal([PictureAndSoundSheet.TvOwn, PictureAndSoundSheet.TvOwn, PictureAndSoundSheet.AsItIs, PictureAndSoundSheet.CouchSound],
            PictureAndSoundSheet.Rows(origin, titles, key, "A").Select(r => r.Value));
        Assert.Equal([PictureAndSoundSheet.TvOwn, "3840 x 2160", "2560 x 1440", "1920 x 1080"], PictureAndSoundSheet.SizeChoices(origin, titles, key, "A").Select(c => c.Title));

        titles.Set(key, new TitleProfile { Width = 1920, Height = 1080, Rate = "120", Hdr = false });
        var rows = PictureAndSoundSheet.Rows(origin, titles, key, "A");
        Assert.Equal(["1920 x 1080", "120 Hz", "Off", PictureAndSoundSheet.CouchSound], rows.Take(4).Select(r => r.Value));
        Assert.Equal(PictureAndSoundSheet.Reset, rows[^1].Title);
        Assert.Equal([PictureAndSoundSheet.TvOwn, "60 Hz", "120 Hz"], PictureAndSoundSheet.RateChoices(origin, titles, key, "A").Select(c => c.Title));
        Assert.True(PictureAndSoundSheet.RateChoices(origin, titles, key, "A")[2].Current);
        Assert.Equal("Set", PictureAndSoundSheet.Summary(titles.Get(key)));
    });
}
