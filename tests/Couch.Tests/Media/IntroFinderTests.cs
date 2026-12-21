using Couch.Media.Intros;
using Couch.Media.Playback.Mpv;
using Couch.Media.Trickplay;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// Openings found by their sound (Couch.Media.Intros): made-up episodes of tones, each with its
/// own sound and, in most, the same 70 s "song" at a different (odd) place, as a season's
/// opening falls after cold opens of different lengths.
/// </summary>
public sealed class IntroFinderTests
{
    private const int Rate = IntroFingerprint.SampleRate;

    /// <summary>Notes of half a second (three tones with harmonics) from a seed: the same seed is the same music.</summary>
    internal static short[] Music(int seed, double seconds)
    {
        var random = new Random(seed);
        var samples = new short[(int)(seconds * Rate)];
        int note = Rate / 2;
        for (int start = 0; start < samples.Length; start += note)
        {
            var freqs = Enumerable.Range(0, 3).Select(_ => 150 + random.NextDouble() * 2200).ToArray();
            var amps = freqs.Select(_ => 0.3 + random.NextDouble() * 0.7).ToArray();
            for (int i = start; i < Math.Min(samples.Length, start + note); i++)
            {
                double t = (double)i / Rate, v = 0;
                for (int k = 0; k < 3; k++) v += amps[k] * (Math.Sin(2 * Math.PI * freqs[k] * t) + 0.4 * Math.Sin(4 * Math.PI * freqs[k] * t));
                samples[i] = (short)(v * 4000);
            }
        }
        return samples;
    }

    private static readonly short[] Song = Music(999, 70);

    /// <summary>An episode: its own sound, with the song at <paramref name="songAt"/> seconds (none when null).</summary>
    internal static short[] Episode(int seed, double? songAt, double seconds = 240)
    {
        var samples = Music(seed, seconds);
        if (songAt is { } at) Array.Copy(Song, 0, samples, (int)(at * Rate), Song.Length);
        return samples;
    }

    private static IntroPrints Prints(long id, short[] samples, IntroSpan? marked = null) => new(id, IntroFingerprint.Compute(samples), marked);

    private static void Near(double expected, TimeSpan actual, double within = 1.0) =>
        Assert.True(Math.Abs(actual.TotalSeconds - expected) <= within, $"expected about {expected} s, got {actual.TotalSeconds:0.00} s");

    [Fact]
    public void Prints_come_ten_a_second_and_the_same_sound_prints_the_same()
    {
        var a = IntroFingerprint.Compute(Music(1, 10));
        Assert.InRange(a.Length, 97, 100);
        Assert.Equal(a, IntroFingerprint.Compute(Music(1, 10)));
        Assert.NotEqual(a, IntroFingerprint.Compute(Music(2, 10)));
        Assert.Empty(IntroFingerprint.Compute(new short[100]));
    }

    [Fact]
    public void Two_episodes_share_the_song_wherever_it_falls()
    {
        var run = IntroMatcher.Shared(Prints(1, Episode(1, 37.03)).Prints, Prints(2, Episode(2, 101.66)).Prints);
        Assert.NotNull(run);
        Near(37.03, IntroFingerprint.TimeOf(run!.From));
        Near(107.03, IntroFingerprint.TimeOf(run.To));
        Near(101.66 - 37.03, IntroFingerprint.TimeOf(run.Shift), 0.2);
    }

    [Fact]
    public void Episodes_with_nothing_in_common_share_nothing()
    {
        Assert.Null(IntroMatcher.Shared(Prints(1, Episode(1, null)).Prints, Prints(2, Episode(2, null)).Prints));
        // A short jingle (8 s) is not an opening.
        var jingle = Music(5, 8);
        var a = Episode(1, null);
        var b = Episode(2, null);
        Array.Copy(jingle, 0, a, 20 * Rate, jingle.Length);
        Array.Copy(jingle, 0, b, 90 * Rate, jingle.Length);
        Assert.Null(IntroMatcher.Shared(Prints(1, a).Prints, Prints(2, b).Prints));
    }

