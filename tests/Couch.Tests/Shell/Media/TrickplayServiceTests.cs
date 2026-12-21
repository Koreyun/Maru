using Couch.Media.Trickplay;
using Couch.Shell.Pages.Media.Trickplay;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// The background strip maker as the shell runs it, with a scripted mpv and real files in a
/// scratch folder: what it makes first, and that it never runs during play (other films), during
/// a game, or while the shell is in use.
/// </summary>
public sealed class TrickplayServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-trickplay-service-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private readonly List<string> _opened = [];
    private long _tick = 1_000_000;
    private bool _game, _noPlayer;
    private TrickplaySettings _settings = TrickplaySettings.Default;

    public TrickplayServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private string File_(string name)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, [1, 2, 3]);
        return p;
    }

    private TrickplayService Service(out TrickplayCache cache)
    {
        cache = new TrickplayCache(Path.Combine(_dir, "cache"), ListSink.Logger(_log));
        var generator = new TrickplayGenerator(() =>
        {
            if (_noPlayer) throw new Couch.Media.Playback.Mpv.MpvException("mpv was not found");
            var m = new TrickplayGeneratorTests.ScriptedMpv(30);
            return m;
        }, new TrickplayGeneratorTests.ListSheets(), cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        var service = new TrickplayService(cache, generator, () => _settings, () => _game, a => a(), ListSink.Logger(_log),
            tick: () => _tick, startWorker: false);
        service.StripReady += id => _opened.Add($"ready {id}");
        return service;
    }

    private void Idle() => _tick += (long)TrickplayRules.Default.IdleAfter.TotalMilliseconds + 1;

    [Fact]
    public void Idle_it_makes_the_library_in_order_one_strip_a_run()
    {
        using var s = Service(out var cache);
        s.SetLibrary([(1, File_("a.mkv")), (2, File_("b.mkv"))]);
        Assert.False(s.RunOnce(CancellationToken.None)); // just started: the shell counts as in use
        Idle();
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(1));
        Assert.Null(cache.Load(2));
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(2));
        Assert.False(s.RunOnce(CancellationToken.None)); // nothing left
        Assert.Equal(["ready 1", "ready 2"], _opened);
    }

    [Fact]
    public void Films_looked_at_before_the_video_player_was_there_get_their_strips_after()
    {
        using var s = Service(out var cache);
        s.SetLibrary([(1, File_("a.mkv")), (2, File_("b.mkv"))]);
        _noPlayer = true;
        Idle();
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Single(_log, l => l.Contains("mpv was not found")); // tried once, not for every film
        _noPlayer = false;
        _tick += (long)TrickplayService.MissingWait.TotalMilliseconds;
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(1));
    }

    [Fact]
    public void With_nothing_to_make_the_worker_waits_long_and_with_a_film_waiting_it_looks_again_soon()
    {
        using var s = Service(out _);
        s.SetLibrary([(1, File_("a.mkv"))]);
        _game = true;
        Idle();
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.False(s.NothingToDo); // a film waits for the game to end: looked at again every 2 s
        _game = false;
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.True(s.NothingToDo); // every strip made: woken by a new film, the player or the library, else a minute
        _settings = _settings with { Enabled = false };
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.True(s.NothingToDo);
        Assert.True(TrickplayService.NothingToDoWait >= TimeSpan.FromSeconds(30) && TrickplayService.WaitingWait <= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void A_full_cache_lets_go_of_files_that_left_the_library_before_it_stops()
    {
        using var s = Service(out var cache);
        s.SetLibrary([(1, File_("a.mkv"))]);
        Idle();
        Assert.True(s.RunOnce(CancellationToken.None));
        // Film 1 was deleted; its strip alone fills the budget.
        _settings = _settings with { DiskBudgetMb = 1 };
        File.WriteAllBytes(Path.Combine(cache.FolderFor(1), "sheet-000.jpg"), new byte[1024 * 1024]);
        s.SetLibrary([(2, File_("b.mkv"))]);
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.Null(cache.Load(1));
        Assert.NotNull(cache.Load(2));
        // A library that could not be read (an empty list) deletes nothing.
        s.SetLibrary([]);
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(2));
    }

    [Fact]
    public void A_file_on_a_drive_that_was_off_gets_its_strip_once_the_drive_is_back()
    {
        using var s = Service(out var cache);
        string path = Path.Combine(_dir, "late.mkv");
        s.SetLibrary([(1, path)]);
        Idle();
        Assert.False(s.RunOnce(CancellationToken.None));
        File_("late.mkv");
        Assert.False(s.RunOnce(CancellationToken.None)); // not asked for on every look
        _tick += (long)TrickplayService.MissingWait.TotalMilliseconds;
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(1));
    }

    [Fact]
    public void Never_during_a_game()
    {
        using var s = Service(out var cache);
        s.SetLibrary([(1, File_("a.mkv"))]);
        Idle();
        _game = true;
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Null(cache.Load(1));
        Assert.Contains(_log, l => l.Contains("waiting (a game is running)"));
        // Not even the film last opened in the player.
        s.Request(1, Path.Combine(_dir, "a.mkv"));
        Assert.False(s.RunOnce(CancellationToken.None));
        _game = false;
        Assert.True(s.RunOnce(CancellationToken.None));
    }

    [Fact]
    public void During_play_only_the_film_playing_and_only_while_the_player_is_calm()
    {
        using var s = Service(out var cache);
        string a = File_("a.mkv"), b = File_("b.mkv");
        s.SetLibrary([(1, a)]);
        Idle();
        s.Player(2, busy: false);
        s.Request(2, b);
        // The film playing goes first, before the library.
        s.Player(2, busy: true);
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Contains(_log, l => l.Contains("waiting (the player is busy)"));
        s.Player(2, busy: false);
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(2));
        // The library waits while a film plays.
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Null(cache.Load(1));
        Assert.Contains(_log, l => l.Contains("a film is playing"));
        s.Player(null, false);
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(1));
    }

    [Fact]
    public void A_press_makes_it_wait_for_idle_again()
    {
        using var s = Service(out _);
        s.SetLibrary([(1, File_("a.mkv"))]);
        Idle();
        s.NoteInput();
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Contains(_log, l => l.Contains("waiting (in use"));
    }

    [Fact]
    public void Off_it_does_nothing_and_a_missing_file_is_skipped()
    {
        using var s = Service(out var cache);
        s.SetLibrary([(1, Path.Combine(_dir, "gone.mkv")), (2, File_("b.mkv"))]);
        Idle();
        _settings = _settings with { Enabled = false };
        Assert.False(s.RunOnce(CancellationToken.None));
        _settings = _settings with { Enabled = true };
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(cache.Load(2));
    }

    [Fact]
    public void After_each_strip_the_cache_is_pruned_to_its_budget_keeping_the_film_playing()
    {
        using var s = Service(out var cache);
        // An old strip from before, bigger than the whole budget.
        Directory.CreateDirectory(cache.FolderFor(99));
        File.WriteAllBytes(Path.Combine(cache.FolderFor(99), TrickplayIndex.SheetName(0)), new byte[2 * 1024 * 1024]);
        Directory.SetLastWriteTimeUtc(cache.FolderFor(99), DateTime.UtcNow.AddDays(-30));
        File.SetLastWriteTimeUtc(Path.Combine(cache.FolderFor(99), TrickplayIndex.SheetName(0)), DateTime.UtcNow.AddDays(-30));
        _settings = _settings with { DiskBudgetMb = 1 };
        // A film opened in the player gets its strip even over the budget; the old one goes.
        s.Request(1, File_("a.mkv"));
        Idle();
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.False(Directory.Exists(cache.FolderFor(99)));
        Assert.NotNull(cache.Load(1));
    }

    [Fact]
    public void At_its_budget_the_rest_of_the_library_waits_so_it_never_prunes_and_remakes()
    {
        // Round 2: over the budget each library strip pruned the ones made first, which were made
        // again on the next start, for ever.
        using var s = Service(out var cache);
        Directory.CreateDirectory(cache.FolderFor(99));
        File.WriteAllBytes(Path.Combine(cache.FolderFor(99), TrickplayIndex.SheetName(0)), new byte[2 * 1024 * 1024]);
        _settings = _settings with { DiskBudgetMb = 1 };
        s.SetLibrary([(1, File_("a.mkv")), (2, File_("b.mkv")), (99, File_("c.mkv"))]);
        Idle();
        Assert.False(s.RunOnce(CancellationToken.None));
        Assert.Null(cache.Load(1));
        Assert.True(Directory.Exists(cache.FolderFor(99)));
        Assert.Contains(_log, l => l.Contains("the rest of the library waits", StringComparison.Ordinal));
    }

    [Fact]
    public void Ready_finds_a_strip_only_for_the_same_file()
    {
        using var s = Service(out _);
        string a = File_("a.mkv");
        s.SetLibrary([(1, a)]);
        Idle();
        Assert.True(s.RunOnce(CancellationToken.None));
        Assert.NotNull(s.Ready(1, a));
        File.WriteAllBytes(a, [1, 2, 3, 4]); // the file was replaced
        Assert.Null(s.Ready(1, a));
    }
}
