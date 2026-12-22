using Couch.Core.Audio;
using Couch.Core.Audio.Surround;
using Couch.Core.IO;
using Couch.Core.Settings;
using Serilog.Core;

namespace Couch.Tests.Audio;

[Collection("SurroundNow")]
public class MusicSpreadTests
{
    private sealed class Session(List<string> did) : ISurroundSession
    {
        public string VirtualDeviceId => "cable";
        public void Dispose() => did.Add("speakers off");
    }

    private sealed class Sessions(List<string> did) : ISurroundSessions
    {
        public string? Problem;
        public ISurroundSession? Start(SurroundSetup setup, out string why) => throw new InvalidOperationException("music never starts a film's surround");
        public string? FindVirtualDevice(SurroundSetup setup) => "cable";
        public ISurroundSession? StartMusic(SurroundSetup setup, out string why)
        {
            why = Problem ?? "";
            did.Add(Problem is null ? "speakers on" : "speakers failed");
            return Problem is null ? new Session(did) : null;
        }
    }

    private sealed class Route(List<string> did) : IAppSoundRoute
    {
        public bool Playing { get; set; }
        public bool MoveTo(string deviceId, out string why) { why = ""; did.Add("to " + deviceId); return true; }
        public bool PutBack() { did.Add("back"); return true; }
    }

    private sealed class Rig : IDisposable
    {
        public readonly List<string> Did = [];
        public readonly Route Route;
        public readonly Sessions Sessions;
        public readonly MusicSpread Spread;
        public CouchSettings Settings = new() { SurroundAuto = true, SurroundFront = "TV" };
        public MusicSpreadWhere Where = new(InCouch: true, InFront: true, Busy: false);
        public DateTime Now = new(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc);

        public Rig()
        {
            Route = new(Did);
            Sessions = new(Did);
            Spread = new(Sessions, Route, () => SurroundAuto.ForMusic(Settings), () => Where, Logger.None, () => Now);
        }

        public void Tick(double seconds = 2) { Now = Now.AddSeconds(seconds); Spread.Tick(); }
        public void Dispose() => Spread.Dispose();
    }

    [Fact]
    public void Music_in_couch_mode_is_spread_and_a_game_gets_the_sound_back_in_the_right_order()
    {
        using var rig = new Rig();
        rig.Tick();
        Assert.Empty(rig.Did); // nothing plays
        rig.Route.Playing = true;
        rig.Tick();
        Assert.Equal(["to cable", "speakers on"], rig.Did);
        Assert.NotNull(SurroundNow.Playing); // the quick menu's channel sliders
        rig.Tick();
        Assert.Equal(2, rig.Did.Count);

        rig.Spread.StopNow("a game starts");
        // The TV's device is let go before Spotify comes back to it.
        Assert.Equal(["speakers off", "back"], rig.Did.Skip(2));
        Assert.Null(SurroundNow.Playing);
        rig.Where = rig.Where with { Busy = true };
        rig.Tick();
        Assert.Equal(4, rig.Did.Count);
        rig.Where = rig.Where with { Busy = false };
        rig.Tick();
        Assert.True(rig.Spread.Running);
    }

    private sealed class SplitSessions(List<string> did) : ISurroundSessions
    {
        public Func<bool>? Split;
        public ISurroundSession? Start(SurroundSetup setup, out string why) => throw new InvalidOperationException("never a film's surround");
        public string? FindVirtualDevice(SurroundSetup setup) => "cable";
        public ISurroundSession? StartMusic(SurroundSetup setup, out string why) => throw new InvalidOperationException("the split was asked for");
        public ISurroundSession? StartMusic(SurroundSetup setup, Func<bool> split, out string why)
        {
            why = "";
            Split = split;
            did.Add("speakers on, split");
            return new Session(did);
        }
    }

    [Fact]
    public void YouTube_with_the_AI_split_asks_for_it_and_only_while_the_setting_is_on()
    {
        var did = new List<string>();
        var sessions = new SplitSessions(did);
        var route = new Route(did) { Playing = true };
        var settings = TestPc.After(new CouchSettings { SurroundAuto = true, SurroundFront = "TV" });
        bool split = true;
        var now = new DateTime(2026, 12, 19, 20, 0, 0, DateTimeKind.Utc);
        using var youTube = new MusicSpread(sessions, route, () => SurroundAuto.ForYouTube(settings), () => new(true, true, false), Logger.None, () => now, app: "YouTube", split: () => split);
        Assert.True(settings.SurroundAiSplit); // on by itself: the owner asked to try it
        now = now.AddSeconds(2);
        youTube.Tick();
        Assert.Equal(["to cable", "speakers on, split"], did);
        Assert.True(sessions.Split!());
        split = false;
        Assert.False(sessions.Split!()); // read live by the router

        settings = TestPc.After(new CouchSettings { SurroundAuto = true, SurroundFront = "TV", SurroundUpmix = "off" });
        now = now.AddSeconds(2);
        youTube.Tick();
        Assert.False(youTube.Running);
        Assert.Equal(["speakers off", "back"], did.Skip(2));
        Assert.Null(SurroundAuto.ForYouTube(TestPc.After(new CouchSettings { SurroundFront = "TV" }))); // nothing without surround
    }