    [Fact]
    public void The_opening_is_what_the_other_episodes_share_and_an_episode_without_one_gets_none()
    {
        var season = new[]
        {
            Prints(1, Episode(1, null)), // a first episode with no opening
            Prints(2, Episode(2, 40.4)),
            Prints(3, Episode(3, 0)),
            Prints(4, Episode(4, 55.55)),
        };
        var found = IntroMatcher.Find(season[1], season);
        Assert.NotNull(found);
        Near(40.4, found!.Span.Start);
        Near(110.4, found.Span.End);
        Assert.Equal(2, found.Agreeing);
        Assert.Equal(3, found.Compared);
        Assert.False(found.LinedUpOnChapters);
        Assert.Null(IntroMatcher.Find(season[0], season));
    }

    [Fact]
    public void Sound_shared_with_only_one_other_episode_is_a_recap_not_an_opening()
    {
        // Episode 2 opens with 30 s of episode 1's end ("previously on"); nothing else is shared.
        var one = Episode(1, null);
        var two = Episode(2, null);
        Array.Copy(one, 150 * Rate, two, 0, 30 * Rate);
        var season = new[] { Prints(1, one), Prints(2, two), Prints(3, Episode(3, null)), Prints(4, Episode(4, null)) };
        Assert.NotNull(IntroMatcher.Shared(season[1].Prints, season[0].Prints));
        Assert.Null(IntroMatcher.Find(season[1], season));
    }

    [Fact]
    public void An_intro_chapter_in_another_episode_gives_the_edges()
    {
        // Episode 3 marks its intro from 0 to 62 s (the release ends it before the song does).
        var marked = new IntroSpan(TimeSpan.Zero, TimeSpan.FromSeconds(62));
        var season = new[] { Prints(2, Episode(2, 40.4)), Prints(3, Episode(3, 0), marked), Prints(4, Episode(4, 55.55)) };
        var found = IntroMatcher.Find(season[0], season);
        Assert.NotNull(found);
        Assert.True(found!.LinedUpOnChapters);
        Near(40.4, found.Span.Start);
        Near(102.4, found.Span.End);
    }

    [Fact]
    public void A_season_of_two_needs_only_the_other_episode()
    {
        var season = new[] { Prints(1, Episode(1, 12.3)), Prints(2, Episode(2, 80)) };
        var found = IntroMatcher.Find(season[0], season);
        Assert.NotNull(found);
        Near(12.3, found!.Span.Start);
    }

    [Fact]
    public void The_schedule_never_reads_during_a_game_and_only_the_playing_season_during_play()
    {
        var idle = new TrickplayConditions { SinceLastInput = TimeSpan.FromMinutes(5) };
        Assert.Equal(TrickplayGo.Run, IntroSchedule.Decide(idle, false).Go);
        Assert.Equal(TrickplayGo.Off, IntroSchedule.Decide(idle with { Enabled = false }, false).Go);
        Assert.Equal(TrickplayGo.Wait, IntroSchedule.Decide(idle with { GameRunning = true }, true).Go);
        Assert.Equal(TrickplayGo.Wait, IntroSchedule.Decide(idle with { SinceLastInput = TimeSpan.FromSeconds(3) }, false).Go);
        var playing = idle with { PlayingFileId = 7 };
        Assert.Equal(TrickplayGo.Wait, IntroSchedule.Decide(playing, false).Go);
        Assert.Equal(TrickplayGo.Wait, IntroSchedule.Decide(playing with { PlayerBusy = true }, true).Go);
        var run = IntroSchedule.Decide(playing, true);
        Assert.Equal(TrickplayGo.Run, run.Go);
        Assert.Equal(IntroSchedule.PaceWhilePlaying, run.Pace);
        Assert.Equal(IntroSchedule.MaxSpeedWhilePlaying, run.MaxSpeed);
        Assert.Null(IntroSchedule.Decide(idle, false).MaxSpeed);
    }

    [Fact]
    public void Mpvs_wav_is_read_past_its_extensible_header_even_with_a_size_left_at_zero()
    {
        string path = Path.Combine(Path.GetTempPath(), "maru-intro-wav-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            File.WriteAllBytes(path, Wav([1, -2, 3], extensible: true, dataSize: 0));
            Assert.Equal(new short[] { 1, -2, 3 }, IntroReader.ReadWav(path));
            File.WriteAllBytes(path, Wav([5, 6], extensible: false, dataSize: 4));
            Assert.Equal(new short[] { 5, 6 }, IntroReader.ReadWav(path));
            File.WriteAllBytes(path, [1, 2, 3]);
            Assert.Throws<InvalidDataException>(() => IntroReader.ReadWav(path));
        }
        finally { File.Delete(path); }
    }

