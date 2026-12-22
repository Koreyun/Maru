using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Media.Playback;
using Couch.Shell.Pages.Media;
using Couch.Tests.Fakes;
using Serilog;

namespace Couch.Tests.Shell.Media;

/// <summary>A player that records what it was asked and lets the test raise its events. No DLL, no sound.</summary>
public sealed class FakePlayer : IPlayer
{
    public List<string> Calls { get; } = [];
    public bool Disposed { get; private set; }
    public PlayerState State { get; private set; } = PlayerState.Idle;
    public string? Path { get; private set; }
    public TimeSpan Position { get; private set; }
    public TimeSpan? Duration { get; private set; }
    public List<MediaTrack> Audio { get; } = [];
    public List<MediaTrack> Subtitles { get; } = [];
    public IReadOnlyList<MediaTrack> AudioTracks => Audio;
    public IReadOnlyList<MediaTrack> SubtitleTracks => Subtitles;
    public List<TimeSpan> ChapterList { get; } = [];
    public IReadOnlyList<TimeSpan> Chapters => ChapterList;
    public List<string?> ChapterTitles { get; } = [];
    public IReadOnlyList<Chapter> NamedChapters => ChapterList.Select((c, i) => new Chapter(c, i < ChapterTitles.Count ? ChapterTitles[i] : null)).ToList();
    public double Speed { get; private set; } = 1;

    // Offsets and night mode are kept here, not in Calls: the view model sets them on every open.
    public TimeSpan AudioDelay { get; private set; }
    public TimeSpan SubtitleDelay { get; private set; }
    public bool NightMode { get; private set; }
    public List<string> Settings { get; } = [];
    public bool NightModeFails { get; set; }
    public bool VoiceBoost { get; private set; }
    public bool VoiceBoostFails { get; set; }
    public bool SoundPassedThrough { get; set; }
    public bool UpmixStereo { get; private set; }
    public bool CanUpmixStereo { get; set; }
    public bool TrackIsSurround { get; set; }
    public bool SetUpmixStereo(bool on)
    {
        UpmixStereo = on;
        Settings.Add($"upmix {(on ? "on" : "off")}");
        return true;
    }
    public bool SetVoiceBoost(bool on)
    {
        if (VoiceBoostFails) return false;
        VoiceBoost = on;
        Settings.Add($"voice {(on ? "on" : "off")}");
        return true;
    }
    public void SetAudioDelay(TimeSpan delay) { AudioDelay = delay; Settings.Add($"sync {delay.TotalMilliseconds:0}"); }
    public void SetSubtitleDelay(TimeSpan delay) { SubtitleDelay = delay; Settings.Add($"timing {delay.TotalMilliseconds:0}"); }
    public bool SetNightMode(bool on)
    {
        if (NightModeFails) return false;
        NightMode = on;
        Settings.Add($"night {(on ? "on" : "off")}");
        return true;
    }

    public event EventHandler<PlayerState>? StateChanged;
    public event EventHandler<(TimeSpan Position, TimeSpan? Duration)>? PositionChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PlaybackEnded>? Ended;
    public event EventHandler<int?>? BufferingChanged;

    /// <summary>The stream stalls (a fill 0 to 100, -1 unknown) or catches up (null).</summary>
    public void Waiting(int? fill) => BufferingChanged?.Invoke(this, fill);

    /// <summary>Runs as Open begins, before the file is handed over (mpv's own thread reading the old file's position just then).</summary>
    public Action? OnOpening { get; set; }

    public void Open(string path, TimeSpan? startAt = null)
    {
        OnOpening?.Invoke();
        Calls.Add($"open {System.IO.Path.GetFileName(path)}" + (startAt is { } s ? $" at {s.TotalSeconds:0}" : ""));
        Path = path;
        Position = startAt ?? TimeSpan.Zero;
    }

    /// <summary>P8: held paused on its first picture until Play.</summary>
    public void Open(string path, TimeSpan? startAt, bool paused)
    {
        Open(path, startAt);
        if (paused) Calls[^1] += " (held paused)";
    }

