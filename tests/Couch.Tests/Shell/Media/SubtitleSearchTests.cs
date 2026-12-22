using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Media.Subtitles;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>A subtitle search that answers from what the test set, counting what was asked.</summary>
public sealed class FakeSubtitleSearch : ISubtitleSearch
{
    public bool HasKey { get; set; } = true;
    public SubtitleQuota? Quota { get; set; }
    public SubtitleSearchOutcome Outcome { get; set; } = new(SubtitleProblem.None, [], "");
    public SubtitleDownload Download { get; set; } = new(SubtitleProblem.None, "1\n00:00:01,000 --> 00:00:02,000\nHello\n"u8.ToArray(), null);
    public List<SubtitleQuery> Searches { get; } = [];
    public List<long> Downloads { get; } = [];

    public Task<SubtitleSearchOutcome> SearchAsync(SubtitleQuery query, CancellationToken ct = default)
    {
        Searches.Add(query);
        return Task.FromResult(Outcome);
    }

    public Task<SubtitleDownload> DownloadAsync(SubtitleResult result, CancellationToken ct = default)
    {
        Downloads.Add(result.FileId);
        if (Download.Quota is { } q) Quota = q;
        return Task.FromResult(Download);
    }

    public static SubtitleResult Result(long id, string lang = "en", bool hash = false, long downloads = 100, bool sdh = false, string? release = null) => new()
    {
        FileId = id, Language = lang, HashMatch = hash, DownloadCount = downloads, HearingImpaired = sdh,
        Release = release ?? $"Sample.Film.1979.Release.{id}.1080p",
    };
}

/// <summary>
/// P6 in the shell: the "Find subtitles" list's states and words, A downloading and keeping the
/// subtitle, and the player's side (the Subtitles tab's "Find subtitles…" line, the subtitle
/// added and shown, subtitles kept in Maru's folder added when the file opens, auto-fetch).
/// </summary>
public sealed class SubtitleSearchTests : IDisposable
{
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";
    private static readonly DateTime Now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maru-p6-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSubtitleSearch _search = new();
    private readonly List<string> _log = [];

    public SubtitleSearchTests() => _w.Add(Film);

    public void Dispose()
    {
        _w.Dispose();
        try { Directory.Delete(_scratch, recursive: true); } catch (IOException) { }
    }

    private SubtitleFinder Finder() => new(_search, new SubtitleFiles(Path.Combine(_scratch, "subtitles")), ListSink.Logger(_log), _ => "8e245d9679d31e12");

    private SubtitleSearchViewModel Vm(SubtitleFinder? finder, SubtitlePreferences? prefs = null) =>
        new(finder, new SubtitleTarget(7, Path.Combine(_scratch, "films", "Alien (1979).mkv"), "Alien") { TmdbId = 348 },
            prefs ?? new SubtitlePreferences(), () => Now, a => a(), ListSink.Logger(_log), TimeZoneInfo.Utc) { For = "Alien" };

    // ---- the list's states ----

    [Fact]
    public async Task No_key_says_where_to_add_one_and_asks_nothing()
    {
        _search.HasKey = false;
        var vm = Vm(Finder());
        await vm.StartAsync();
        Assert.Equal(SubtitleSearchState.NoKey, vm.State);
        Assert.Equal("Add an OpenSubtitles key in Settings › Online artwork and details to find subtitles.", vm.Message);
        Assert.Empty(_search.Searches);
        // No finder at all reads the same.
        var none = Vm(null);
        await none.StartAsync();
        Assert.Equal(SubtitleSearchState.NoKey, none.State);
    }