    internal static byte[] Wav(short[] samples, bool extensible = true, int? dataSize = null)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int fmtSize = extensible ? 40 : 16;
        w.Write("RIFF"u8);
        w.Write(0);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(fmtSize);
        w.Write((short)(extensible ? -2 : 1));
        w.Write((short)1);
        w.Write(Rate);
        w.Write(Rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        if (extensible) w.Write(new byte[24]);
        w.Write("data"u8);
        w.Write(dataSize ?? samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    // ---- the reader and the finder, with a fake mpv that writes the WAV ----

    /// <summary>An mpv that "plays" a file by writing its made-up sound to ao-pcm-file, then ends; or fails for a path with "broken".</summary>
    internal sealed class WavMpv(Func<string, short[]> sound, List<string> opened) : IMpv
    {
        /// <summary>What time-pos answers (null: unavailable), and every property set.</summary>
        public string? TimePos { get; set; }
        public List<string> Set { get; } = [];

        private readonly Dictionary<string, string> _options = [];
        private readonly Queue<MpvEvent> _events = new();
        private string? _path;

        public void SetOption(string name, string value) => _options[name] = value;
        public void Initialize() { }
        public void Command(params string[] args)
        {
            _path = args[1];
            opened.Add(_path);
            if (_path.Contains("broken")) { _events.Enqueue(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Error, EndError = -13 }); return; }
            Assert.Equal("pcm", _options["ao"]);
            Assert.Equal("no", _options["vid"]);
            File.WriteAllBytes(_options["ao-pcm-file"], Wav(sound(_path)));
            _events.Enqueue(new MpvEvent(MpvEventId.FileLoaded));
            _events.Enqueue(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Eof });
        }
        public void SetProperty(string name, string value) => Set.Add($"{name}={value}");
        public string? GetProperty(string name) => name == "time-pos" ? TimePos : _path is not null && _path.Contains("marked") ? name switch
        {
            "chapter-list/count" => "2",
            "chapter-list/0/time" => "0", "chapter-list/0/title" => "Intro",
            "chapter-list/1/time" => "62", "chapter-list/1/title" => "Scene 2",
            "duration" => "240",
            _ => null,
        } : name == "duration" ? "240" : null;
        public void ObserveProperty(ulong id, string name, MpvFormat format) { }
        public void RequestLogMessages(string minLevel) { }
        public MpvEvent WaitEvent(double timeoutSeconds) => _events.Count > 0 ? _events.Dequeue() : new MpvEvent(MpvEventId.None);
        public void Wakeup() { }
        public void Dispose() { }
    }

