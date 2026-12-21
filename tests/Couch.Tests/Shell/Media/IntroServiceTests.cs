using Couch.Media.Intros;
using Couch.Shell.Pages.Media.Intros;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>The opening finder's worker (IntroService) with a fake mpv: what it looks at first, and when it waits.</summary>
public sealed class IntroServiceTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly List<string> _opened = [];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-intro-service-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, short[]> _sounds = new()
    {
        ["A1"] = IntroFinderTests.Episode(1, 5), ["A2"] = IntroFinderTests.Episode(2, 30), ["A3"] = IntroFinderTests.Episode(3, 60),
        ["B1"] = IntroFinderTests.Episode(4, null), ["B2"] = IntroFinderTests.Episode(5, null),
    };
    private long _now = 1_000_000;
    private bool _game, _driveOff, _noPlayer;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private IntroService Service(bool enabled = true)
    {
        var reader = new IntroReader(() => _noPlayer ? throw new Couch.Media.Playback.Mpv.MpvException("mpv was not found") : new IntroFinderTests.WavMpv(p => _sounds[p], _opened), _root, ListSink.Logger(_log));
        var finder = new IntroFinder(reader, new IntroCache(_root, ListSink.Logger(_log)), ListSink.Logger(_log))
        {
            Sleep = (_, _) => { },
            Stamp = p => _driveOff ? null : ((long)_sounds[p].Length, 1L),
        };
        var service = new IntroService(finder, () => enabled, () => _game, a => a(), ListSink.Logger(_log), tick: () => _now, startWorker: false);
        service.SetLibrary(
        [
            new IntroSeason(2, 1, "B S1", [new IntroEpisode(4, "B1", 1), new IntroEpisode(5, "B2", 2)]),
            new IntroSeason(1, 1, "A S1", [new IntroEpisode(1, "A1", 1), new IntroEpisode(2, "A2", 2), new IntroEpisode(3, "A3", 3)]),
        ]);
        return service;
    }

    [Fact]
    public void The_playing_episodes_season_goes_first_and_the_rest_waits_until_idle()
    {
        using var s = Service();
        var changed = new List<long>();
        s.Changed += changed.Add;
        s.Player(2, busy: false);
        s.Request(2);
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.Equal(["A1", "A2", "A3"], _opened);
        Assert.Equal([1L, 2L, 3L], changed.Order());
        Assert.NotNull(s.Found(2, "A2"));

        // Season B waits while the film plays, then runs once nothing happens.
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Contains(_log, l => l.Contains("intros: waiting (a film is playing"));
        s.Player(null, busy: false);
        _now += 60_000;
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.Equal(5, _opened.Count);
        Assert.Null(s.Found(4, "B1"));
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.True(s.NothingToDo);
    }

    [Fact]
    public void A_season_on_a_drive_that_was_off_is_looked_at_once_the_drive_is_back()
    {
        using var s = Service();
        _driveOff = true;
        _now += 60_000;
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.True(s.NothingToDo);
        _driveOff = false;
        Assert.False(s.RunOnce(CancellationToken.None)); // not asked for again at once

        s.Player(2, busy: false);
        s.Request(2); // an episode opened: now
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.Equal(["A1", "A2", "A3"], _opened);

        s.Player(null, busy: false);
        _now += (long)Couch.Shell.Pages.Media.Trickplay.TrickplayService.MissingWait.TotalMilliseconds;
        Assert.True(s.RunOnce(CancellationToken.None)); // the rest by itself
        Assert.Equal(5, _opened.Count);
    }

    [Fact]
    public void Seasons_looked_at_before_the_video_player_was_there_are_looked_at_after()
    {
        using var s = Service();
        _noPlayer = true;
        _now += 60_000;
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Single(_log, l => l.Contains("mpv was not found")); // tried once, not for every episode
        _noPlayer = false;
        _now += (long)Couch.Shell.Pages.Media.Trickplay.TrickplayService.MissingWait.TotalMilliseconds;
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.Equal(["B1", "B2"], _opened);
    }

    [Fact]
    public void Nothing_is_read_during_a_game_or_with_the_setting_off()
    {
        using var s = Service();
        _game = true;
        _now += 60_000;
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Empty(_opened);
        Assert.Contains(_log, l => l.Contains("intros: waiting (a game is running)"));

        using var off = Service(enabled: false);
        _game = false;
        Assert.False(off.RunOnce(CancellationToken.None));
        Assert.Empty(_opened);
        Assert.Null(off.Found(2, "A2"));
    }
}
