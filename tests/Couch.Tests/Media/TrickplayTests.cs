using Couch.Media.Playback.Mpv;
using Couch.Media.Trickplay;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>The scrub thumbnails' strip: its index math, the cache's pruning, the scheduling rules and the maker with a fake mpv.</summary>
public sealed class TrickplayIndexTests
{
    private static TrickplayIndex Index(double seconds, int interval = 10, int columns = 10, int rows = 10, int w = 320, int h = 180) => new()
    {
        FileId = 1, DurationSeconds = seconds, IntervalSeconds = interval, Columns = columns, Rows = rows, TileWidth = w, TileHeight = h,
        Count = TrickplayIndex.CountFor(TimeSpan.FromSeconds(seconds), interval),
    };

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(5, 10, 1)]
    [InlineData(10, 10, 1)]
    [InlineData(10.5, 10, 2)]
    [InlineData(7200, 10, 720)]
    [InlineData(301.552, 10, 31)]
    [InlineData(7200, 2, 3600)]
    public void One_thumbnail_per_started_slot(double seconds, int interval, int count) =>
        Assert.Equal(count, TrickplayIndex.CountFor(TimeSpan.FromSeconds(seconds), interval));

    [Fact]
    public void A_moment_maps_to_its_slot_and_is_clamped_to_the_strip()
    {
        var i = Index(7200);
        Assert.Equal(0, i.IndexAt(TimeSpan.Zero));
        Assert.Equal(0, i.IndexAt(TimeSpan.FromSeconds(-5)));
        Assert.Equal(0, i.IndexAt(TimeSpan.FromSeconds(9.99)));
        Assert.Equal(1, i.IndexAt(TimeSpan.FromSeconds(10)));
        Assert.Equal(253, i.IndexAt(TimeSpan.FromSeconds(2535)));
        Assert.Equal(719, i.IndexAt(TimeSpan.FromSeconds(7200)));
        Assert.Equal(719, i.IndexAt(TimeSpan.FromHours(5)));
        Assert.Equal(-1, (i with { Count = 0 }).IndexAt(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Each_thumbnail_is_taken_from_the_middle_of_its_slot_never_past_the_end()
    {
        var i = Index(301.552);
        Assert.Equal(TimeSpan.FromSeconds(5), i.CaptureAt(0));
        Assert.Equal(TimeSpan.FromSeconds(255), i.CaptureAt(25));
        // The last slot (300 to 301.5) is shorter: its middle would be 305 s, past the end.
        Assert.Equal(TimeSpan.FromSeconds(301.052), i.CaptureAt(30));
    }

    [Fact]
    public void Tiles_run_left_to_right_top_to_bottom_sheet_after_sheet()
    {
        var i = Index(7200, columns: 10, rows: 10, w: 320, h: 134);
        Assert.Equal(8, i.SheetCount); // 720 thumbnails, 100 a sheet
        Assert.Equal(new TrickplayTile(0, 0, 0, 0, 320, 134, TimeSpan.FromSeconds(5)), i.Tile(0));
        var t = i.Tile(253);
        Assert.Equal((2, 3 * 320, 5 * 134), (t.Sheet, t.X, t.Y));
        var last = i.Tile(719);
        Assert.Equal((7, 9 * 320, 1 * 134), (last.Sheet, last.X, last.Y));
        Assert.Throws<ArgumentOutOfRangeException>(() => i.Tile(720));
        Assert.Equal(i.Tile(253), i.TileAt(TimeSpan.FromSeconds(2539)));
    }

    [Fact]
    public void Full_sheets_are_whole_and_the_last_one_only_as_big_as_it_needs()
    {
        var i = Index(7200, w: 320, h: 180);
        Assert.Equal((3200, 1800), i.SheetSize(0));
        Assert.Equal((3200, 360), i.SheetSize(7)); // 20 left: two rows
        var short_ = Index(31, w: 320, h: 180); // 4 thumbnails
        Assert.Equal((4 * 320, 180), short_.SheetSize(0));
    }

    [Theory]
    [InlineData(1920, 1080, 180)]
    [InlineData(1920, 1038, 172)]
    [InlineData(1920, 800, 134)]
    [InlineData(0, 0, 180)]
    [InlineData(1440, 1080, 240)]
    public void A_tile_keeps_the_pictures_shape_at_an_even_height(int dw, int dh, int height) =>
        Assert.Equal(height, TrickplayIndex.HeightFor(320, dw, dh));

    [Fact]
    public void The_index_reads_back_and_a_changed_file_or_layout_is_not_its_own()
    {
        var i = Index(600) with { SourcePath = @"D:\Films\A.mkv", SourceBytes = 42, SourceWriteTicks = 99 };
        var back = TrickplayIndex.FromJson(i.ToJson());
        Assert.Equal(i, back);
        Assert.True(back!.Matches(42, 99));
        Assert.False(back.Matches(43, 99));
        Assert.False((back with { Version = 0 }).Matches(42, 99));
        Assert.Null(TrickplayIndex.FromJson("{ nonsense"));
        Assert.Null(TrickplayIndex.FromJson(i.ToJson().Replace("\"count\": 60", "\"count\": 0")));
    }
}

public sealed class TrickplayCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-trickplay-cache-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private static readonly DateTime T0 = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Under_budget_nothing_goes()
    {
        var entries = new[] { new TrickplayCacheEntry(1, 100, T0), new TrickplayCacheEntry(2, 100, T0) };
        Assert.Empty(TrickplayPrune.Plan(entries, 200, []));
    }

    [Fact]
    public void Over_budget_the_least_recently_used_go_first_until_it_fits()
    {
        var entries = new[]
        {
            new TrickplayCacheEntry(1, 100, T0.AddDays(3)),
            new TrickplayCacheEntry(2, 100, T0.AddDays(1)),
            new TrickplayCacheEntry(3, 100, T0.AddDays(2)),
            new TrickplayCacheEntry(4, 100, T0.AddDays(4)),
        };
        Assert.Equal([2L, 3L], TrickplayPrune.Plan(entries, 250, []));
    }

    [Fact]
    public void The_film_playing_is_never_pruned_even_when_oldest()
    {
        var entries = new[] { new TrickplayCacheEntry(1, 300, T0), new TrickplayCacheEntry(2, 100, T0.AddDays(1)) };
        Assert.Equal([2L], TrickplayPrune.Plan(entries, 250, [1L]));
    }

    private void Strip(long id, int bytes, DateTime used)
    {
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        Directory.CreateDirectory(cache.FolderFor(id));
        var index = new TrickplayIndex { FileId = id, DurationSeconds = 30, Count = 3, IntervalSeconds = 10 };
        string sheet = Path.Combine(cache.FolderFor(id), TrickplayIndex.SheetName(0));
        File.WriteAllBytes(sheet, new byte[bytes]);
        string json = Path.Combine(cache.FolderFor(id), TrickplayIndex.FileName);
        File.WriteAllText(json, index.ToJson());
        File.SetLastWriteTimeUtc(sheet, used);
        File.SetLastWriteTimeUtc(json, used);
        Directory.SetLastWriteTimeUtc(cache.FolderFor(id), used);
    }

    [Fact]
    public void Pruning_on_disk_removes_the_oldest_strips_and_only_strip_folders()
    {
        Strip(10, 4000, T0);
        Strip(11, 4000, T0.AddDays(2));
        Strip(12, 4000, T0.AddDays(1));
        Directory.CreateDirectory(Path.Combine(_root, "not-a-strip"));
        var cache = new TrickplayCache(_root, ListSink.Logger(_log), () => T0.AddDays(5));

        var gone = cache.Prune(9000, keep: [10]);

        Assert.Equal([12L], gone);
        Assert.True(Directory.Exists(cache.FolderFor(10)));
        Assert.True(Directory.Exists(cache.FolderFor(11)));
        Assert.False(Directory.Exists(cache.FolderFor(12)));
        Assert.True(Directory.Exists(Path.Combine(_root, "not-a-strip")));
        Assert.Contains(_log, l => l.Contains("least recently used strip(s) removed (12)"));
    }

    [Fact]
    public void Touching_a_strip_makes_it_the_last_to_go()
    {
        Strip(1, 4000, T0);
        Strip(2, 4000, T0.AddDays(1));
        var cache = new TrickplayCache(_root, ListSink.Logger(_log), () => T0.AddDays(9));
        cache.Touch(1);
        Assert.Equal([2L], cache.Prune(5000, []));
    }

    [Fact]
    public void Load_finds_a_finished_strip_and_refuses_a_half_made_or_changed_one()
    {
        Strip(5, 10, T0);
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        Assert.NotNull(cache.Load(5));
        Assert.Null(cache.Load(5, sourceBytes: 1, sourceWriteTicks: 2)); // made from another version of the file
        File.Delete(Path.Combine(cache.FolderFor(5), TrickplayIndex.SheetName(0)));
        Assert.Null(cache.Load(5));
        Assert.Null(cache.Load(6));
    }
}

public sealed class TrickplayScheduleTests
{
    private static TrickplayVerdict Decide(TrickplayConditions c, long job = 1) => TrickplaySchedule.Decide(c, job);

    private static readonly TrickplayConditions Idle = new() { SinceLastInput = TimeSpan.FromMinutes(5) };

    [Fact]
    public void Idle_with_nothing_playing_the_library_is_made_quickly() =>
        Assert.Equal((TrickplayGo.Run, TrickplayRules.Default.PaceWhileIdle), (Decide(Idle).Go, Decide(Idle).Pace));

    [Fact]
    public void Never_during_a_game_not_even_the_film_last_played() =>
        Assert.Equal(TrickplayGo.Wait, Decide(Idle with { GameRunning = true }).Go);

    [Fact]
    public void Never_in_use_the_library_waits_for_idle() =>
        Assert.Equal(TrickplayGo.Wait, Decide(Idle with { SinceLastInput = TimeSpan.FromSeconds(5) }).Go);

    [Fact]
    public void Never_during_play_for_any_other_film() =>
        Assert.Equal(TrickplayGo.Wait, Decide(Idle with { PlayingFileId = 2 }, job: 1).Go);

    [Fact]
    public void The_film_playing_is_made_on_demand_slowly_and_not_while_the_player_is_busy()
    {
        var playing = new TrickplayConditions { PlayingFileId = 1, SinceLastInput = TimeSpan.Zero };
        var v = Decide(playing);
        Assert.Equal(TrickplayGo.Run, v.Go);
        Assert.Equal(TrickplayRules.Default.PaceWhilePlaying, v.Pace);
        Assert.True(v.Pace > TrickplayRules.Default.PaceWhileIdle);
        Assert.Equal(TrickplayGo.Wait, Decide(playing with { PlayerBusy = true }).Go);
        Assert.Equal(TrickplayGo.Wait, Decide(playing with { GameRunning = true }).Go);
    }

    [Fact]
    public void Off_stops_everything() =>
        Assert.Equal(TrickplayGo.Off, Decide(Idle with { Enabled = false }).Go);
}

/// <summary>The strip maker with a fake mpv: what it asks of mpv, and how it stops and carries on.</summary>
public sealed class TrickplayGeneratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-trickplay-gen-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    /// <summary>An mpv that loads, seeks and "writes" a frame file for every screenshot.</summary>
    internal sealed class ScriptedMpv(double duration) : IMpv
    {
        public List<string> Calls { get; } = [];
        private readonly Queue<MpvEvent> _events = new();
        public bool Disposed { get; private set; }

        public void SetOption(string name, string value) => Calls.Add($"option {name}={value}");
        public void Initialize() => Calls.Add("initialize");

        public void Command(params string[] args)
        {
            Calls.Add(string.Join(' ', args.Select(Path.GetFileName)));
            switch (args[0])
            {
                case "loadfile": _events.Enqueue(new(MpvEventId.FileLoaded)); _events.Enqueue(new(MpvEventId.PlaybackRestart)); break;
                case "seek": _events.Enqueue(new(MpvEventId.PlaybackRestart)); break;
                case "screenshot-to-file": File.WriteAllBytes(args[1], [1, 2, 3]); break;
            }
        }

        public void SetProperty(string name, string value) => Calls.Add($"set {name}={value}");

        public string? GetProperty(string name) => name switch
        {
            "duration" => duration.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "dwidth" => "1920",
            "dheight" => "800",
            "video-params/gamma" => "bt.1886",
            _ => null,
        };

        public void ObserveProperty(ulong id, string name, MpvFormat format) { }
        public void RequestLogMessages(string minLevel) { }
        public MpvEvent WaitEvent(double timeoutSeconds) => _events.Count > 0 ? _events.Dequeue() : new(MpvEventId.None);
        public void Wakeup() { }
        public void Dispose() => Disposed = true;
    }

    internal sealed class ListSheets : ITrickplaySheetWriter
    {
        public List<(int Tiles, int Missing, int W, int H, string Name)> Written { get; } = [];

        public void Write(IReadOnlyList<string?> tiles, int columns, int tileWidth, int tileHeight, int sheetWidth, int sheetHeight, string path, int jpegQuality)
        {
            Written.Add((tiles.Count, tiles.Count(t => t is null), sheetWidth, sheetHeight, Path.GetFileName(path)));
            File.WriteAllBytes(path, [0xFF, 0xD8]);
        }
    }

    private static readonly TrickplayVerdict Go = new(TrickplayGo.Run, "test");

    [Fact]
    public void A_strip_is_made_silently_with_keyframe_seeks_and_written_index_last()
    {
        var mpv = new ScriptedMpv(125);
        var sheets = new ListSheets();
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        var gen = new TrickplayGenerator(() => mpv, sheets, cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };

        var r = gen.Generate(new TrickplayJob(3, @"C:\films\A.mkv", 10, 20), new TrickplayOptions { Columns = 5, Rows = 2 }, () => Go, CancellationToken.None);

        Assert.Equal(TrickplayOutcome.Done, r.Outcome);
        Assert.Equal(13, r.Made);
        // Nothing heard, no window: the hard rule for the second mpv.
        foreach (var o in new[] { "option ao=null", "option mute=yes", "option volume=0", "option vo=null", "option aid=no" }) Assert.Contains(o, mpv.Calls);
        Assert.Contains("set vf=lavfi=[scale=320:134]", mpv.Calls);
        Assert.Contains("seek 5 absolute+keyframes", mpv.Calls);
        Assert.Contains("seek 124.5 absolute+keyframes", mpv.Calls); // the last slot's middle is past the end
        Assert.Contains("screenshot-to-file t00012.jpg video", mpv.Calls);
        Assert.True(mpv.Disposed);
        Assert.Equal([(10, 0, 1600, 268, "sheet-000.jpg"), (3, 0, 960, 134, "sheet-001.jpg")], sheets.Written);
        var index = cache.Load(3, 10, 20);
        Assert.NotNull(index);
        Assert.Equal(13, index!.Count);
        Assert.False(Directory.Exists(cache.WorkFor(3)));
    }

    [Fact]
    public void When_the_rules_say_wait_it_stops_and_later_carries_on_from_the_last_frame()
    {
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        var sheets = new ListSheets();
        int asked = 0;
        var mpv1 = new ScriptedMpv(100);
        var gen = new TrickplayGenerator(() => mpv1, sheets, cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        // Five thumbnails, then the player is busy for good (longer than the hold).
        var r1 = gen.Generate(new TrickplayJob(4, "A.mkv", 1, 1), new TrickplayOptions { HoldOpenWhileWaiting = TimeSpan.FromSeconds(1) },
            () => ++asked <= 6 ? Go : new TrickplayVerdict(TrickplayGo.Wait, "the player is busy"), CancellationToken.None);
        Assert.Equal(TrickplayOutcome.Waiting, r1.Outcome);
        Assert.Equal(5, r1.Made);
        Assert.True(mpv1.Disposed); // the thumbnail mpv is closed while it waits
        Assert.Null(cache.Load(4));
        Assert.Empty(sheets.Written);

        var mpv2 = new ScriptedMpv(100);
        var gen2 = new TrickplayGenerator(() => mpv2, sheets, cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        var r2 = gen2.Generate(new TrickplayJob(4, "A.mkv", 1, 1), new TrickplayOptions(), () => Go, CancellationToken.None);
        Assert.Equal(TrickplayOutcome.Done, r2.Outcome);
        Assert.Equal(5, r2.Made); // only the ones still missing
        Assert.DoesNotContain("seek 5 absolute+keyframes", mpv2.Calls);
        Assert.NotNull(cache.Load(4));
    }

    [Fact]
    public void Frames_left_from_another_version_of_the_file_are_not_carried_on_with()
    {
        // Round two's left item (2026-12-09): loose frames are named by place alone, so a file
        // replaced in place by another encode with the same name took the old encode's frames.
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        int asked = 0;
        var gen = new TrickplayGenerator(() => new ScriptedMpv(100), new ListSheets(), cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        var r1 = gen.Generate(new TrickplayJob(5, "A.mkv", 1000, 1), new TrickplayOptions { HoldOpenWhileWaiting = TimeSpan.Zero },
            () => ++asked <= 6 ? Go : new TrickplayVerdict(TrickplayGo.Wait, "busy"), CancellationToken.None);
        Assert.Equal(5, r1.Made);

        var mpv2 = new ScriptedMpv(100);
        var gen2 = new TrickplayGenerator(() => mpv2, new ListSheets(), cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        var r2 = gen2.Generate(new TrickplayJob(5, "A.mkv", 2000, 2), new TrickplayOptions(), () => Go, CancellationToken.None);

        Assert.Equal(TrickplayOutcome.Done, r2.Outcome);
        Assert.Equal(10, r2.Made); // every frame made again from the new encode
        Assert.Contains("seek 5 absolute+keyframes", mpv2.Calls);
        Assert.Contains(_log, l => l.Contains("starting again", StringComparison.Ordinal));
        Assert.NotNull(cache.Load(5, 2000, 2));
    }

    [Fact]
    public void A_wait_shorter_than_the_hold_keeps_mpv_open_and_goes_on()
    {
        var cache = new TrickplayCache(_root, ListSink.Logger(_log));
        int asked = 0;
        int opened = 0;
        var gen = new TrickplayGenerator(() => { opened++; return new ScriptedMpv(50); }, new ListSheets(), cache, ListSink.Logger(_log)) { Sleep = (_, _) => { } };
        var r = gen.Generate(new TrickplayJob(8, "A.mkv", 1, 1), new TrickplayOptions(),
            () => ++asked is 3 or 4 ? new TrickplayVerdict(TrickplayGo.Wait, "busy") : Go, CancellationToken.None);
        Assert.Equal(TrickplayOutcome.Done, r.Outcome);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void Not_allowed_at_all_it_never_opens_mpv()
    {
        int opened = 0;
        var gen = new TrickplayGenerator(() => { opened++; return new ScriptedMpv(50); }, new ListSheets(), new TrickplayCache(_root, ListSink.Logger(_log)), ListSink.Logger(_log));
        var r = gen.Generate(new TrickplayJob(8, "A.mkv", 1, 1), new TrickplayOptions(), () => new TrickplayVerdict(TrickplayGo.Wait, "a game is running"), CancellationToken.None);
        Assert.Equal(TrickplayOutcome.Waiting, r.Outcome);
        Assert.Equal(0, opened);
    }
}