    [Fact]
    public void A_season_is_read_once_matched_and_matched_again_only_when_an_episode_comes()
    {
        var log = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "maru-intros-" + Guid.NewGuid().ToString("N"));
        var opened = new List<string>();
        var sounds = new Dictionary<string, short[]>
        {
            ["S01E01.mkv"] = Episode(1, null),
            ["S01E02.mkv"] = Episode(2, 40.4),
            ["S01E03 marked.mkv"] = Episode(3, 0),
            ["S01E04.mkv"] = Episode(4, 55.55),
            ["S01E05 broken.mkv"] = Episode(5, 10),
            ["S01E06.mkv"] = Episode(6, 70.7),
        };
        try
        {
            var reader = new IntroReader(() => new WavMpv(p => sounds[p], opened), root, ListSink.Logger(log));
            IntroFinder Finder() => new(reader, new IntroCache(root, ListSink.Logger(log)), ListSink.Logger(log))
            {
                Sleep = (_, _) => { },
                Stamp = p => sounds.ContainsKey(p) ? ((long)sounds[p].Length, 1L) : null,
            };
            var finder = Finder();
            IntroSeason Season(int count) => new(1, 1, "Fool Night S1", sounds.Keys.Take(count).Select((p, i) => new IntroEpisode(i + 1, p, i + 1)).ToList());
            var go = () => new IntroVerdict(TrickplayGo.Run, "test");

            var first = finder.Run(Season(5), go, CancellationToken.None);
            Assert.Equal(IntroOutcome.Done, first.Outcome);
            Assert.Equal([2L, 3L, 4L], first.Changed.Order()); // E03's own chapter still wins in the player
            Assert.Equal(5, opened.Count);
            Assert.True(finder.IsDone(Season(5)));
            Near(40.4, finder.Found(2, "S01E02.mkv")!.Start);
            Near(102.4, finder.Found(2, "S01E02.mkv")!.End); // E03's intro chapter gives the end
            Assert.Null(finder.Found(1, "S01E01.mkv"));
            Assert.Contains(log, l => l.Contains("intros: file 3: read 240 s of sound") && l.Contains("its chapters mark the intro at 0:00.0 to 1:02.0"));
            Assert.Contains(log, l => l.Contains("intros: file 5 (S01E05 broken.mkv) not read"));
            Assert.Contains(log, l => l.Contains("Fool Night S1 E1 (file 1): no opening shared"));
            Assert.False(Directory.EnumerateFiles(root, "*.wav").Any());

            // The shell starts again: nothing is read again, nothing changes.
            opened.Clear();
            var again = Finder();
            Assert.Equal([], again.Run(Season(4), go, CancellationToken.None).Changed);
            Assert.Empty(opened);

            // A new episode: only it is read, and every episode is matched against it.
            Assert.False(again.IsDone(Season(6)));
            var more = again.Run(Season(6), go, CancellationToken.None);
            Assert.Contains(6L, more.Changed);
            Assert.Equal(["S01E05 broken.mkv", "S01E06.mkv"], opened);
            Near(70.7, again.Found(6, "S01E06.mkv")!.Start);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_finder_stops_when_the_rules_say_wait_and_carries_on_later()
    {
        var log = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "maru-intros-" + Guid.NewGuid().ToString("N"));
        var opened = new List<string>();
        var sounds = new Dictionary<string, short[]> { ["a.mkv"] = Episode(1, 5), ["b.mkv"] = Episode(2, 50), ["c.mkv"] = Episode(3, 20) };
        try
        {
            var finder = new IntroFinder(new IntroReader(() => new WavMpv(p => sounds[p], opened), root, ListSink.Logger(log)), new IntroCache(root, ListSink.Logger(log)), ListSink.Logger(log))
            {
                Sleep = (_, _) => { },
                Stamp = p => ((long)sounds[p].Length, 1L),
            };
            var season = new IntroSeason(1, 1, "Show S1", sounds.Keys.Select((p, i) => new IntroEpisode(i + 1, p, i + 1)).ToList());
            var result = finder.Run(season, () => opened.Count < 2 ? new IntroVerdict(TrickplayGo.Run, "idle") : new IntroVerdict(TrickplayGo.Wait, "in use"), CancellationToken.None);
            // The first episode is read; the second is stopped as it starts (a press: in use) and kept for later.
            Assert.Equal(IntroOutcome.Waiting, result.Outcome);
            Assert.Equal(["a.mkv", "b.mkv"], opened);
            Assert.False(finder.IsDone(season));
            Assert.Contains(log, l => l.Contains("intros: file 2: reading stopped (in use); it is read again later"));
            Assert.DoesNotContain(log, l => l.Contains("file 2 (b.mkv) not read"));
            Assert.Equal(IntroOutcome.Done, finder.Run(season, () => new IntroVerdict(TrickplayGo.Run, "idle"), CancellationToken.None).Outcome);
            Assert.Equal(["a.mkv", "b.mkv", "b.mkv", "c.mkv"], opened);
            Assert.True(finder.IsDone(season));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void While_a_film_plays_the_reading_is_held_back_when_it_runs_ahead_of_its_speed()
    {
        var log = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "maru-intros-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mpv = new WavMpv(_ => Episode(1, 5), []) { TimePos = "600" };
            var reader = new IntroReader(() => mpv, root, ListSink.Logger(log));
            var reading = reader.Read(1, "a.mkv", new IntroReadOptions(), () => new IntroVerdict(TrickplayGo.Run, "playing") { MaxSpeed = 8 }, CancellationToken.None, out var stopped);
            Assert.NotNull(reading);
            Assert.Null(stopped);
            Assert.Equal("pause=yes", mpv.Set[0]);

            var free = new WavMpv(_ => Episode(1, 5), []) { TimePos = "600" };
            Assert.NotNull(new IntroReader(() => free, root, ListSink.Logger(log)).Read(1, "a.mkv", new IntroReadOptions(), () => new IntroVerdict(TrickplayGo.Run, "idle"), CancellationToken.None, out _));
            Assert.Empty(free.Set);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}