    /// <summary>The file's frame rate as mpv would report it once loaded (P8).</summary>
    public double? FrameRate { get; set; }

    public void Play() => Calls.Add("play");
    public void Pause() => Calls.Add("pause");
    public void TogglePause() => Calls.Add("toggle pause");
    public void Seek(TimeSpan position, bool exact = true) => Calls.Add($"seek to {position.TotalSeconds:0}" + (exact ? "" : " (keyframe)"));
    public void SetSpeed(double speed) { Speed = speed; Calls.Add($"speed {speed:0.##}"); }
    public void SetSubtitleSize(string size) => Calls.Add($"subtitle size {size}");
    public void SeekBy(TimeSpan offset) => Calls.Add($"seek by {offset.TotalSeconds:+0;-0}");
    public void SelectAudio(int trackId) => Calls.Add($"audio {trackId}");
    public void SelectSubtitle(int? trackId) => Calls.Add(trackId is { } id ? $"subtitle {id}" : "subtitles off");
    public void Stop() => Calls.Add("stop");

    /// <summary>Subtitles moved above the bar (true) or back (false), in order; kept apart from Calls.</summary>
    public List<Couch.Media.Playback.SubtitleLift> Lifts { get; } = [];
    public void LiftSubtitles(Couch.Media.Playback.SubtitleLift lift) => Lifts.Add(lift);
    public void Dispose() => Disposed = true;

    /// <summary>mpv's sub-add: the file becomes an external track (shown when <paramref name="select"/>) and the list changes.</summary>
    public bool AddSubtitle(string path, string? language, bool select)
    {
        Calls.Add($"add subtitle {System.IO.Path.GetFileName(path)} {language}" + (select ? " (shown)" : ""));
        int id = Subtitles.Count == 0 ? 1 : Subtitles.Max(t => t.Id) + 1;
        if (select) for (int i = 0; i < Subtitles.Count; i++) Subtitles[i] = Subtitles[i] with { IsSelected = false };
        Subtitles.Add(new MediaTrack(id, TrackKind.Subtitle, null, language, "subrip", false, false, true, select, null));
        TracksChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // ---- overlays (mpv's overlay-add and overlay-remove), kept apart from Calls ----

    /// <summary>"add 6 (1520 x 40 at 200,900)", "remove 6", in order.</summary>
    public List<string> OverlayCalls { get; } = [];

    /// <summary>What each overlay id shows now.</summary>
    public Dictionary<int, OverlayImage> Overlays { get; } = [];

    /// <summary>overlay-add fails (an mpv that cannot draw overlays).</summary>
    public bool OverlayFails { get; set; }

    public bool ShowOverlay(int id, OverlayImage image)
    {
        if (OverlayFails) return false;
        Assert.True(OverlayBands.IsPremultiplied(image.Pixels.AsSpan(image.Offset, Math.Min(image.Pixels.Length - image.Offset, image.Stride * (image.Height - 1) + image.Width * 4))),
            $"overlay {id} is not premultiplied");
        OverlayCalls.Add($"add {id} ({image.Width} x {image.Height} at {image.X},{image.Y})");
        Overlays[id] = image;
        return true;
    }

    public void RemoveOverlay(int id)
    {
        OverlayCalls.Add($"remove {id}");
        Overlays.Remove(id);
    }

    // ---- the test plays the part of mpv ----

    public void Playing(double seconds, double duration)
    {
        State = PlayerState.Playing;
        StateChanged?.Invoke(this, State);
        At(seconds, duration);
    }

    public void At(double seconds, double duration)
    {
        Position = TimeSpan.FromSeconds(seconds);
        Duration = TimeSpan.FromSeconds(duration);
        PositionChanged?.Invoke(this, (Position, Duration));
    }

    public void Paused()
    {
        State = PlayerState.Paused;
        StateChanged?.Invoke(this, State);
    }

    public void EndOfFile(double duration) =>
        Ended?.Invoke(this, new PlaybackEnded(Path!, EndReason.EndOfFile, TimeSpan.FromSeconds(duration), TimeSpan.FromSeconds(duration), null));

    /// <summary>The end of the file at any point of it (a stream that stopped coming).</summary>
    public void EndsAt(double seconds, double duration) =>
        Ended?.Invoke(this, new PlaybackEnded(Path!, EndReason.EndOfFile, TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration), null));