    [Fact]
    public async Task A_spent_quota_is_said_at_once_with_when_more_come()
    {
        _search.Quota = new SubtitleQuota(0, new DateTime(2026, 11, 15, 23, 30, 0, DateTimeKind.Utc), Now);
        var vm = Vm(Finder());
        await vm.StartAsync();
        Assert.Equal(SubtitleSearchState.QuotaReached, vm.State);
        Assert.Equal("Today's OpenSubtitles downloads are used up; more come after 23:30.", vm.Message);
        Assert.Empty(_search.Searches);
        Assert.Equal("Today's OpenSubtitles downloads are used up; more come tomorrow at 3:30.",
            SubtitleWords.QuotaReached(new DateTime(2026, 11, 16, 3, 30, 0, DateTimeKind.Utc), Now, TimeZoneInfo.Utc));
        Assert.Equal("Today's OpenSubtitles downloads are used up; more come tomorrow.", SubtitleWords.QuotaReached(null, Now, TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(SubtitleProblem.Offline, SubtitleSearchState.Offline, "OpenSubtitles cannot be reached, so check the network and try again.")]
    [InlineData(SubtitleProblem.KeyRefused, SubtitleSearchState.KeyRefused, "OpenSubtitles did not accept the key, so check it in Settings › Online artwork and details.")]
    [InlineData(SubtitleProblem.RateLimited, SubtitleSearchState.RateLimited, "OpenSubtitles asked to wait a moment, so try again in a minute.")]
    [InlineData(SubtitleProblem.ServiceError, SubtitleSearchState.ServiceError, "OpenSubtitles had a problem, so try again later.")]
    public async Task Each_problem_is_one_clear_sentence(SubtitleProblem problem, SubtitleSearchState state, string words)
    {
        _search.Outcome = SubtitleSearchOutcome.Failed(problem);
        var vm = Vm(Finder());
        await vm.StartAsync();
        Assert.Equal(state, vm.State);
        Assert.Equal(words, vm.Message);
        Assert.Single(words.Split(". ", StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task Nothing_found_names_the_languages()
    {
        var vm = Vm(Finder(), new SubtitlePreferences { Languages = ["en", "fr"] });
        await vm.StartAsync();
        Assert.Equal(SubtitleSearchState.NoResults, vm.State);
        Assert.Equal("No English or French subtitles were found for this film.", vm.Message);
        Assert.Equal("No German subtitles were found for this episode.", SubtitleWords.NoResults(["de"], episode: true));
    }

    [Fact]
    public async Task Results_are_ranked_with_the_badge_on_hash_matches_and_the_release_trimmed()
    {
        _search.Outcome = new(SubtitleProblem.None,
        [
            FakeSubtitleSearch.Result(1, downloads: 90000, release: "Alien.1979.Theatrical.720p.WEB.srt"),
            FakeSubtitleSearch.Result(2, hash: true, downloads: 20, sdh: true),
            FakeSubtitleSearch.Result(3, lang: "fr", downloads: 10),
        ], "");
        var vm = Vm(Finder());
        await vm.StartAsync();
        Assert.Equal(SubtitleSearchState.Results, vm.State);
        Assert.Null(vm.Message);
        Assert.Equal(["English · SDH", "English", "French"], vm.Rows.Select(r => r.Title));
        Assert.Equal([true, false, false], vm.Rows.Select(r => r.MatchesFile));
        Assert.Equal("Alien 1979 Theatrical 720p WEB", vm.Rows[1].Release);
        // The search asked with the file's hash and TMDB id.
        Assert.Equal("8e245d9679d31e12", _search.Searches.Single().MovieHash);
        Assert.Equal(348, _search.Searches.Single().TmdbId);
    }

    [Fact]
    public async Task Up_and_Down_move_A_downloads_and_the_list_says_it_is_ready()
    {
        _search.Outcome = new(SubtitleProblem.None, [FakeSubtitleSearch.Result(1, hash: true), FakeSubtitleSearch.Result(2)], "");
        _search.Download = _search.Download with { Quota = new SubtitleQuota(4, Now.AddHours(5), Now) };
        var vm = Vm(Finder());
        var sounds = new List<Couch.Core.Design.UiSound>();
        vm.Sound += sounds.Add;
        SavedSubtitle? saved = null;
        vm.Saved += (s, _) => saved = s;
        await vm.StartAsync();
        Assert.Null(vm.QuotaLine);

        Assert.True(vm.Handle(NavAction.Up));
        Assert.Equal(Couch.Core.Design.UiSound.Bump, sounds[^1]);
        vm.Handle(NavAction.Down);
        Assert.Equal(1, vm.FocusedIndex);
        vm.Handle(NavAction.Down);
        Assert.Equal(1, vm.FocusedIndex);
        vm.Handle(NavAction.Up);
        Assert.True(vm.Handle(NavAction.Activate));
        await vm.Running;

        Assert.Equal([1L], _search.Downloads);
        Assert.Equal(SubtitleSearchState.Saved, vm.State);
        Assert.Equal("English subtitles are ready and show when it plays.", vm.Message);
        Assert.Equal(Path.Combine(_scratch, "subtitles", "7", "Alien (1979).en.srt"), saved!.Path);
        Assert.True(File.Exists(saved.Path));
        Assert.Equal("4 downloads left today", vm.QuotaLine);
        Assert.Equal("1 download left today", SubtitleWords.Left(1));
    }

    [Fact]
    public async Task A_quota_reached_on_download_is_said()
    {
        _search.Outcome = new(SubtitleProblem.None, [FakeSubtitleSearch.Result(1)], "");
        _search.Download = SubtitleDownload.Failed(SubtitleProblem.QuotaReached, new SubtitleQuota(0, new DateTime(2026, 11, 15, 22, 0, 0, DateTimeKind.Utc), Now));
        var vm = Vm(Finder());
        await vm.StartAsync();
        vm.Handle(NavAction.Activate);
        await vm.Running;
        Assert.Equal(SubtitleSearchState.QuotaReached, vm.State);
        Assert.Equal("Today's OpenSubtitles downloads are used up; more come after 22:00.", vm.Message);
    }

    [Fact]
    public async Task B_closes_and_the_shell_keeps_its_own_buttons()
    {
        var vm = Vm(Finder());
        bool closed = false;
        vm.Closed += () => closed = true;
        await vm.StartAsync();
        Assert.False(vm.Handle(NavAction.Menu));
        Assert.False(vm.Handle(NavAction.Y));
        Assert.True(vm.Handle(NavAction.Back));
        Assert.True(closed);
        Assert.True(vm.IsClosed);
        Assert.False(vm.Handle(NavAction.Activate));
    }

    // ---- the player ----

    private PlayerViewModel Player(bool withFinder = true, SubtitlePreferences? prefs = null)
    {
        var film = _w.Library.Films().Single();
        var request = PlayRequest.ForFilm(film, film.Files[0], null);
        var vm = new PlayerViewModel(request, _w.Library, _factory, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger)
        {
            FileMemory = _w.Db,
            SubtitleFinder = withFinder ? Finder() : null,
        };
        if (prefs is not null) vm.SubtitlePreferences = () => prefs;
        vm.Start();
        vm.AttachSurface(1);
        return vm;
    }

    private static void OpenSubtitlesTab(PlayerViewModel vm)
    {
        vm.Handle(NavAction.X);       // the panel on Subtitles
        vm.Handle(NavAction.Down);    // into its lines
    }

    [Fact]
    public void The_subtitles_tab_has_find_subtitles_after_the_tracks_and_timing()
    {
        var vm = Player();
        _factory.Player.SetTracks();
        _factory.Player.Playing(10, 7000);
        OpenSubtitlesTab(vm);
        var labels = vm.Items.Select(i => i.Label).ToList();
        Assert.Equal(["Off", "English", "German", "What did they say?", "Timing", "Find subtitles…", "Size", "Small", "Medium", "Large"], labels);
        Assert.False(vm.Items.Single(i => i.Kind == PanelItemKind.FindSubtitles).StartsGroup); // "What did they say?" starts it
        // Without a search (captures) or for a trailer, no line.
        var none = Player(withFinder: false);
        OpenSubtitlesTab(none);
        Assert.DoesNotContain(none.Items, i => i.Kind == PanelItemKind.FindSubtitles);
    }

    [Fact]
    public async Task A_on_find_subtitles_opens_the_list_over_the_film_and_a_choice_is_added_and_shown()
    {
        _search.Outcome = new(SubtitleProblem.None, [FakeSubtitleSearch.Result(5, hash: true)], "");
        var vm = Player();
        _factory.Player.Playing(10, 7000);
        OpenSubtitlesTab(vm);
        while (vm.Items[vm.FocusedItem].Kind != PanelItemKind.FindSubtitles) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);

        var search = vm.SubtitleSearch;
        Assert.NotNull(search);
        await search!.Running;
        Assert.Equal(SubtitleSearchState.Results, search.State);
        Assert.Equal("Alien", search.For);
        // Presses go to the list while it is open; the film keeps playing.
        int calls = _factory.Player.Calls.Count;
        vm.Handle(NavAction.Left);
        Assert.Equal(calls, _factory.Player.Calls.Count);

        vm.Handle(NavAction.Activate);
        await search.Running;
        Assert.Contains("add subtitle Alien (1979).en.srt eng (shown)", _factory.Player.Calls);
        Assert.Null(vm.SubtitleSearch);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.Contains(vm.Items, i => i.Kind == PanelItemKind.Subtitle && i.IsSelected && i.Label.StartsWith("English", StringComparison.Ordinal));
        // Kept for this file by language, so the next time it opens the same choice is made.
        vm.Handle(NavAction.Back);
        var kept = _w.Db.GetFileSettings(_w.FileId(Film));
        Assert.True(kept!.SubtitleChosen);
        Assert.Equal("eng", kept.SubtitleLanguage);
    }

    [Fact]
    public async Task B_on_the_list_goes_back_to_the_subtitles_tab()
    {
        var vm = Player();
        _factory.Player.Playing(10, 7000);
        OpenSubtitlesTab(vm);
        while (vm.Items[vm.FocusedItem].Kind != PanelItemKind.FindSubtitles) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        await vm.SubtitleSearch!.Running;
        vm.Handle(NavAction.Back);
        Assert.Null(vm.SubtitleSearch);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.Equal(PanelTab.Subtitles, vm.Tab);
        Assert.DoesNotContain(_factory.Player.Calls, c => c.StartsWith("add subtitle", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_long_look_for_subtitles_still_goes_back_to_the_subtitles_tab()
    {
        var vm = Player();
        _factory.Player.Playing(10, 7000);
        vm.Handle(NavAction.Activate); // paused by hand: the options do not hold it themselves
        OpenSubtitlesTab(vm);
        while (vm.Items[vm.FocusedItem].Kind != PanelItemKind.FindSubtitles) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        await vm.SubtitleSearch!.Running;
        _w.Now += TimeSpan.FromMinutes(1);
        vm.Tick();
        vm.Handle(NavAction.Back);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.Equal(PanelTab.Subtitles, vm.Tab);
    }

    [Fact]
    public void Subtitles_kept_in_marus_folder_are_added_when_the_file_opens()
    {
        long fileId = _w.FileId(Film);
        var files = new SubtitleFiles(Path.Combine(_scratch, "subtitles"));
        files.Save(Path.Combine(MediaWorld.Root, Film), fileId, "fr", "1\n00:00:01,000 --> 00:00:02,000\nBonjour\n"u8.ToArray(), besideFilm: false);
        var vm = Player(prefs: new SubtitlePreferences { PreferredSubtitleLanguage = "fra" });
        vm.Preferences = vm.Preferences with { SubtitleLanguage = "fra" };
        _factory.Player.Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "eng", "ac3", true, false, false, true, 6));
        _factory.Player.Playing(10, 7000);

        Assert.Contains("add subtitle Alien (1979).fr.srt fra", _factory.Player.Calls);
        Assert.Single(_factory.Player.Calls, c => c.StartsWith("add subtitle", StringComparison.Ordinal));
        // Added, then chosen by the language setting from mpv's next track list.
        Assert.Contains("subtitle 1", _factory.Player.Calls);
    }

    [Fact]
    public void Subtitles_found_on_the_films_page_show_when_it_plays()
    {
        long fileId = _w.FileId(Film);
        _w.Db.SaveFileSettings(fileId, new FileSettings { SubtitleChosen = true, AudioDelayMs = 50 }); // off the last time
        var files = new SubtitleFiles(Path.Combine(_scratch, "subtitles"));
        files.Save(Path.Combine(MediaWorld.Root, Film), fileId, "en", "1\n00:00:01,000 --> 00:00:02,000\nHello\n"u8.ToArray(), besideFilm: false);
        SubtitleSearchPage.Remember(_w.Db, fileId, "en", _w.Logger);
        Assert.Equal(50, _w.Db.GetFileSettings(fileId)!.AudioDelayMs);

        Player(prefs: new SubtitlePreferences()); // the default: no subtitle language chosen
        _factory.Player.Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "eng", "ac3", true, false, false, true, 6));
        _factory.Player.Playing(10, 7000);
        Assert.Contains("add subtitle Alien (1979).en.srt eng", _factory.Player.Calls);
        Assert.Contains("subtitle 1", _factory.Player.Calls);
    }

    [Fact]
    public void A_second_subtitle_saved_beside_the_film_is_found_again()
    {
        // mpv finds "Alien.en.srt" beside a film by itself, not "Alien.en.2.srt".
        string dir = Path.Combine(_scratch, "films");
        Directory.CreateDirectory(dir);
        string film = Path.Combine(dir, "Alien (1979).mkv");
        var files = new SubtitleFiles(Path.Combine(_scratch, "subtitles"));
        byte[] text = "1\n00:00:01,000 --> 00:00:02,000\nHello\n"u8.ToArray();
        for (int i = 0; i < 3; i++) files.Save(film, 7, "en", text, besideFilm: true);
        File.WriteAllBytes(Path.Combine(dir, "Alien (1979).part.2.mkv"), [1]);
        File.WriteAllBytes(Path.Combine(dir, "Alien (1979) 2.en.2.srt"), text); // another film's
        Assert.Equal(["Alien (1979).en.2.srt", "Alien (1979).en.3.srt"], files.NumberedBeside(film).Select(Path.GetFileName));
        Assert.Empty(files.NumberedBeside(Path.Combine(_scratch, "gone", "x.mkv")));
        Assert.Equal("en", SubtitleFiles.LanguageOf(files.NumberedBeside(film)[0]));
    }

    [Fact]
    public async Task Auto_fetch_adds_the_hash_match_when_the_language_is_missing()
    {
        _search.Outcome = new(SubtitleProblem.None, [FakeSubtitleSearch.Result(9, hash: true), FakeSubtitleSearch.Result(10, downloads: 99999)], "");
        var prefs = new SubtitlePreferences { AutoFetch = true, PreferredSubtitleLanguage = "eng" };
        var vm = Player(prefs: prefs);
        _factory.Player.Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "eng", "ac3", true, false, false, true, 6));
        _factory.Player.Subtitles.Add(new MediaTrack(1, TrackKind.Subtitle, null, "deu", "subrip", false, false, false, false, null));
        _factory.Player.Playing(10, 7000);
        await vm.AutoFetchTask;

        Assert.Equal([9L], _search.Downloads);
        Assert.True(_search.Searches.Single().HashOnly);
        Assert.Contains("add subtitle Alien (1979).en.srt eng (shown)", _factory.Player.Calls);
        Assert.Contains(_w.Log, l => l.Contains("fetching subtitles in the background: no English subtitles in the file", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Auto_fetch_stays_off_by_default_and_never_runs_when_the_language_is_there()
    {
        var off = Player(prefs: new SubtitlePreferences { PreferredSubtitleLanguage = "eng" });
        _factory.Player.Playing(10, 7000);
        _factory.Player.SetTracks();
        await off.AutoFetchTask;
        Assert.Empty(_search.Searches);
        Assert.False(new Couch.Core.Settings.CouchSettings().AutoFetchSubtitles);
        Assert.False(new Couch.Core.Settings.CouchSettings().SaveSubtitlesNextToFilm);

        var there = Player(prefs: new SubtitlePreferences { AutoFetch = true, PreferredSubtitleLanguage = "eng" });
        _factory.Player.Playing(10, 7000);
        await there.AutoFetchTask;
        Assert.Empty(_search.Searches);
        Assert.Contains(_w.Log, l => l.Contains("no subtitle fetched: the file already has English subtitles", StringComparison.Ordinal));
    }

    [Fact]
    public void Find_subtitles_is_offered_on_a_film_or_episode_but_not_a_trailer()
    {
        var film = _w.Library.Films().Single();
        var play = new Play(PlayRequest.ForFilm(film, film.Files[0], null));
        Assert.Equal("Find subtitles", SubtitleSearchPage.Choice(null!, play, null)!.Title);
        Assert.Equal("IconSubtitles", SubtitleSearchPage.Choice(null!, play, null)!.Icon);
        Assert.Null(SubtitleSearchPage.Choice(null!, new Play(PlayRequest.ForTrailer(film, @"D:\Media\Films\Alien-trailer.mkv")), null));
        Assert.Null(SubtitleSearchPage.Choice(null!, new OpenFilm(film.Id), null));
        Assert.Null(SubtitleSearchPage.Choice(null!, null, null));
    }

    [Fact]
    public async Task The_keys_page_has_an_opensubtitles_row_and_its_test_is_one_harmless_get()
    {
        const string key = "TESTKEY-p6-keys-page-1234";
        var store = new Couch.Tests.Settings.MemoryKeys();
        var vm = new Couch.Shell.Pages.Settings.ApiKeysViewModel(store, null, new Couch.Shell.Pages.Settings.HttpApiKeyTester(new HttpClient(new ScriptedHttp())), ListSink.Logger(_log));
        Assert.Contains(vm.Rows, r => r.Name == Couch.Core.Secrets.ApiKeyNames.OpenSubtitles && r.Label == "OpenSubtitles key" && r.Origin == "not set");
        Assert.Null(vm.Enter(Couch.Core.Secrets.ApiKeyNames.OpenSubtitles, key));
        Assert.Equal("••••••••1234", vm.Row(Couch.Core.Secrets.ApiKeyNames.OpenSubtitles).Masked);
        Assert.DoesNotContain(_log, l => l.Contains(key, StringComparison.Ordinal));
        // The account is never a row: the owner sets it himself, and it is redacted like the keys.
        Assert.DoesNotContain(vm.Rows, r => r.Name.StartsWith("OpenSubtitles:User", StringComparison.Ordinal) || r.Name.StartsWith("OpenSubtitles:Pass", StringComparison.Ordinal));
        Assert.Contains(Couch.Core.Secrets.ApiKeyNames.OpenSubtitlesPassword, Couch.Core.Secrets.ApiKeyNames.All);
        Assert.Contains(Couch.Core.Secrets.ApiKeyNames.OpenSubtitlesUsername, Couch.Core.Secrets.ApiKeyNames.All);

        var http = new ScriptedHttp().Json(HttpMethod.Get, "infos/formats", "{\"data\":{\"output_formats\":[\"srt\"]}}");
        var tester = new Couch.Shell.Pages.Settings.HttpApiKeyTester(new HttpClient(http));
        var config = Couch.Core.Secrets.ApiKeySources.Build(store);
        var (ok, message) = await tester.TestAsync(Couch.Core.Secrets.ApiKeyNames.OpenSubtitles, config);
        Assert.True(ok);
        Assert.Equal("OpenSubtitles accepted the key.", message);
        var seen = Assert.Single(http.Seen);
        Assert.Equal(HttpMethod.Get, seen.Method);
        Assert.Equal("https://api.opensubtitles.com/api/v1/infos/formats", seen.Uri.ToString());
        Assert.Equal(key, seen.Headers["Api-Key"]);
        Assert.StartsWith("Maru v", seen.Headers["User-Agent"]);
    }

    [Fact]
    public void Settings_feed_the_preferences()
    {
        var p = SubtitleServices.From(new Couch.Core.Settings.CouchSettings
        {
            SubtitleDownloadLanguages = "auto", PreferredSubtitleLanguage = "fra", PreferHearingImpairedSubtitles = true,
            SaveSubtitlesNextToFilm = true, AutoFetchSubtitles = true,
        });
        Assert.Equal(["fr"], p.Languages);
        Assert.True(p.PreferHearingImpaired && p.SaveBesideFilm && p.AutoFetch);
        Assert.Equal("fra", p.PreferredSubtitleLanguage);
    }
}
