using Couch.Core.Audio;
using Couch.Tests.Fakes;

namespace Couch.Tests.Audio;

/// <summary>Music pauses for a game or a film and plays again after (FEATURE-GAPS-2026-11-19, batch item 2).</summary>
public class MusicPauseTests
{
    private sealed class FakeSessions : IMediaSessions
    {
        public Dictionary<string, bool> Playing { get; } = new();
        public Dictionary<string, long> Changes { get; } = new();
        public List<string> Calls { get; } = [];

        /// <summary>Someone pressed play or pause on it: only a play is counted (WindowsMediaSessions).</summary>
        public void ByHand(string id, bool playing) { Playing[id] = playing; if (playing) Changes[id] = Changes.GetValueOrDefault(id) + 1; }

        public Task<IReadOnlyList<MediaSessionInfo>> ListAsync() =>
            Task.FromResult<IReadOnlyList<MediaSessionInfo>>([.. Playing.Select(p => new MediaSessionInfo(p.Key, p.Value, Changes.GetValueOrDefault(p.Key)))]);

        /// <summary>How many more times a pause or play on this session says yes and does nothing (Windows answering, the app not).</summary>
        public Dictionary<string, int> Stubborn { get; } = new();

        private bool Ignores(string id)
        {
            if (Stubborn.GetValueOrDefault(id) <= 0) return false;
            Stubborn[id]--;
            return true;
        }

        public Task<bool> PauseAsync(string id)
        {
            Calls.Add("pause " + id);
            if (!Playing.ContainsKey(id)) return Task.FromResult(false);
            if (Ignores(id)) return Task.FromResult(true);
            Playing[id] = false; // a pause is not counted
            return Task.FromResult(true);
        }

        public Task<bool> PlayAsync(string id)
        {
            Calls.Add("play " + id);
            if (!Playing.ContainsKey(id)) return Task.FromResult(false);
            if (Ignores(id)) return Task.FromResult(true);
            Playing[id] = true;
            Changes[id] = Changes.GetValueOrDefault(id) + 1;
            return Task.FromResult(true);
        }
    }

    // The restart window, opened by the test.
    private TaskCompletionSource _window = new();

    private readonly FakeSessions _sessions = new();
    private readonly List<string> _log = [];
    private bool _on = true;

    private MusicPause Make(bool live = true) => new(_sessions, () => _on, live, ListSink.Logger(_log),
        delay: t => t == MusicPause.RestartWindow ? _window.Task : Task.CompletedTask);