    /// <summary>mpv's end of a file it was taken off (another file was opened in its place): it names that file.</summary>
    public void StoppedOld(string path) =>
        Ended?.Invoke(this, new PlaybackEnded(path, EndReason.Stopped, Position, Duration, null));

    public void Error(string message) =>
        Ended?.Invoke(this, new PlaybackEnded(Path!, EndReason.Error, Position, Duration, message));

    public void SetChapters(params double[] seconds)
    {
        ChapterList.Clear();
        ChapterList.AddRange(seconds.Select(TimeSpan.FromSeconds));
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Named chapters: (start in seconds, title).</summary>
    public void SetNamedChapters(params (double Start, string? Title)[] chapters)
    {
        ChapterList.Clear();
        ChapterTitles.Clear();
        foreach (var (start, title) in chapters) { ChapterList.Add(TimeSpan.FromSeconds(start)); ChapterTitles.Add(title); }
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Dolby Atmos" or "DTS:X" while bitstreaming (item 5); set with <see cref="Bitstream"/>.</summary>
    public string? SoundBadge { get; private set; }

    public void Bitstream(string? badge)
    {
        SoundBadge = badge;
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetTracks()

    {
        Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "eng", "truehd", true, false, false, true, 8));
        Audio.Add(new MediaTrack(2, TrackKind.Audio, "Commentary", "eng", "ac3", false, false, false, false, 2));
        Subtitles.Add(new MediaTrack(1, TrackKind.Subtitle, null, "eng", "subrip", false, false, false, false, null));
        Subtitles.Add(new MediaTrack(2, TrackKind.Subtitle, null, "deu", "subrip", false, false, false, false, null));
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class FakePlayerFactory : IPlayerFactory
{
    public PlayerProblem? Problem { get; set; }
    public Exception? Throws { get; set; }
    public FakePlayer Player { get; } = new();
    public long? Handle { get; private set; }

    public PlayerProblem? Check() => Problem;

    public IPlayer Create(long windowHandle)
    {
        if (Throws is not null) throw Throws;
        Handle = windowHandle;
        return Player;
    }
}

/// <summary>A media library in memory, filled by the real indexer from file paths.</summary>
public sealed class MediaWorld : IDisposable
{
    public const string Root = @"D:\Media";
    public static readonly DateTime Start = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);

    public List<string> Log { get; } = [];
    public DateTime Now { get; set; } = Start;
    public FakeMediaFileSystem Files { get; } = new();
    public MediaDatabase Db { get; }
    public DatabaseMediaLibrary Library { get; }
    public ILogger Logger { get; }

    public MediaWorld() : this(null) { }

    /// <summary>On a real file (dbPath, in WAL mode as the shell opens it), else in memory.</summary>
    public MediaWorld(string? dbPath)
    {
        Logger = ListSink.Logger(Log);
        Db = dbPath is null ? MediaDatabase.OpenInMemory(Logger, () => Now) : MediaDatabase.Open(dbPath, Logger, () => Now);
        Library = new DatabaseMediaLibrary(Db, () => Now);
    }

    public MediaWorld Add(params string[] relativePaths)
    {
        foreach (var p in relativePaths) Files.Add(System.IO.Path.Combine(Root, p));
        new MediaIndexer(Files, Db, Logger, new FilenameParser(maxYear: 2027)).Update([Root]);
        return this;
    }

    public long FileId(string relativePath) => Db.FileByPath(System.IO.Path.Combine(Root, relativePath))!.Id;

    public void Played(string relativePath, double? resume, double duration, int count, DateTime when) =>
        Db.SavePlayState(FileId(relativePath), new PlayState(resume, duration, count, when));

    public PlayState State(string relativePath) => Db.GetPlayState(FileId(relativePath));

    public void Dispose() => Db.Dispose();
}