    [Fact]
    public void Off_in_settings_at_the_desk_or_without_surround_nothing_is_touched()
    {
        using var rig = new Rig();
        rig.Route.Playing = true;
        foreach (var off in new CouchSettings[] { new() { SurroundAuto = true, SurroundFront = "TV", SurroundUpmix = "off" }, new() { SurroundFront = "TV" }, new() { SurroundAuto = true } })
        {
            rig.Settings = off;
            rig.Tick();
        }
        rig.Settings = new() { SurroundAuto = true, SurroundFront = "TV" };
        rig.Where = new(InCouch: false, InFront: true, Busy: false);
        rig.Tick();
        Assert.Empty(rig.Did);
        Assert.True(TestPc.Settings.SurroundMusic); // on by itself once surround is set up
    }

    [Fact]
    public void A_short_pause_or_a_passing_window_keeps_it_a_long_one_lets_go()
    {
        using var rig = new Rig();
        rig.Route.Playing = true;
        rig.Tick();
        rig.Route.Playing = false;
        rig.Tick(30);
        Assert.True(rig.Spread.Running);
        rig.Tick(31);
        Assert.False(rig.Spread.Running);

        rig.Route.Playing = true;
        rig.Tick();
        rig.Where = rig.Where with { InFront = false };
        rig.Tick();
        Assert.True(rig.Spread.Running);
        rig.Tick();
        Assert.False(rig.Spread.Running);
    }

    [Fact]
    public void A_films_surround_or_Speaker_sync_takes_the_speakers_and_gives_them_back()
    {
        using var rig = new Rig();
        rig.Route.Playing = true;
        rig.Tick();
        SurroundNow.Claim();
        Assert.False(rig.Spread.Running);
        rig.Tick();
        Assert.False(rig.Spread.Running);
        SurroundNow.Release();
        rig.Tick();
        Assert.True(rig.Spread.Running);
    }

    [Fact]
    public void Handing_the_speakers_to_a_film_does_not_say_they_are_free()
    {
        // Interface sounds come back on Released: said while the film holds the TV's device in
        // exclusive mode, they would open a stream there and block its Dolby Digital front.
        using var rig = new Rig();
        rig.Route.Playing = true;
        rig.Tick();
        Assert.True(rig.Spread.Running);
        int released = 0;
        void Count() => released++;
        SurroundNow.Released += Count;
        try
        {
            SurroundNow.Claim();
            Assert.False(rig.Spread.Running);
            Assert.Equal(0, released);
        }
        finally { SurroundNow.Released -= Count; SurroundNow.Release(); }
    }

    [Fact]
    public void Speakers_that_do_not_open_put_the_music_back_and_are_tried_again_a_minute_later()
    {
        using var rig = new Rig { Route = { Playing = true } };
        rig.Sessions.Problem = "the front device could not be opened";
        rig.Tick();
        Assert.Equal(["to cable", "speakers failed", "back"], rig.Did);
        rig.Tick();
        Assert.Equal(3, rig.Did.Count);
        rig.Sessions.Problem = null;
        rig.Tick(60);
        Assert.True(rig.Spread.Running);
    }

    [Fact]
    public void Closing_the_shell_puts_everything_back()
    {
        var rig = new Rig { Route = { Playing = true } };
        rig.Tick();
        rig.Dispose();
        Assert.Equal(["to cable", "speakers on", "speakers off", "back"], rig.Did);
    }

    // ---- where Spotify's sound goes, and back ----

    private sealed class Devices : IAppSoundDevices
    {
        public List<int> Running = [7, 8];
        public string? Device = "";
        public bool Refuses;
        public HashSet<int> Live = [1];
        public int Me = 1;
        public IReadOnlyList<int> Processes(string app) => Running;
        public bool Playing(string app) => false;
        public HashSet<int> Silent = []; // processes Windows will not answer for
        public string? Get(int process) => Silent.Contains(process) ? null : Device;
        public bool Set(int process, string deviceId) { if (Refuses) return false; Device = deviceId; return true; }
        public bool Alive(int process, long startTicks) => Live.Contains(process);
        public (int Process, long StartTicks) Self => (Me, 100);
    }

    private sealed class Files : IFileSystem
    {
        public readonly Dictionary<string, string> All = [];
        public bool Held;
        public bool FileExists(string path) => All.ContainsKey(path);
        public string ReadAllText(string path) => Held ? throw new IOException("being used by another process") : All[path];
        public void WriteAllText(string path, string contents) => All[path] = contents;
        public byte[] ReadAllBytes(string path) => throw new NotSupportedException();
        public void WriteAllBytes(string path, byte[] contents) => throw new NotSupportedException();
        public void Delete(string path) => All.Remove(path);
        public void CreateDirectory(string path) { }
    }