    [Fact]
    public async Task A_pause_windows_said_was_done_but_that_did_not_take_is_done_once_more()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _sessions.Stubborn["Spotify.exe"] = 1; // says yes, plays on
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]);
        Assert.Equal(["pause Spotify.exe", "pause Spotify.exe"], _sessions.Calls);
        Assert.Contains(_log, l => l.Contains("Spotify.exe still played") && l.Contains("paused once more"));
        Assert.Equal(["Spotify.exe"], music.Paused);

        _sessions.Calls.Clear();
        _sessions.Stubborn["Spotify.exe"] = 1;
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Equal(["play Spotify.exe", "play Spotify.exe"], _sessions.Calls);
        Assert.Contains(_log, l => l.Contains("Spotify.exe was still paused") && l.Contains("played once more"));
    }

    [Fact]
    public async Task Only_once_more_then_it_is_left_and_said()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _sessions.Stubborn["Spotify.exe"] = 5;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.Equal(2, _sessions.Calls.Count); // never a third try
        Assert.Contains(_log, l => l.Contains("still plays after a second pause; left as it is"));
    }

    [Fact]
    public async Task A_pause_that_took_is_not_asked_again_and_a_dry_run_never_checks()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.Equal(["pause Spotify.exe"], _sessions.Calls);

        var dry = new FakeSessions();
        dry.Playing["Spotify.exe"] = true;
        var log = new List<string>();
        var quiet = new MusicPause(dry, () => true, live: false, ListSink.Logger(log), delay: _ => Task.CompletedTask);
        quiet.GameStarted("steam:1");
        await quiet.Idle;
        Assert.Empty(dry.Calls);
        Assert.DoesNotContain(log, l => l.Contains("once more"));
    }

    [Fact]
    public async Task A_session_the_person_takes_over_in_the_quick_menu_is_never_played_again_by_maru()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _sessions.Playing["Chrome"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.Equal(["Chrome", "Spotify.exe"], music.Paused.Order());

        // Mid-game, from the quick menu's Now playing: Spotify is the person's now (they may leave it paused).
        music.TookOver("Spotify.exe");
        Assert.Equal(["Chrome"], music.Paused);
        Assert.Contains(_log, l => l.Contains("the person took over Spotify"));
        music.TookOver("Spotify.exe"); // twice: nothing more
        music.TookOver("MSEdge"); // a press for a session the pause does not hold: said, with what it holds
        Assert.Contains(_log, l => l.Contains("pressed for MSEdge") && l.Contains("holds Chrome"));

        _sessions.Calls.Clear();
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.Equal(["play Chrome"], _sessions.Calls); // only what Maru still holds
        Assert.False(_sessions.Playing["Spotify.exe"]);
    }

    // ---- Spotify restarting during the game (an audit, no code change: the rules already hold) ----

    [Fact]
    public async Task Spotify_restarting_under_a_new_session_is_never_touched_and_the_old_one_is_let_go()
    {
        _sessions.Playing["Spotify.exe#1"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        // Mid-game: Spotify closes and comes back as a new session, playing (the user, or Spotify itself).
        _sessions.Playing.Remove("Spotify.exe#1");
        _sessions.Playing["Spotify.exe#2"] = true;
        _sessions.Calls.Clear();
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.Empty(_sessions.Calls); // nothing paused or played: Maru never paused the new one
        Assert.True(_sessions.Playing["Spotify.exe#2"]);
        Assert.Contains(_log, l => l.Contains("Spotify.exe#1 has closed"));
        Assert.Empty(music.Paused);
    }

    [Fact]
    public async Task Spotify_back_under_the_same_session_and_playing_is_left_as_it_is()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        _sessions.ByHand("Spotify.exe", playing: true); // restarted and playing again before the game ended
        _sessions.Calls.Clear();
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.Empty(_sessions.Calls); // never played a second time, never paused
        Assert.Contains(_log, l => l.Contains("Spotify.exe was played by hand meanwhile, left as it is"));
    }

    [Fact]
    public async Task Spotify_back_under_the_same_session_but_paused_plays_again_as_it_was_before_the_game()
    {
        // A restart that comes back paused, with no play pressed since (its count of plays unchanged):
        // it was playing before the game, so it plays again after, as if nothing had happened.
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        _sessions.Playing.Remove("Spotify.exe");
        _sessions.Playing["Spotify.exe"] = false;
        _sessions.Calls.Clear();
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.Equal(["play Spotify.exe"], _sessions.Calls);
        Assert.True(_sessions.Playing["Spotify.exe"]);
    }

    [Fact]
    public async Task What_plays_pauses_for_a_game_and_plays_again_after()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _sessions.Playing["Chrome"] = false;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]);
        Assert.Equal(["pause Spotify.exe"], _sessions.Calls); // the paused browser tab is left alone
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.False(_sessions.Playing["Chrome"]);             // never started what was not playing
        Assert.Equal(["pause Spotify.exe", "play Spotify.exe"], _sessions.Calls);
    }

    [Fact]
    public async Task Nothing_playing_means_nothing_paused_and_nothing_started()
    {
        _sessions.Playing["Spotify.exe"] = false;
        var music = Make();
        music.PlayerChanged(true);
        music.PlayerChanged(false);
        await music.Idle;
        Assert.Empty(_sessions.Calls);
        Assert.False(_sessions.Playing["Spotify.exe"]);
    }

    [Fact]
    public async Task A_film_after_a_game_keeps_it_paused_until_both_are_done()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        music.PlayerChanged(true);
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]); // the film still plays
        music.PlayerChanged(false);
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Equal(["pause Spotify.exe", "play Spotify.exe"], _sessions.Calls);
    }

    [Fact]
    public async Task Music_played_or_closed_by_hand_meanwhile_is_left_as_it_is()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _sessions.Playing["Music"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        _sessions.ByHand("Spotify.exe", true);   // played again by hand during the game
        _sessions.Playing.Remove("Music");       // closed
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.DoesNotContain("play Spotify.exe", _sessions.Calls);
        Assert.DoesNotContain("play Music", _sessions.Calls);
    }

    [Fact]
    public async Task Maru_never_pauses_itself()
    {
        _sessions.Playing["Maru.exe"] = true;
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.PlayerChanged(true);
        await music.Idle;
        Assert.True(_sessions.Playing["Maru.exe"]);
        Assert.Equal(["pause Spotify.exe"], _sessions.Calls);
    }

    [Fact]
    public async Task Off_by_setting_or_in_a_dry_run_nothing_is_touched()
    {
        _sessions.Playing["Spotify.exe"] = true;
        _on = false;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.Empty(_sessions.Calls);
        Assert.Contains(_log, l => l.Contains("PauseMusicForPlay is off"));

        _on = true;
        var dry = Make(live: false);
        dry.GameStarted("steam:2");
        dry.GameEnded("steam:2");
        await dry.Idle;
        Assert.Empty(_sessions.Calls);
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Contains(_log, l => l.Contains("would pause (dry run)"));
    }

    [Fact]
    public async Task Music_paused_again_by_hand_during_the_game_stays_paused()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        _sessions.ByHand("Spotify.exe", true);  // played during the game
        _sessions.ByHand("Spotify.exe", false); // and paused again by hand
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]);
        Assert.DoesNotContain("play Spotify.exe", _sessions.Calls);
    }

    [Fact]
    public async Task A_late_or_second_pause_event_for_marus_own_pause_still_lets_it_play_again()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.GameStarted("steam:1");
        await music.Idle;
        _sessions.ByHand("Spotify.exe", false);  // Spotify reports the pause again, late (not counted)
        _sessions.ByHand("Spotify.exe", false);
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Contains("play Spotify.exe", _sessions.Calls);
    }

    [Fact]
    public async Task The_shell_leaving_plays_the_music_again_once_no_shell_comes_back()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.ShellConnected();
        music.GameStarted("steam:1");
        await music.Idle;
        music.ShellGone();                        // Return home: the shell closes
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]); // not at once
        _window.SetResult();                      // the restart window passes, no shell back
        await Until(() => _sessions.Playing["Spotify.exe"]);
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
    }

    /// <summary>What goes on on another thread once a wait has ended: waited for, not guessed at (50 ms was not always enough).</summary>
    private static async Task Until(Func<bool> done)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done() && clock.Elapsed < TimeSpan.FromSeconds(30);) await Task.Delay(5);
    }

    [Fact]
    public async Task A_shell_that_crashed_and_came_back_keeps_the_music_paused_until_the_next_game_ends()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var music = Make();
        music.ShellConnected();
        music.GameStarted("steam:1");
        await music.Idle;
        music.ShellGone();                        // crashed during the game (ShellRestartsAfterCrash)
        music.ShellConnected();                   // and restarted
        _window.SetResult();
        await Until(() => _log.ToArray().Any(l => l.Contains("a shell came back")));
        await music.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]); // the game still runs: no music over it
        Assert.Contains(_log, l => l.Contains("a shell came back"));

        music.PlayerChanged(true);                // later a film, then it ends
        music.PlayerChanged(false);
        await music.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Equal(["pause Spotify.exe", "play Spotify.exe"], _sessions.Calls);
    }

    [Fact]
    public async Task A_paused_list_held_at_the_agents_start_is_read_again_not_dropped()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var store = new MemoryStore();
        var before = WithStore(store);
        before.GameStarted("steam:1");
        await before.Idle;
        store.HeldReads = 2; // a scan holds music-paused.json for a moment as the agent starts
        var after = WithStore(store);
        after.Restore(inCouch: true, couchSessionTicks: 42);
        after.CouchLeft();
        await after.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);

        store.Saved = new SavedMusicPause(42, Now, new Dictionary<string, long> { ["Spotify.exe"] = 1 });
        store.HeldReads = 100; // held for good: left in place, not dropped
        WithStore(store).Restore(inCouch: true, couchSessionTicks: 42);
        Assert.NotNull(store.Saved);
    }

    private sealed class MemoryStore : IMusicPauseStore
    {
        public SavedMusicPause? Saved;
        public int HeldReads;
        public SavedMusicPause? Load() => HeldReads-- > 0 ? throw new IOException("being used by another process") : Saved;
        public void Save(SavedMusicPause saved) => Saved = saved;
        public void Clear() => Saved = null;
    }

    private static readonly DateTime Now = new(2026, 11, 19, 21, 0, 0, DateTimeKind.Utc);

    private MusicPause WithStore(MemoryStore store, long session = 42, DateTime? now = null) =>
        new(_sessions, () => _on, live: true, ListSink.Logger(_log), delay: _ => Task.CompletedTask,
            store: store, sessionTicks: () => session, utcNow: () => now ?? Now);

    [Fact]
    public async Task What_was_paused_is_kept_on_disk_and_cleared_once_it_plays_again()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var store = new MemoryStore();
        var music = WithStore(store);
        music.GameStarted("steam:1");
        await music.Idle;
        Assert.Equal(["Spotify.exe"], store.Saved!.Paused.Keys);
        Assert.Equal(42, store.Saved.SessionTicks);
        music.GameEnded("steam:1");
        await music.Idle;
        Assert.Null(store.Saved);
    }

    [Fact]
    public async Task An_agent_restarted_mid_game_plays_the_music_again_when_couch_mode_ends()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var store = new MemoryStore();
        var before = WithStore(store);
        before.GameStarted("steam:1");
        await before.Idle;                         // paused; then the agent is updated mid-game

        var after = WithStore(store);
        after.Restore(inCouch: true, couchSessionTicks: 42);
        await after.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]); // the game still runs
        after.CouchLeft();                          // Return home
        await after.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
        Assert.Null(store.Saved);
    }

    [Fact]
    public async Task A_session_that_ended_while_the_agent_was_away_plays_the_music_again_at_once()
    {
        _sessions.Playing["Spotify.exe"] = true;
        var store = new MemoryStore();
        var before = WithStore(store);
        before.GameStarted("steam:1");
        await before.Idle;

        var after = WithStore(store);
        after.Restore(inCouch: false, couchSessionTicks: 42); // the desk was put back at this start
        await after.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
    }

    [Fact]
    public async Task After_a_restart_the_new_agents_own_count_is_the_baseline()
    {
        // The old agent saw two plays; this process counts from 0 and nothing was touched.
        var store = new MemoryStore { Saved = new SavedMusicPause(42, Now, new Dictionary<string, long> { ["Spotify.exe"] = 2 }) };
        _sessions.Playing["Spotify.exe"] = false;
        var after = WithStore(store);
        after.Restore(inCouch: true, couchSessionTicks: 42);
        await after.Idle;
        after.CouchLeft();
        await after.Idle;
        Assert.True(_sessions.Playing["Spotify.exe"]);
    }

    [Fact]
    public async Task After_a_restart_a_play_by_hand_still_means_hands_off()
    {
        var store = new MemoryStore { Saved = new SavedMusicPause(42, Now, new Dictionary<string, long> { ["Spotify.exe"] = 2 }) };
        _sessions.Playing["Spotify.exe"] = false;
        var after = WithStore(store);
        after.Restore(inCouch: true, couchSessionTicks: 42);
        await after.Idle;
        _sessions.ByHand("Spotify.exe", true);  // played during the game
        _sessions.ByHand("Spotify.exe", false); // and paused again
        after.CouchLeft();
        await after.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]);
        Assert.DoesNotContain("play Spotify.exe", _sessions.Calls);
    }

    [Theory]
    [InlineData(43, 1)]   // another couch session's list
    [InlineData(42, 13)]  // this session's, but 13 hours old
    public async Task A_stale_paused_list_never_plays_music_later(long session, int hoursLater)
    {
        _sessions.Playing["Spotify.exe"] = true;
        var store = new MemoryStore();
        var before = WithStore(store);
        before.GameStarted("steam:1");
        await before.Idle;

        var after = WithStore(store, session: session, now: Now.AddHours(hoursLater));
        after.Restore(inCouch: false, couchSessionTicks: session);
        after.CouchLeft();
        await after.Idle;
        Assert.False(_sessions.Playing["Spotify.exe"]);
        Assert.Null(store.Saved);
        Assert.Contains(_log, l => l.Contains("dropped, nothing plays"));
    }
}

