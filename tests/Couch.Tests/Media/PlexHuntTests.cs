using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Secrets;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Plex;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Plex;
using Couch.Tests.Library;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Media;

/// <summary>Plex bugs found in the bug hunt of 2026-12-17. No network.</summary>
public class PlexHuntTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);

    private sealed class MemoryKeys : IApiKeys
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }

    /// <summary>A server whose answers can change, fail, or wait until the test lets them go.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = new()
        {
            ["/identity"] = "{}",
            ["/library/sections/1/all?type=1"] = PlexSamples.Films,
            ["/library/sections/2/all?type=2"] = PlexSamples.Shows,
            ["/library/sections/2/all?type=3"] = PlexSamples.Seasons,
            ["/library/sections/2/all?type=4"] = PlexSamples.Episodes,
            ["/library/sections"] = PlexSamples.Sections,
            ["/:/"] = "",
            ["api/v2/user"] = """{"username":"noah"}""",
            ["api/v2/resources"] = PlexSamples.Resources,
        };

        public Dictionary<string, HttpStatusCode> Failing { get; } = [];
        public (string Url, TaskCompletionSource Reached, TaskCompletionSource Go)? Held { get; set; }
        private readonly List<string> _asked = [];
        public string[] Asked { get { lock (_asked) return [.. _asked]; } }
        public int Count(string part) => Asked.Count(u => u.Contains(part, StringComparison.Ordinal));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            lock (_asked) _asked.Add(url);
            if (Held is { } held && url.Contains(held.Url, StringComparison.Ordinal))
            {
                held.Reached.TrySetResult();
                await held.Go.Task;
            }
            foreach (var (part, status) in Failing)
                if (url.Contains(part, StringComparison.Ordinal)) return new HttpResponseMessage(status) { Content = new StringContent("{}") };
            var answer = Answers.Where(a => url.Contains(a.Key, StringComparison.Ordinal)).OrderByDescending(a => a.Key.Length).Select(a => a.Value).FirstOrDefault();
            return answer is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }

    private static PlexServer Sample() => PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement)[0];

    private static PlexLibrary Make(Server http, Func<DateTime>? now = null, IApiKeys? keys = null) =>
        new(new PlexAccount(keys ?? new MemoryKeys(), new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None), Sample(), Serilog.Core.Logger.None, now ?? (() => Now));

    private static Task Load(PlexLibrary library) => library.LoadAsync(CancellationToken.None);

    // ---- an answer for the sign-in before ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_answer_for_the_account_signed_out_of_leaves_the_new_one_alone(bool refused)
    {
        var http = new Server();
        var keys = new MemoryKeys();
        keys.Set(ApiKeyNames.PlexToken, "first");
        var account = new PlexAccount(keys, new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None);
        var held = ("api/v2/user", new TaskCompletionSource(), new TaskCompletionSource());
        http.Held = held;
        var late = account.RefreshAsync();
        await held.Item2.Task;

        account.SignOut();
        Assert.False(account.Refreshing);
        keys.Set(ApiKeyNames.PlexToken, "second");
        http.Held = null;
        http.Answers["api/v2/user"] = """{"username":"mia"}""";
        await account.RefreshAsync();
        Assert.Equal("mia", account.AccountName);

        http.Answers["api/v2/user"] = """{"username":"noah"}""";
        if (refused) http.Failing["api/v2/user"] = HttpStatusCode.Unauthorized;
        held.Item3.SetResult();
        await late;
        Assert.Equal("mia", account.AccountName);
        Assert.NotEmpty(account.Servers);
        Assert.Null(account.Problem);
        Assert.Equal("second", keys.Get(ApiKeyNames.PlexToken));
    }

    // ---- a file that is no longer on the server ----

    [Fact]
    public void Progress_for_a_streamed_file_no_library_knows_never_reaches_the_folders_database()
    {
        var folders = new DatabaseMediaLibrary(MediaDatabase.OpenInMemory(Serilog.Core.Logger.None));
        var watch = new CombinedMediaLibrary(folders, () => []);
        watch.SavePlayState(-5, new PlayState(600, 7200, 0, Now));
        watch.SetWatched([-5], true);
        Assert.Equal(PlayState.None, watch.GetPlayState(-5));
    }

    [Fact]
    public async Task A_film_whose_file_the_server_replaced_while_it_plays_still_keeps_its_place()
    {
        var http = new Server();
        var library = Make(http);
        await Load(library);
        long playing = library.Films()[0].Files[0].Id;

        http.Answers["/library/sections/1/all?type=1"] = PlexSamples.Films.Replace("9001", "9777");
        await Load(library);
        Assert.NotEqual(playing, library.Films()[0].Files[0].Id);

        library.SavePlayState(playing, new PlayState(1800, 7020, 0, Now));
        await library.Sending;
        Assert.Equal(1800, library.Films()[0].State.ResumeSeconds);
        Assert.Equal(1, http.Count("time=1800000"));
    }

    // ---- a read stopped because a video opened ----

    [Fact]
    public async Task A_read_stopped_for_a_video_keeps_the_list_and_is_no_failure()
    {
        var http = new Server();
        var library = Make(http);
        await Load(library);
        var (reached, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        http.Held = ("type=4", reached, go);
        using var stop = new CancellationTokenSource();
        var read = library.LoadAsync(stop.Token);
        await reached.Task;
        stop.Cancel();
        go.SetResult();

        await Assert.ThrowsAnyAsync<Exception>(() => read);
        Assert.NotEmpty(library.Films());
        Assert.False(library.Unreachable);
        Assert.Null(library.Problem);
        http.Held = null;
        await Load(library);
        Assert.NotEmpty(library.Shows());
    }

    // ---- a server that does not answer for a moment ----

    [Fact]
    public async Task One_failed_read_keeps_the_film_playing_and_its_progress_going_to_the_server()
    {
        var http = new Server();
        var library = Make(http);
        await Load(library);
        long file = library.Films()[0].Files[0].Id;

        http.Failing["/library/sections"] = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Load(library));

        library.SavePlayState(file, new PlayState(1800, 7020, 0, Now));
        await library.Sending;
        Assert.Equal(1, http.Count("time=1800000"));
        Assert.StartsWith("http", library.Films()[0].Files[0].Path);
        Assert.NotNull(library.Client);
    }

    [Fact]
    public async Task Progress_the_server_did_not_take_is_kept_and_sent_once_it_answers_again()
    {
        var http = new Server();
        var library = Make(http);
        await Load(library);
        long file = library.Films()[0].Files[0].Id;

        http.Failing["/:/"] = HttpStatusCode.ServiceUnavailable;
        library.SavePlayState(file, new PlayState(1800, 7020, 0, Now));
        await library.Sending;
        http.Failing.Clear();
        int before = http.Count("time=1800000");

        await Load(library);
        await library.Sending;
        Assert.Equal(1800, library.Films()[0].State.ResumeSeconds);
        Assert.Equal(before + 1, http.Count("time=1800000"));

        // Told once: the next read takes the server's word again.
        await Load(library);
        await library.Sending;
        Assert.Equal(before + 1, http.Count("time=1800000"));
        Assert.Equal(600, library.Films()[0].State.ResumeSeconds);
    }

    [Fact]
    public async Task A_film_watched_while_the_server_is_being_read_stays_watched()
    {
        var http = new Server();
        var library = Make(http);
        await Load(library);
        long file = library.Films()[0].Files[0].Id;

        http.Held = ("type=4", new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
        var reading = Load(library);
        await http.Held.Value.Reached.Task;
        library.SetWatched([file], true);
        await library.Sending;
        http.Held.Value.Go.SetResult();
        await reading;

        Assert.True(library.Films()[0].State.Watched);
        Assert.Null(library.Films()[0].State.ResumeSeconds);
        Assert.Equal(1, http.Count("scrobble"));
    }

    [Fact]
    public async Task A_server_that_keeps_refusing_the_sign_in_is_not_asked_about_in_a_loop()
    {
        var keys = new MemoryKeys();
        keys.Set(ApiKeyNames.PlexToken, "account-token");
        var http = new Server { Failing = { ["/library/sections"] = HttpStatusCode.Unauthorized } };
        var now = Now;
        var library = Make(http, () => now, keys);
        for (int i = 0; i < 3; i++) await Assert.ThrowsAsync<PlexSignedOutException>(() => Load(library));
        Assert.Equal(1, http.Count("api/v2/user"));
        now = now.AddMinutes(10);
        await Assert.ThrowsAsync<PlexSignedOutException>(() => Load(library));
        Assert.Equal(2, http.Count("api/v2/user"));
    }

    [Fact]
    public async Task An_account_plex_tv_could_not_say_the_servers_of_is_looked_at_again()
    {
        var keys = new MemoryKeys();
        var http = new Server { Failing = { ["api/v2/"] = HttpStatusCode.ServiceUnavailable } };
        var account = new PlexAccount(keys, new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None);
        Assert.False(account.NeedsLook); // signed out
        keys.Set(ApiKeyNames.PlexToken, "account-token");
        await account.RefreshAsync();
        Assert.True(account.NeedsLook);
        http.Failing.Clear();
        await account.RefreshAsync();
        Assert.False(account.NeedsLook);
        Assert.Single(account.Servers);
    }

    [Fact]
    public async Task An_item_the_server_lists_twice_is_one_film()
    {
        var http = new Server();
        using var doc = JsonDocument.Parse(PlexSamples.Films);
        string film = doc.RootElement.GetProperty("MediaContainer").GetProperty("Metadata")[0].GetRawText();
        http.Answers["/library/sections/1/all?type=1"] = $$$"""{"MediaContainer":{"Metadata":[{{{film}}},{{{film}}}]}}""";
        var library = Make(http);
        await Load(library);
        Assert.Single(library.Films());
    }

    [Fact]
    public void A_server_that_moved_is_reached_at_its_new_address()
    {
        var keeper = new PlexLibraryKeeper();
        var http = new Server();
        var old = Sample();
        var account = new PlexAccount(new MemoryKeys(), new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None);
        var first = keeper.Get(old, () => new PlexLibrary(account, old, Serilog.Core.Logger.None), Serilog.Core.Logger.None);
        var moved = new PlexServer(old.Name, old.MachineId, old.Owned, old.OwnerName, old.AccessToken, [new PlexConnection(new Uri("http://192.168.1.77:32400"), true, false, false)]);
        var again = keeper.Get(moved, () => throw new InvalidOperationException("made again"), Serilog.Core.Logger.None);
        Assert.Same(first, again);
        Assert.Equal("192.168.1.77", Assert.Single(again.Server.Connections).Uri.Host);
    }

    // ---- a film in two parts ----

    private const string TwoParts = """
    {"MediaContainer":{"Metadata":[
      {"ratingKey":"101","type":"movie","title":"Ben-Hur","year":1959,"duration":12000000,"viewOffset":7000000,"addedAt":1700000000,
       "Media":[{"Part":[
         {"id":9001,"key":"/library/parts/9001/1/cd1.mkv","size":1,"duration":6000000,"file":"/f/Ben-Hur cd1.mkv"},
         {"id":9002,"key":"/library/parts/9002/1/cd2.mkv","size":1,"duration":6000000,"file":"/f/Ben-Hur cd2.mkv"}]}]}]}}
    """;

    [Fact]
    public async Task A_film_in_two_parts_resumes_in_the_right_one_and_is_watched_only_after_the_last()
    {
        var http = new Server();
        http.Answers["/library/sections/1/all?type=1"] = TwoParts;
        var library = Make(http);
        await Load(library);

        // 7,000 s into the film is 1,000 s into its second part.
        var film = library.Films()[0];
        Assert.Equal(film.Files[1].Id, film.CurrentFile!.Id);
        Assert.Equal(1000, film.State.ResumeSeconds);

        // The first part played through: not the film, which goes on at the second.
        library.SavePlayState(film.Files[0].Id, new PlayState(null, 6000, 1, Now));
        await library.Sending;
        Assert.Equal(0, http.Count("scrobble"));
        Assert.Equal(1, http.Count("time=6000000"));
        Assert.Equal(film.Files[1].Id, library.Films()[0].CurrentFile!.Id);

        library.SavePlayState(film.Files[1].Id, new PlayState(500, 6000, 0, Now));
        await library.Sending;
        Assert.Equal(1, http.Count("time=6500000"));

        library.SavePlayState(film.Files[1].Id, new PlayState(null, 6000, 1, Now));
        await library.Sending;
        Assert.Equal(1, http.Count("/:/scrobble"));
        Assert.True(library.Films()[0].State.Watched);
    }

    [Fact]
    public async Task The_players_saves_on_the_way_never_call_a_film_in_two_parts_watched_early_nor_leave_it_unfinished()
    {
        // Round 3: the player saves every 10 s, each time from the count read when the file opened.
        var http = new Server();
        http.Answers["/library/sections/1/all?type=1"] = TwoParts;
        var library = Make(http);
        await Load(library);
        var film = library.Films()[0];
        long cd1 = film.Files[0].Id, cd2 = film.Files[1].Id;

        library.SavePlayState(cd1, new PlayState(5520, 6000, 1, Now)); // past 90 %: the count is up, the place still kept
        library.SavePlayState(cd1, new PlayState(null, 6000, 1, Now)); // past 95 %
        library.SavePlayState(cd1, new PlayState(null, 6000, 1, Now)); // the end
        await library.Sending;
        Assert.Equal(0, http.Count("/:/scrobble"));
        film = library.Films()[0];
        Assert.False(film.State.Watched);
        Assert.Equal(cd2, film.CurrentFile!.Id);
        Assert.True(film.AtLaterPart); // so Continue watching has it, and Play starts the second part

        library.SavePlayState(cd2, new PlayState(null, 6000, 0, Now)); // stopped in its first minute
        Assert.True(library.Films()[0].AtLaterPart);

        library.SavePlayState(cd2, new PlayState(5520, 6000, 1, Now));
        library.SavePlayState(cd2, new PlayState(null, 6000, 1, Now));
        library.SavePlayState(cd2, new PlayState(null, 6000, 1, Now));
        await library.Sending;
        Assert.Equal(1, http.Count("/:/scrobble"));
        Assert.True(library.Films()[0].State.Watched);
    }

    // ---- logos ----

    private sealed class Busy : IMetadataClient
    {
        public bool Down { get; set; } = true;
        public List<int> Asked { get; } = [];
        public bool IsAvailable => true;
        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);
        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
        public Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default)
        {
            Asked.Add(tmdbId);
            if (Down && tmdbId == 2) throw new MetadataUnavailableException("TMDB asked to slow down (429)");
            return Task.FromResult<RemoteExtras?>(new RemoteExtras(null, null, [], LogoUrl: $"https://image.tmdb.org/{tmdbId}.png"));
        }
        public Task<RemoteExtras?> GetShowExtrasAsync(int tmdbId, CancellationToken ct = default) => Task.FromResult<RemoteExtras?>(null);
    }

    [Fact]
    public async Task TMDB_asking_to_slow_down_keeps_the_logos_so_far_and_the_rest_come_later()
    {
        var films = Enumerable.Range(1, 3).Select(i => new PlexItem(i.ToString(), "movie", "Film " + i) { TmdbId = i }).ToList();
        var logos = new PlexLogos(null);
        var tmdb = new Busy();
        int heard = 0;
        logos.Changed += () => heard++;
        await logos.FetchAsync(films, () => tmdb, Serilog.Core.Logger.None);
        Assert.Equal("https://image.tmdb.org/1.png", logos.Get(films[0]));
        Assert.Equal(1, heard);
        tmdb.Down = false;
        await logos.FetchAsync(films, () => tmdb, Serilog.Core.Logger.None);
        Assert.Equal("https://image.tmdb.org/3.png", logos.Get(films[2]));
    }

    // ---- the sign-in page ----

    private static (PlexAccount Account, Server Http) SignIn(string pin, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var http = new Server();
        http.Answers["api/v2/pins"] = pin;
        return (new PlexAccount(new MemoryKeys(), new HttpClient(http), "1.0", a => Avalonia.Threading.Dispatcher.UIThread.Post(a), Serilog.Core.Logger.None,
            delay ?? ((_, ct) => Task.Delay(Timeout.Infinite, ct))), http);
    }

    private const string Pin = """{"id":7,"code":"WXYZ","expiresIn":900,"createdAt":"2026-12-12T20:00:00Z","expiresAt":"2026-12-12T20:15:00Z"}""";

    private static void Until(Func<bool> done) => Headless.Until(done);

    [Fact]
    public void Coming_back_to_the_sign_in_page_gets_a_code_that_is_waited_for() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (account, http) = SignIn(Pin);
        ui.Show(new Border { Child = new Button() });
        var page = ui.Show(new PlexSignInPage(account, _ => { }, () => Now), "plex");
        Until(() => http.Count("api/v2/pins/7") == 1);
        ui.Navigate("search");
        ui.Press(Couch.Shell.Input.NavAction.Back);
        Until(() => http.Count("api/v2/pins/7") == 2);
        Assert.Same(page, ui.Frame.CurrentPage);
        Assert.Equal(2, http.Count("api/v2/pins/7"));
    });

    [Fact]
    public void A_PC_clock_that_runs_ahead_does_not_make_every_code_a_dead_one() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (account, http) = SignIn(Pin);
        ui.Show(new PlexSignInPage(account, _ => { }, () => Now.AddHours(3)), "plex");
        Until(() => http.Count("api/v2/pins/7") > 0);
        Headless.Until(() => http.Count("api/v2/pins") > 3, seconds: 1); // it must not: only a moment to see that
        Assert.Equal(1, http.Asked.Count(u => u.EndsWith("api/v2/pins", StringComparison.Ordinal)));
        Assert.Equal(1, http.Count("api/v2/pins/7"));
    });

    [Fact]
    public void Signing_out_on_the_page_shows_a_new_code() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (account, http) = SignIn(Pin);
        http.Answers["api/v2/pins/7"] = """{"id":7,"code":"WXYZ","authToken":"account-token"}""";
        var page = (PlexSignInPage)ui.Show(new PlexSignInPage(account, _ => { }, () => Now), "plex");
        Until(() => account.SignedIn && account.Servers.Count > 0);
        http.Answers["api/v2/pins/7"] = Pin;
        account.SignOut();
        bool CodeShown() => page.ShownCode == "WXYZ" && page.GetVisualDescendants().OfType<CouchButton>().Any(b => Equals(b.Content, "New code"));
        Until(CodeShown);
        Assert.True(CodeShown());
    });

    [Fact]
    public void Signing_in_is_said_on_the_page() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (account, http) = SignIn(Pin);
        http.Answers["api/v2/pins/7"] = """{"id":7,"code":"WXYZ","authToken":"account-token"}""";
        var page = ui.Show(new PlexSignInPage(account, _ => { }, () => Now), "plex");
        bool Said() => page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Signed in to Plex");
        Until(Said);
        Assert.True(Said());
    });

    [Fact]
    public void Looking_again_for_servers_keeps_the_cursor_on_look_again() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (account, http) = SignIn(Pin);
        http.Answers["api/v2/pins/7"] = """{"id":7,"code":"WXYZ","authToken":"account-token"}""";
        var page = ui.Show(new PlexSignInPage(account, _ => { }, () => Now), "plex");
        Until(() => account.SignedIn && account.Servers.Count > 0 && !account.Refreshing);
        Headless.Settle();
        page.GetVisualDescendants().OfType<CouchButton>().Single(b => Equals(b.Content, "Look again")).Focus(Avalonia.Input.NavigationMethod.Directional);
        int changes = 0;
        account.Changed += () => changes++;
        ui.Press(Couch.Shell.Input.NavAction.Activate);
        Until(() => changes >= 2 && !account.Refreshing);
        Headless.Settle();
        Assert.True(changes >= 2);
        Assert.Equal("Look again", (ui.Focused as CouchButton)?.Content);
    });
}