    private static AppSoundRoute On(Devices d, Files f) => new("Spotify", d, f, "app-sound.json", Logger.None);

    [Fact]
    public void An_app_whose_first_process_Windows_will_not_answer_for_is_still_moved_and_put_back()
    {
        // Edge: helper processes that Windows refuses to say anything about come first.
        var d = new Devices { Running = [3, 4, 5], Silent = [3, 4] };
        var f = new Files();
        var route = On(d, f);
        Assert.True(route.MoveTo("cable", out string why), why);
        Assert.Equal("cable", d.Device);
        Assert.True(route.PutBack());
        Assert.Equal("", d.Device);
        d.Silent = [3, 4, 5];
        Assert.False(route.MoveTo("cable", out why));
        Assert.Contains("would not say", why);
    }

    [Theory]
    [InlineData("")]
    [InlineData("headphones")]
    public void Spotify_comes_back_to_exactly_where_it_was(string before)
    {
        var d = new Devices { Device = before };
        var f = new Files();
        var route = On(d, f);
        Assert.True(route.MoveTo("cable", out _));
        Assert.Equal("cable", d.Device);
        Assert.True(route.PutBack());
        Assert.Equal(before, d.Device);
        Assert.Empty(f.All);
        Assert.True(route.PutBack()); // nothing left
    }

    [Fact]
    public void A_saved_place_held_by_another_program_is_neither_overwritten_nor_taken_as_put_back()
    {
        var d = new Devices { Device = "headphones" };
        var f = new Files();
        var route = On(d, f);
        Assert.True(route.MoveTo("cable", out _));
        f.Held = true; // a scan holds app-sound.json
        Assert.False(route.MoveTo("cable", out var why));
        Assert.NotEmpty(why);
        Assert.False(route.PutBack());
        Assert.False(route.PutBackLeftover());
        f.Held = false;
        Assert.True(route.PutBack());
        Assert.Equal("headphones", d.Device); // not "cable", taken for where it was before
    }

    [Fact]
    public void After_a_crash_the_tray_puts_it_back_once_the_shell_is_gone_and_Spotify_runs()
    {
        var d = new Devices { Device = "headphones" };
        var f = new Files();
        On(d, f).MoveTo("cable", out _);
        var tray = On(d, f);
        Assert.False(tray.PutBackLeftover()); // the shell still lives
        Assert.Equal("cable", d.Device);
        d.Live.Clear();
        d.Running = [];
        Assert.False(tray.PutBackLeftover()); // Spotify is closed: kept for later
        Assert.Single(f.All);
        d.Running = [9];
        Assert.True(tray.PutBackLeftover());
        Assert.Equal("headphones", d.Device);
    }

    [Fact]
    public void An_app_that_refuses_is_tried_again_and_again_but_said_once()
    {
        // Edge's helpers refused for days, every 5 s: 17,000 lines a day in the log (2026-12-20).
        var d = new Devices { Device = "headphones" };
        var f = new Files();
        On(d, f).MoveTo("cable", out _);
        d.Live.Clear();
        d.Refuses = true;
        var lines = new List<string>();
        var tray = new AppSoundRoute("Spotify", d, f, "app-sound.json", new Serilog.LoggerConfiguration().WriteTo.Sink(new Couch.Tests.Fakes.ListSink(lines)).CreateLogger());
        for (int i = 0; i < 20; i++) Assert.False(tray.PutBackLeftover());
        Assert.Single(lines, l => l.Contains("could not be put back"));
        d.Refuses = false;
        Assert.True(tray.PutBackLeftover());
        Assert.Equal("headphones", d.Device);
    }

    [Fact]
    public void A_second_shell_after_a_crash_still_knows_where_it_was_first()
    {
        var d = new Devices { Device = "headphones" };
        var f = new Files();
        On(d, f).MoveTo("cable", out _);
        var again = On(d, f);
        again.MoveTo("cable", out _);
        again.PutBack();
        Assert.Equal("headphones", d.Device);
    }

    [Fact]
    public void A_device_chosen_in_Windows_meanwhile_is_left_and_a_refusal_changes_nothing()
    {
        var d = new Devices();
        var f = new Files();
        var route = On(d, f);
        route.MoveTo("cable", out _);
        d.Device = "kitchen";
        Assert.True(route.PutBack());
        Assert.Equal("kitchen", d.Device);

        d.Refuses = true;
        Assert.False(route.MoveTo("cable", out string why));
        Assert.Contains("refused", why);
        d.Running = [];
        Assert.False(route.MoveTo("cable", out why));
        Assert.Contains("not running", why);
    }

    [Fact]
    public void Windows_long_device_names_are_read_back_as_the_endpoints_id() =>
        Assert.Equal("{0.0.0.00000000}.{abc}", Couch.Platform.Windows.Audio.WindowsAppSoundDevices.Short(
            @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{abc}#{e6327cad-dcec-4949-ae8a-991e976a79d2}"));
}