/// <summary>Plays are counted across an app's session objects (Spotify relaunching mid-game).</summary>
public class PlayCounterTests
{
    private sealed class Session { public Action? Played; public int Handlers; }

    private static PlayCounter<Session> Counter() => new((s, onPlay) =>
    {
        s.Played += onPlay;
        s.Handlers++;
        return new Undo(() => { s.Played -= onPlay; s.Handlers--; });
    });

    private sealed class Undo(Action a) : IDisposable { public void Dispose() => a(); }

    [Fact]
    public void A_relaunched_app_keeps_its_count_and_its_new_session_is_heard()
    {
        var counter = Counter();
        var first = new Session();
        counter.Sync([("Spotify.exe", first)]);
        first.Played!();
        Assert.Equal(1, counter.Plays("Spotify.exe"));

        var relaunched = new Session();            // Spotify restarted: a new session object
        counter.Sync([("Spotify.exe", relaunched)]);
        Assert.Equal(0, first.Handlers);           // the old one is let go
        relaunched.Played!();                       // a play by hand after the relaunch
        Assert.Equal(2, counter.Plays("Spotify.exe"));
    }

    [Fact]
    public void The_same_session_listed_again_is_not_subscribed_twice()
    {
        var counter = Counter();
        var s = new Session();
        counter.Sync([("Spotify.exe", s)]);
        counter.Sync([("Spotify.exe", s)]);
        Assert.Equal(1, s.Handlers);
        s.Played!();
        Assert.Equal(1, counter.Plays("Spotify.exe"));
        Assert.Equal(0, counter.Plays("Chrome"));
    }
}
