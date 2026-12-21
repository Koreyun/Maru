using Couch.Core.Displays;
using Couch.Media.Playback;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// P8's player hooks with a fake player and a fake match: the file is held paused until its
/// frame rate is known and the TV has switched, then plays; every way out puts the rate back.
/// </summary>
public sealed class PlayerRefreshRateTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private readonly FakeRefresh _refresh = new();

    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";

    public PlayerRefreshRateTests() => _w.Add(Ep1, Ep2, Film);

    public void Dispose() => _w.Dispose();

    private FakePlayer P => _factory.Player;

    private sealed class FakeRefresh : IRefreshMatch
    {
        public bool On { get; set; } = true;
        public List<string> Calls { get; } = [];
        public TaskCompletionSource<RefreshSwitch>? Pending { get; set; }
        public bool Throws { get; set; }
        public RefreshSwitch Result { get; set; } = new(true, new DisplayMode(3840, 2160, RefreshRate.Ntsc(24)), "");

        public bool Wanted() => On;

        public Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note)
        {
            Calls.Add($"switch {fps?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"} for {what}");
            if (Throws) throw new InvalidOperationException("the driver went away");
            if (Result.Note is { } n) note(n);
            return Pending?.Task ?? Task.FromResult(Result);
        }

        public Task RestoreAsync(string why)
        {
            Calls.Add($"restore ({why})");
            return Task.CompletedTask;
        }
    }

    private PlayerViewModel Started(PlayRequest request, bool hook = true)
    {
        var vm = new PlayerViewModel(request, _w.Library, _factory, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        if (hook) vm.RefreshMatch = _refresh;
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        return vm;
    }

    private PlayRequest FilmRequest()
    {
        var f = _w.Library.Films().Single();
        return PlayRequest.ForFilm(f, f.Files[0], null);
    }

    private PlayRequest EpisodeRequest(string path)
    {
        var show = _w.Library.Shows().Single();
        return PlayRequest.ForEpisode(show, show.Episodes.Single(x => x.FileId == _w.FileId(path)), null);
    }

    [Fact]
    public void The_film_is_held_paused_until_the_TV_has_switched_then_plays()
    {
        _refresh.Pending = new();
        P.FrameRate = 23.976;
        var vm = Started(FilmRequest());

        Assert.Equal("open Alien (1979).mkv (held paused)", P.Calls[0]);
        P.Paused(); // mpv loaded it, paused on its first picture

        Assert.Equal(["switch 23.976 for Alien, 1979"], _refresh.Calls);
        Assert.Equal("Matching the TV to 23.976 Hz", vm.RefreshNote);
        Assert.DoesNotContain("play", P.Calls);

        _refresh.Pending.SetResult(_refresh.Result); // switched, and the resync pause is over

        Assert.Equal("play", P.Calls[^1]);
        Assert.Null(vm.RefreshNote);
    }

    [Fact]
    public void A_pause_pressed_while_the_film_is_held_keeps_it_paused_after_the_match()
    {
        _refresh.Pending = new();
        var vm = Started(FilmRequest());
        vm.TogglePause(); // still loading: it used to start the film, while the TV was changing
        Assert.DoesNotContain("toggle pause", P.Calls);
        Assert.True(vm.IsPaused);
        P.Paused();
        _refresh.Pending.SetResult(_refresh.Result);
        Assert.DoesNotContain("play", P.Calls);
        Assert.True(vm.IsPaused);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("options")]
    [InlineData("away")]
    [InlineData("pause")]
    public void While_the_TV_changes_rate_whatever_pauses_the_film_keeps_it_from_starting(string what)
    {
        _refresh.Pending = new();
        var vm = Started(FilmRequest());
        P.Paused(); // loaded: the TV is being switched
        switch (what)
        {
            case "menu": vm.WindowAbove(true, "the quick menu opened"); break;
            case "options": vm.Handle(NavAction.Down); break;
            case "away": vm.PauseFor("the TV went to another app"); break;
            case "pause": vm.Handle(NavAction.Activate); break;
        }
        _refresh.Pending.SetResult(_refresh.Result);
        Assert.DoesNotContain("play", P.Calls);
        Assert.DoesNotContain("toggle pause", P.Calls);
        Assert.True(vm.IsPaused);

        // Closing what paused it plays on; a pause pressed, or an app on the TV, waits for A.
        if (what == "menu") vm.WindowAbove(false, "the quick menu closed");
        else if (what == "options") vm.Handle(NavAction.Back);
        else vm.Handle(NavAction.Activate);
        Assert.Single(P.Calls, c => c is "play" or "toggle pause");
        Assert.False(vm.IsPaused);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("options")]
    public void Opened_and_closed_again_while_the_TV_changes_rate_the_film_waits_for_the_TV(string what)
    {
        _refresh.Pending = new();
        var vm = Started(FilmRequest());
        P.Paused();
        if (what == "menu") { vm.WindowAbove(true, "the quick menu opened"); vm.WindowAbove(false, "the quick menu closed"); }
        else { vm.Handle(NavAction.Down); vm.Handle(NavAction.Back); }
        Assert.DoesNotContain("play", P.Calls);
        _refresh.Pending.SetResult(_refresh.Result);
        Assert.Equal("play", P.Calls[^1]);
    }

    [Fact]
    public void Without_matching_the_film_opens_and_plays_as_before()
    {
        _refresh.On = false;
        Started(FilmRequest());
        P.Playing(0, 6000);
        Assert.Equal("open Alien (1979).mkv", P.Calls[0]);
        Assert.DoesNotContain(_refresh.Calls, c => c.StartsWith("switch"));
        Assert.DoesNotContain("play", P.Calls);
    }

    [Fact]
    public void Without_a_hook_nothing_changes()
    {
        var vm = Started(FilmRequest(), hook: false);
        P.Playing(0, 6000);
        vm.Leave();
        Assert.Equal("open Alien (1979).mkv", P.Calls[0]);
        Assert.Empty(_refresh.Calls);
    }

    [Fact]
    public void The_match_runs_once_per_file_not_on_every_pause()
    {
        P.FrameRate = 25;
        var vm = Started(FilmRequest());
        P.Paused();
        P.Playing(1, 6000);
        P.Paused();
        P.Playing(2, 6000);
        Assert.Single(_refresh.Calls, c => c.StartsWith("switch"));
    }

    [Fact]
    public void Stopping_puts_the_TV_rate_back()
    {
        P.FrameRate = 23.976;
        var vm = Started(FilmRequest());
        P.Paused();
        P.Playing(10, 6000);
        vm.Leave();
        Assert.Equal("restore (the film stopped)", _refresh.Calls[^1]);
    }

    [Fact]
    public void Back_during_the_resync_pause_restores_and_never_plays()
    {
        _refresh.Pending = new();
        var vm = Started(FilmRequest());
        P.Paused();
        vm.Leave();
        _refresh.Pending.SetResult(_refresh.Result);

        Assert.Contains("restore (the film stopped)", _refresh.Calls);
        Assert.DoesNotContain("play", P.Calls);
        Assert.Null(vm.RefreshNote);
    }

    [Fact]
    public void A_file_that_cannot_play_puts_the_rate_back()
    {
        var vm = Started(FilmRequest());
        P.Error("The file could not be opened.");
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        Assert.Equal("restore (the film could not play)", _refresh.Calls[^1]);
    }

    [Fact]
    public void The_next_episode_is_matched_again_without_putting_the_rate_back_between()
    {
        P.FrameRate = 23.976;
        var vm = Started(EpisodeRequest(Ep1));
        P.Paused();
        P.Playing(3000, 3300);
        P.FrameRate = 25;
        P.EndOfFile(3300);

        Assert.Equal("open Severance S01E02.mkv (held paused)", P.Calls.Last(c => c.StartsWith("open")));
        P.Paused();
        Assert.Equal(2, _refresh.Calls.Count(c => c.StartsWith("switch")));
        Assert.Contains("switch 25 for", _refresh.Calls[^1]);
        Assert.DoesNotContain(_refresh.Calls, c => c.StartsWith("restore"));
    }

    [Fact]
    public void A_failed_match_still_plays_the_film()
    {
        _refresh.Throws = true;
        var vm = Started(FilmRequest());
        P.Paused();
        Assert.Equal("play", P.Calls[^1]);
        Assert.Null(vm.RefreshNote);
    }

    [Fact]
    public void No_switch_needed_plays_at_once_without_a_note()
    {
        _refresh.Result = new RefreshSwitch(false, null, "");
        var vm = Started(FilmRequest());
        P.Paused();
        Assert.Equal("play", P.Calls[^1]);
        Assert.Null(vm.RefreshNote);
    }
}
