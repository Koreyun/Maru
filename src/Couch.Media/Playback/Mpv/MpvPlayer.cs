using System.Globalization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Playback.Mpv;

/// <summary>
/// <see cref="IPlayer"/> over one mpv instance. mpv's events are read on a background thread
/// and turned into this class's events there. Every action is logged with the state before
/// and after, as hardware actions are.
/// </summary>
public sealed class MpvPlayer : IPlayer
{
    // reply ids for mpv_observe_property
    private const ulong TimePos = 1, DurationId = 2, PauseId = 3, TrackListId = 4, ChapterListId = 5, SpeedId = 6, AudioChannelsId = 7,
        WaitingId = 8, FillId = 9;

    /// <summary>
    /// Options that must never stop a film from playing: an mpv that does not know one (an older
    /// build) or cannot apply it gets it skipped and logged. vo, hwdec, wid and the input options
    /// are required: without them mpv cannot draw in the shell's window as Maru expects.
    /// </summary>
    internal static bool IsOptional(string name) =>
        name.StartsWith("sub-", StringComparison.Ordinal) || name.StartsWith("audio-", StringComparison.Ordinal)
        || name is "osd-level" or "ytdl" or "gpu-api" or "target-colorspace-hint" or "alang" or "slang" or "af" or "background-color"
            or "gpu-shader-cache" or "gpu-shader-cache-dir";

    private readonly IMpv _mpv;
    private readonly ILogger _log;
    private readonly MpvPlayerOptions _options;
    private readonly Thread? _events;
    private readonly object _gate = new();
    private volatile bool _disposed;

    private PlayerState _state = PlayerState.Idle;
    private string? _path;
    // The files loadfiles replaced, oldest first: mpv's end-file for each arrives after _path is
    // already the new one. With where each stood, for its "ended" line (it said "Stopped at 0:00":
    // Open had reset the position), and whether it had loaded (one replaced before mpv started it
    // may never get an end-file).
    private readonly Queue<(string Path, TimeSpan Position, TimeSpan? Duration, bool Loaded)> _replaced = new();
    private TimeSpan _position;
    private TimeSpan? _duration;
    private bool _paused;
    private IReadOnlyList<MediaTrack> _tracks = [];
    private IReadOnlyList<Chapter> _chapters = [];
    private double _speed = 1;
    private TimeSpan _audioDelay, _subtitleDelay;
    private bool _nightMode;
    private bool _upmixStereo;
    private bool _surroundUpmixed; // the running (or starting) router upmixes stereo
    // Voice boost: on or off, and the track's channel layout its filter was last built for (null:
    // general form).
    private bool _voiceBoost;
    private string? _audioLayout;
    private string _appliedAf = "";
    // The sound leaves the PC as it is (spdif), so af does nothing to it.
    private bool _bitstream;
    // Sound to a receiver: on while audio-spdif is set; once it fails it stays off for this player.
    private bool _passthrough;
    private bool _passthroughFellBack;
    private string? _soundBadge;
    // RTX Video: decided once per file, when its picture's size and colour are known.
    private bool _rtxDecided;
    private bool _rtxApplied;
    // Surround from several sound devices: the running router, and a count that makes a late start
    // for an older track give up.
    private Couch.Core.Audio.Surround.ISurroundSession? _surround;
    private Couch.Core.Audio.Surround.SurroundSetup? _surroundSetup; // what it was started with
    private string? _surroundLayout; // the sound track's channels now, for a start that came too late
    private int _surroundWanted;
    private bool _surroundStarting;

    /// <summary>The real player: loads libmpv (see <see cref="LibMpv"/> for where the DLL must be).</summary>
    public static MpvPlayer Create(MpvPlayerOptions options, ILogger log)
    {
        var mpv = LibMpv.Create(options.LibraryPath);
        try { return new(mpv, options, log); }
        catch
        {
            // A required option or Initialize refused: nothing owns the mpv core yet, and each
            // try again would leave one more behind.
            mpv.Dispose();
            throw;
        }
    }

    /// <param name="startEventThread">False in tests, which feed events to <see cref="Handle"/>
    /// themselves.</param>
    public MpvPlayer(IMpv mpv, MpvPlayerOptions options, ILogger log, bool startEventThread = true)
    {
        _mpv = mpv;
        _log = log;
        _options = options;

        var opts = options.ToMpvOptions();
        _log.Line("player: mpv options: " + string.Join(' ', opts.Select(o => $"{o.Name}={o.Value}")));
        foreach (var (name, value) in opts)
        {
            if (!IsOptional(name) && !options.Extra.ContainsKey(name)) { _mpv.SetOption(name, value); continue; }
            // Styling and extras must never stop a film from playing: an mpv that does not know
            // an option gets its older name, else that option is skipped and logged.
            try { _mpv.SetOption(name, value); }
            catch (MpvException) when (MpvPlayerOptions.OlderName(name) is { } older)
            {
                try { _mpv.SetOption(older, value); _log.Line($"player: this mpv knows {name} as {older}"); }
                catch (MpvException ex) { _log.Warn($"player: option {name} not set: {ex.Message}"); }
            }
            catch (MpvException ex) { _log.Warn($"player: option {name} not set: {ex.Message}"); continue; }
            if (name == "af")
            {
                _nightMode = options.NightMode;
                _upmixStereo = options.UpmixStereo;
                _voiceBoost = options.VoiceBoost;
                _appliedAf = value;
            }
        }
        _passthrough = options.AudioPassthrough && options.PassthroughCodecs.Length > 0;
        if (options.PassthroughWhy.Length > 0) _log.Line("player: " + options.PassthroughWhy);
        if (options.Rtx is { Any: true } rtx)
            _log.Line($"player: rtx video asked (sharpen {(rtx.Sharpen ? "on" : "off")}, hdr {(rtx.Hdr ? "on" : "off")}); graphics card {rtx.Gpu?.ToString() ?? "unknown"}; decided per film");
        _mpv.Initialize();
        _mpv.RequestLogMessages(options.LogLevel);
        _mpv.ObserveProperty(TimePos, "time-pos", MpvFormat.Double);
        _mpv.ObserveProperty(DurationId, "duration", MpvFormat.Double);
        _mpv.ObserveProperty(PauseId, "pause", MpvFormat.Flag);
        _mpv.ObserveProperty(TrackListId, "track-list", MpvFormat.None);
        _mpv.ObserveProperty(ChapterListId, "chapter-list", MpvFormat.None);
        _mpv.ObserveProperty(SpeedId, "speed", MpvFormat.Double);
        // The sound track's channel layout as decoded (before af): Voice boost is built for it.
        _mpv.ObserveProperty(AudioChannelsId, "audio-params/channels", MpvFormat.String);
        // Waiting for a stream to arrive (Plex): playback held until the read-ahead fills again.
        _mpv.ObserveProperty(WaitingId, "paused-for-cache", MpvFormat.Flag);
        _mpv.ObserveProperty(FillId, "cache-buffering-state", MpvFormat.Int64);

        if (startEventThread)
        {
            _events = new Thread(EventLoop) { IsBackground = true, Name = "mpv events" };
            _events.Start();
        }
    }

    public PlayerState State { get { lock (_gate) return _state; } }
    public string? Path { get { lock (_gate) return _path; } }
    public TimeSpan Position { get { lock (_gate) return _position; } }
    public TimeSpan? Duration { get { lock (_gate) return _duration; } }
    public IReadOnlyList<MediaTrack> AudioTracks => Tracks(TrackKind.Audio);
    public IReadOnlyList<MediaTrack> SubtitleTracks => Tracks(TrackKind.Subtitle);
    public IReadOnlyList<TimeSpan> Chapters { get { lock (_gate) return _chapters.Select(c => c.Start).ToList(); } }
    public IReadOnlyList<Chapter> NamedChapters { get { lock (_gate) return _chapters; } }
    public double Speed { get { lock (_gate) return _speed; } }
    public TimeSpan AudioDelay { get { lock (_gate) return _audioDelay; } }
    public TimeSpan SubtitleDelay { get { lock (_gate) return _subtitleDelay; } }
    public bool NightMode { get { lock (_gate) return _nightMode; } }
    public bool VoiceBoost { get { lock (_gate) return _voiceBoost; } }
    public bool UpmixStereo { get { lock (_gate) return _upmixStereo; } }
    public bool CanUpmixStereo => _options.SurroundSessions is not null && _options.SurroundAsSet() is not null;
    public bool TrackIsSurround { get { lock (_gate) return Couch.Core.Audio.Surround.SurroundAuto.ChannelsOf(_surroundLayout) > 2; } }

    /// <summary>Upmix stereo on or off: a stereo track playing now starts or stops the router (logged).</summary>
    public bool SetUpmixStereo(bool on)
    {
        string? layout;
        lock (_gate) { _upmixStereo = on; layout = _surroundLayout; }
        _log.Line($"player: upmix stereo {(on ? "on" : "off")} (setting SurroundUpmixFilms){(layout is null ? "" : $"; the track is {layout}")}");
        if (layout is not null) ConsiderSurround(layout);
        return true;
    }

    /// <summary>The sound goes to a receiver as it is (bitstreamed), so Voice boost and Night mode
    /// cannot change it.</summary>
    public bool SoundPassedThrough { get { lock (_gate) return _bitstream; } }

    /// <summary>"Dolby Atmos" or "DTS:X" while that sound goes to a receiver as it is (Core
    /// SoundBadge), else null.</summary>
    public string? SoundBadge { get { lock (_gate) return _soundBadge; } }

    /// <summary>Sound is passed through (audio-spdif set and not fallen back to PCM).</summary>
    public bool Passthrough { get { lock (_gate) return _passthrough; } }

    /// <summary>The RTX Video filter is in mpv's vf for the file playing.</summary>
    public bool RtxApplied { get { lock (_gate) return _rtxApplied; } }

    private IReadOnlyList<MediaTrack> Tracks(TrackKind kind) { lock (_gate) return _tracks.Where(t => t.Kind == kind).ToList(); }

    public event EventHandler<PlayerState>? StateChanged;
    public event EventHandler<(TimeSpan Position, TimeSpan? Duration)>? PositionChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PlaybackEnded>? Ended;

    // ---- actions ----

    public void Open(string path, TimeSpan? startAt = null) => Open(path, startAt, paused: false);

    /// <summary>Paused: mpv loads the file and holds its first picture until <see cref="Play"/> (P8's
    /// refresh-rate match).</summary>
    public void Open(string path, TimeSpan? startAt, bool paused)
    {
        _log.Line($"player: open {path}" + (startAt is { } s ? $" at {Clock(s)}" : "") + (paused ? ", held paused" : "") + $" (was {State}{(Path is { } p ? $", {p}" : "")})");
        // "start" applies to the next file loaded; "none" = from the beginning.
        _mpv.SetProperty("start", startAt is { } at ? Seconds(at) : "none");
        _mpv.SetProperty("pause", paused ? "yes" : "no");
        _paused = paused;
        RemoveRtx("a new file opens");
        // The next file's channels are not known yet: Voice boost goes back to its general form,
        // which keeps any layout, so the sound device is not reopened for a mismatched one.
        ForgetAudioLayout("a new file opens");
        lock (_gate)
        {
            _rtxDecided = false;
            _soundBadge = null;
            _bitstream = false;
            if (_path is not null && _state != PlayerState.Idle)
                _replaced.Enqueue((_path, _position, _duration, _state != PlayerState.Loading));
            _path = path;
            _position = startAt ?? TimeSpan.Zero;
            _duration = null;
            _tracks = [];
            _chapters = [];
        }
        SetState(PlayerState.Loading);
        _mpv.Command("loadfile", path, "replace");
    }

    public void SetRequestHeaders(IReadOnlyList<string> headers)
    {
        // A comma separates mpv's list items: a value holding one would be cut in two.
        var kept = headers.Where(h => !h.Contains(',')).ToList();
        Do($"{kept.Count} request header(s) for web addresses ({string.Join(", ", kept.Select(h => h.Split(':')[0]))}; values not logged)",
            () => _mpv.SetProperty("http-header-fields", string.Join(",", kept)));
    }

    public void Play() => Do("play", () => _mpv.SetProperty("pause", "no"));

    /// <summary>container-fps (what the file says), else estimated-vf-fps (measured from the frames);
    /// null when neither is known.</summary>
    public double? FrameRate
    {
        get
        {
            foreach (var name in (string[])["container-fps", "estimated-vf-fps"])
                if (double.TryParse(Property(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) && fps > 0 && !double.IsInfinity(fps))
                    return fps;
            return null;
        }
    }

    public void Pause() => Do("pause", () => _mpv.SetProperty("pause", "yes"));

    public void TogglePause()
    {
        // mpv's own pause, not State: a file still loading is Loading whether it is held or not.
        if (_paused) Play(); else Pause();
    }

    public void Seek(TimeSpan position, bool exact = true) =>
        Do($"seek to {Clock(position)}{(exact ? "" : " (keyframe)")}", () => _mpv.Command("seek", Seconds(position), exact ? "absolute+exact" : "absolute+keyframes"));

    public void SeekBy(TimeSpan offset) => Do($"seek by {offset.TotalSeconds:+0;-0}s", () => _mpv.Command("seek", Seconds(offset), "relative+exact"));

    public void SelectAudio(int trackId)
    {
        // Another track may have other channels (a stereo commentary under a 5.1 film).
        ForgetAudioLayout($"audio track {trackId} chosen");
        Do($"audio track {trackId}", () => _mpv.SetProperty("aid", trackId.ToString(CultureInfo.InvariantCulture)));
    }

    public void SelectSubtitle(int? trackId) => Do(trackId is { } id ? $"subtitle track {id}" : "subtitles off",
        () => _mpv.SetProperty("sid", trackId?.ToString(CultureInfo.InvariantCulture) ?? "no"));

    public void SetSpeed(double speed)
    {
        double s = Math.Clamp(speed, 0.25, 4);
        Do($"speed {s.ToString("0.##", CultureInfo.InvariantCulture)}x", () => _mpv.SetProperty("speed", s.ToString("0.##", CultureInfo.InvariantCulture)));
    }

    public void SetSubtitleSize(string size) =>
        Do($"subtitle size {size}", () => _mpv.SetProperty("sub-font-size", MpvPlayerOptions.SubtitleFontSize(size)));

    public void Stop() => Do("stop", () => _mpv.Command("stop"));

    /// <summary>mpv's sub-add: "select" shows it now, "auto" only adds it; the title is left empty so
    /// the track reads by its language.</summary>
    public bool AddSubtitle(string path, string? language, bool select)
    {
        int before = SubtitleTracks.Count;
        try
        {
            Do($"add subtitle {path} ({language ?? "language unknown"}{(select ? ", shown" : "")}; {before} subtitle track(s) before)",
                () => _mpv.Command("sub-add", path, select ? "select" : "auto", "", language ?? ""));
            return true;
        }
        catch (MpvException ex)
        {
            _log.Warn($"player: the subtitle could not be added: {ex.Message}");
            return false;
        }
    }

    // mpv keeps audio-delay and sub-delay across files, so the view model sets them on every open.
    public void SetAudioDelay(TimeSpan delay)
    {
        // While surround plays, mpv's own value also takes off the router's delay
        // (SurroundLipSyncMs); AudioDelay stays the person's.
        TimeSpan off = SurroundLipSync;
        Do($"sound sync {Millis(delay)} (was {Millis(AudioDelay)}){(off > TimeSpan.Zero ? $", {Millis(-off)} more for surround" : "")}",
            () => _mpv.SetProperty("audio-delay", Seconds(delay - off)));
        lock (_gate) _audioDelay = delay;
    }

    private TimeSpan SurroundLipSync
    {
        // The router's own delay and, for stereo upmixed, the upmix's (Core SpectralUpmix, 21 ms).
        get { lock (_gate) return _surround is { } s && _surroundSetup is { } su ? TimeSpan.FromMilliseconds(su.LipSyncMs) + s.AddedDelay : TimeSpan.Zero; }
    }

    /// <summary>Surround is playing: the sound goes through the router (setting SurroundAuto).</summary>
    public bool SurroundPlaying { get { lock (_gate) return _surround is not null; } }

    // ---- surround from several sound devices (setting SurroundAuto) ----

    /// <summary>
    /// The decoded track's channels are known: more than two starts the router (off the event thread,
    /// it takes about a second) and moves mpv's sound to its virtual device; two or fewer stops it.
    /// </summary>
    internal void ConsiderSurround(string? layout)
    {
        if (_options.SurroundSessions is null || string.IsNullOrEmpty(layout)) return;
        int channels = Couch.Core.Audio.Surround.SurroundAuto.ChannelsOf(layout);
        var setup = _options.SurroundAsSet();
        bool upmix = Couch.Core.Audio.Surround.SurroundAuto.Upmixed(channels);
        string? whyNot;
        bool restart = false;
        int wanted;
        lock (_gate)
        {
            whyNot = Couch.Core.Audio.Surround.SurroundAuto.Decide(setup, channels, Passthrough, _upmixStereo);
            _surroundLayout = layout;
            // Stereo to 5.1 or back with the router running: started again the other way.
            if (whyNot is null && _surround is not null && _surroundUpmixed != upmix) restart = true;
            else if (whyNot is null && (_surround is not null || _surroundStarting)) return;
        }
        if (restart) StopSurround(upmix ? "the track is stereo now: upmixed instead" : "the track has surround channels now: played as mixed instead");
        lock (_gate)
        {
            if (whyNot is not null && _surround is null && !_surroundStarting) { _log.Line($"player: no surround ({whyNot}; {layout})"); return; }
            wanted = ++_surroundWanted;
            if (whyNot is null) _surroundStarting = true;
        }
        if (whyNot is not null) { StopSurround(whyNot); return; }
        lock (_gate) _surroundUpmixed = upmix;
        _log.Line($"player: surround for {layout}: starting the router{(upmix ? ", upmixed to every speaker (setting SurroundUpmixFilms)" : "")} ({setup!.Describe()})");
        ThreadPool.QueueUserWorkItem(_ => StartSurround(setup, wanted, upmix));
    }

    private void StartSurround(Couch.Core.Audio.Surround.SurroundSetup setup, int wanted, bool upmix)
    {
        var sessions = _options.SurroundSessions!;
        // The TV's device is opened exclusively for Dolby Digital, which fails while any other stream
        // is open on it: the player moves to the virtual device first (silent until the router runs)
        // and the interface sounds let go.
        string? early = sessions.FindVirtualDevice(setup);
        if (early is not null) MoveSound("wasapi/" + early, "to the virtual device before the router starts");
        Couch.Core.Audio.Surround.SurroundNow.Claim();
        var session = upmix ? sessions.StartMusic(setup, () => true, out string why) : sessions.Start(setup, out why);
        bool keep;
        string? wantedAgain = null;
        lock (_gate)
        {
            _surroundStarting = false;
            // The track went from stereo to surround (or back) while it started: started again the other way.
            bool otherWay = upmix != Couch.Core.Audio.Surround.SurroundAuto.Upmixed(Couch.Core.Audio.Surround.SurroundAuto.ChannelsOf(_surroundLayout));
            keep = session is not null && wanted == _surroundWanted && !_disposed && _state != PlayerState.Idle && !otherWay;
            if (keep) { _surround = session; _surroundSetup = setup; }
            // Stereo and back while it started: this one is not wanted, but the track playing now may be.
            else if ((wanted != _surroundWanted || (otherWay && session is not null)) && !_disposed && _state != PlayerState.Idle) wantedAgain = _surroundLayout;
        }
        if (session is null || !keep)
        {
            if (session is null) _log.Warn($"player: surround could not start ({why}); the sound plays as before");
            else { session.Dispose(); _log.Line("player: surround started after it stopped being wanted; stopped again"); }
            if (wantedAgain is not null) ConsiderSurround(wantedAgain);
            bool wantedNow;
            lock (_gate) wantedNow = _surround is not null || _surroundStarting;
            if (!wantedNow)
            {
                if (early is not null && !_disposed) MoveSound("auto", "back to Windows' device");
                Couch.Core.Audio.Surround.SurroundNow.Release();
            }
            return;
        }
        Couch.Core.Audio.Surround.SurroundNow.Started(session);
        try
        {
            if (early != session.VirtualDeviceId) _mpv.SetProperty("audio-device", "wasapi/" + session.VirtualDeviceId);
            _mpv.SetProperty("audio-delay", Seconds(AudioDelay - SurroundLipSync));
            _log.Line($"player: surround playing; sound to the virtual device ({session.VirtualDeviceId}), sound sync {Millis(AudioDelay - SurroundLipSync)}");
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: surround: mpv could not move its sound ({ex.Message}); stopping the router");
            StopSurround("mpv refused the device");
        }
        // Stopped by another thread since it was kept: the notices and the device above came after that stop.
        bool stopped, other;
        lock (_gate) { stopped = _surround != session; other = _surround is not null || _surroundStarting; }
        if (stopped)
        {
            Couch.Core.Audio.Surround.SurroundNow.Stopped(session);
            if (!other && !_disposed)
            {
                MoveSound("auto", "back to Windows' device (surround stopped as it began)");
                // The page may close (mpv freed) right here, and nothing catches it on this thread.
                try { SetAudioDelay(AudioDelay); }
                catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { _log.Line($"player: surround: sound sync back: {ex.Message}"); }
            }
        }
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sound back to Windows' device first (no gap in the film's sound), then the router
    /// stops.</summary>
    internal void StopSurround(string why)
    {
        Couch.Core.Audio.Surround.ISurroundSession? session;
        lock (_gate)
        {
            _surroundWanted++;
            session = _surround;
            _surround = null;
            if (_disposed || _state == PlayerState.Idle) _surroundLayout = null; // the film is over: nothing to start again for
        }
        if (session is null) return;
        if (!_disposed)
        {
            try
            {
                _mpv.SetProperty("audio-device", "auto");
                _mpv.SetProperty("audio-delay", Seconds(AudioDelay));
            }
            catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { _log.Line($"player: surround: sound back to Windows' device: {ex.Message}"); }
        }
        session.Dispose();
        Couch.Core.Audio.Surround.SurroundNow.Stopped(session);
        Couch.Core.Audio.Surround.SurroundNow.Release();
        _log.Line($"player: surround stopped ({why}); sound back to Windows' own device");
    }

    private void MoveSound(string device, string why)
    {
        try { _mpv.SetProperty("audio-device", device); _log.Line($"player: sound {why}"); }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { _log.Line($"player: sound {why}: {ex.Message}"); }
    }

    public void SetSubtitleDelay(TimeSpan delay)
    {
        Do($"subtitle timing {Millis(delay)} (was {Millis(SubtitleDelay)})", () => _mpv.SetProperty("sub-delay", Seconds(delay)));
        lock (_gate) _subtitleDelay = delay;
    }

    /// <summary>Night mode on or off: mpv's af rebuilt with
    /// <see cref="MpvPlayerOptions.NightModeFilter"/> in or out, logged before and after.</summary>
    public bool SetNightMode(bool on)
    {
        bool voice;
        string? layout;
        lock (_gate) { voice = _voiceBoost; layout = _audioLayout; }
        if (!ApplyAudioFilters(voice, on, layout, $"night mode {(on ? "on" : "off")}")) return false;
        lock (_gate) _nightMode = on;
        return true;
    }

    /// <summary>Voice boost on or off (Couch.Core.Audio.VoiceBoost, built for the track's channels),
    /// logged before and after.</summary>
    public bool SetVoiceBoost(bool on)
    {
        bool night;
        string? layout;
        lock (_gate) { night = _nightMode; layout = _audioLayout; }
        string what = $"voice boost {(on ? "on" : "off")}" + (on ? $": {Couch.Core.Audio.VoiceBoost.Describe(layout)}" : "");
        if (!ApplyAudioFilters(on, night, layout, what)) return false;
        lock (_gate) _voiceBoost = on;
        return true;
    }

    /// <summary>Sets mpv's af for Voice boost and Night mode; false (logged, af left as it was) when
    /// mpv refuses it.</summary>
    private bool ApplyAudioFilters(bool voice, bool night, string? layout, string what)
    {
        string filter = _options.AudioFilters(voice, night, layout);
        string before = Property("af") ?? "?";
        try
        {
            Do($"{what} (af was '{before}')", () => _mpv.SetProperty("af", filter));
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: {what} could not be applied: {ex.Message}; af stays '{before}'");
            return false;
        }
        lock (_gate) _appliedAf = filter;
        _log.Line($"player: af now '{Property("af") ?? "?"}'" + ((voice || night) && _options.AudioPassthrough ? " (sound passed through to a receiver is not changed by it)" : ""));
        return true;
    }

    /// <summary>
    /// The decoded track's channels changed (a file or track opened): Voice boost rebuilt for
    /// them when on and its filter would differ. Called on the event thread.
    /// </summary>
    private void OnAudioLayout(string? layout)
    {
        // Before the same-layout check: a new film with the same layout as the last still needs surround.
        ConsiderSurround(layout);
        bool voice, night;
        string applied;
        lock (_gate)
        {
            if (string.Equals(_audioLayout, layout, StringComparison.Ordinal)) return;
            _audioLayout = layout;
            voice = _voiceBoost;
            night = _nightMode;
            applied = _appliedAf;
        }
        if (!voice || string.IsNullOrEmpty(layout)) return;
        if (_options.AudioFilters(voice, night, layout) == applied) return;
        ApplyAudioFilters(voice, night, layout, $"voice boost for this track: {Couch.Core.Audio.VoiceBoost.Describe(layout)}");
    }

    /// <summary>Before the channels can change: Voice boost back to its general form (keeps any
    /// layout) when it was built for one.</summary>
    private void ForgetAudioLayout(string why)
    {
        bool voice, night;
        string? had;
        lock (_gate)
        {
            had = _audioLayout;
            _audioLayout = null;
            voice = _voiceBoost;
            night = _nightMode;
        }
        if (!voice || Couch.Core.Audio.VoiceBoost.ShapeFor(had) == Couch.Core.Audio.VoiceBoost.Shape.General) return;
        ApplyAudioFilters(voice, night, null, $"voice boost to its general form ({why}; was built for {had})");
    }

    private string? _pictureLogged;

    /// <summary>Says once per change whether the film is HDR or SDR (its transfer and primaries),
    /// whatever RTX does.</summary>
    private void LogPicture()
    {
        string? gamma = Property("video-params/gamma");
        if (string.IsNullOrEmpty(gamma)) return;
        string primaries = Property("video-params/primaries") ?? "?";
        string kind = gamma is "pq" or "hlg" ? "HDR" : "SDR";
        string line = $"{kind} picture (gamma {gamma}, primaries {primaries}, {Property("video-params/w") ?? "?"} x {Property("video-params/h") ?? "?"})";
        if (line == _pictureLogged) return;
        _pictureLogged = line;
        _log.Line("player: " + line);
    }

    /// <summary>Reads an mpv property as text, for diagnostics and the desk test (hwdec-current,
    /// video-params/gamma...).</summary>
    public string? Property(string name)
    {
        try { return _mpv.GetProperty(name); }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { return null; }
    }

    public void LiftSubtitles(SubtitleLift lift)
    {
        var (margin, where) = lift switch
        {
            SubtitleLift.OverMenu => (Couch.Core.Design.DesignTokens.Subtitles.BottomMarginOverMenu, "above the menu"),
            SubtitleLift.OverBar => (Couch.Core.Design.DesignTokens.Subtitles.BottomMarginOverBar, "above the bar"),
            _ => (Couch.Core.Design.DesignTokens.Subtitles.BottomMargin, "at their margin"),
        };
        // An integer: mpv refuses "154.7".
        string value = ((int)Math.Round(MpvPlayerOptions.ToMpvUnits(margin))).ToString(CultureInfo.InvariantCulture);
        try { Do($"subtitles {where} (sub-margin-y {value}, was {Property("sub-margin-y") ?? "?"})", () => _mpv.SetProperty("sub-margin-y", value)); }
        catch (MpvException ex) { _log.Warn($"player: subtitles could not be moved: {ex.Message}"); }
    }

    /// <summary>Saves the current frame as mpv decoded it (no overlay, no window): the desk test's
    /// pictures, and the still under the quick menu.</summary>
    public bool SaveFrame(string path)
    {
        try
        {
            Do($"frame to {path}", () => _mpv.Command("screenshot-to-file", path, "video"));
            return true;
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: the frame could not be saved to {path}: {ex.Message}");
            return false;
        }
    }


    /// <summary>
    /// mpv's overlay-add with the pixels' address ("&amp;address"): mpv copies them before the
    /// command returns (mpv 0.18.1 and later), so the array is pinned only for the call. The
    /// display size goes in only when it differs from the picture's, so an mpv older than
    /// 0.37 (no dw and dh) still takes a picture drawn pixel for pixel. Not logged per frame
    /// (the overlay sends a few a second); the shell logs when it shows and hides.
    /// </summary>
    public bool ShowOverlay(int id, OverlayImage image)
    {
        if (_disposed) return false;
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(image.Pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
            var args = new List<string>
            {
                "overlay-add", N(id), N(image.X), N(image.Y), "&" + N(pin.AddrOfPinnedObject().ToInt64()), N(image.Offset), "bgra",
                N(image.Width), N(image.Height), N(image.Stride),
            };
            if (image.DisplayWidth != image.Width || image.DisplayHeight != image.Height) { args.Add(N(image.DisplayWidth)); args.Add(N(image.DisplayHeight)); }
            _mpv.Command([.. args]);
            return true;
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: overlay {id} ({image.Width} x {image.Height} at {image.X},{image.Y}) not drawn: {ex.Message}");
            return false;
        }
        finally
        {
            pin.Free();
        }
    }

    public void RemoveOverlay(int id)
    {
        if (_disposed) return;
        try { _mpv.Command("overlay-remove", id.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { _log.Warn($"player: overlay {id} not removed: {ex.Message}"); }
    }

    private void Do(string what, Action action)
    {
        _log.Line($"player: {what} (was {State} at {Clock(Position)})");
        action();
    }

    // ---- events ----

    private void EventLoop()
    {
        while (!_disposed)
        {
            MpvEvent e;
            try { e = _mpv.WaitEvent(-1); }
            catch (ObjectDisposedException) { return; }
            if (e.Id == MpvEventId.Shutdown) return;
            try { Handle(e); }
            catch (Exception ex) { _log.Error(ex, "player: event handler failed for {Event}", e.Id); }
        }
    }

    /// <summary>Applies one mpv event. Called on the event thread (or by tests).</summary>
    internal void Handle(MpvEvent e)
    {
        switch (e.Id)
        {
            case MpvEventId.PropertyChange:
                OnProperty(e.ReplyUserdata, e.PropertyValue);
                break;

            case MpvEventId.FileLoaded:
                lock (_gate) _replaced.Clear(); // one mpv never started gets no end-file of its own
                RefreshTracks();
                RefreshChapters();
                _log.Line($"player: playing {Path} ({(Duration is { } d ? Clock(d) : "length unknown")}, {AudioTracks.Count} audio, {SubtitleTracks.Count} subtitle track(s))");
                _log.Line($"player: frame rate {(FrameRate is { } fps ? fps.ToString("0.###", CultureInfo.InvariantCulture) + " fps" : "unknown")}{(_paused ? "; held paused" : "")}");
                SetState(_paused ? PlayerState.Paused : PlayerState.Playing);
                break;

            case MpvEventId.EndFile:
                OnEndFile(e);
                break;

            case MpvEventId.LogMessage when e.LogText is not null:
                if (e.LogLevel is "fatal" or "error") _log.Warn("mpv: " + e.LogText);
                else _log.Line("mpv: " + e.LogText);
                if (e.LogLevel is "fatal" or "error" && IsSoundDeviceFailure(e.LogText)) FallBackToPcm("mpv: " + e.LogText.Trim());
                break;

            case MpvEventId.PlaybackRestart:
                // Playback has (re)started: the sound output is open by now, or it failed.
                CheckSoundOutput();
                RefreshSoundBadge();
                break;

            case MpvEventId.AudioReconfig:
                RefreshSoundBadge();
                break;

            case MpvEventId.VideoReconfig:
                LogPicture();
                DecideRtx();
                break;
        }
    }

    // ---- sound to a receiver ----

    /// <summary>
    /// An mpv error that means the sound device would not take the sound: the core's
    /// "Could not open/initialize audio device -> no sound." or an audio output driver's own
    /// error ("ao/wasapi: ..."), as a receiver or TV that cannot take a format gives.
    /// </summary>
    internal static bool IsSoundDeviceFailure(string text) =>
        text.Contains("audio device", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("ao/", StringComparison.OrdinalIgnoreCase) || text.StartsWith("ao:", StringComparison.OrdinalIgnoreCase);

    /// <summary>With sound passed through and a sound track chosen, no sound output running once
    /// playback starts means it failed.</summary>
    private void CheckSoundOutput()
    {
        if (!Passthrough) return;
        string? aid = Property("aid");
        if (!int.TryParse(aid, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return;
        if (string.IsNullOrEmpty(Property("current-ao"))) FallBackToPcm($"no sound output is running for sound track {aid} (current-ao is empty)");
    }

    /// <summary>
    /// Passthrough failed: audio-spdif emptied, exclusive mode let go, the sound output reloaded
    /// (ao-reload), so the film plays on decoded to PCM (setting PassthroughFallbackToPcm). Once
    /// per player; the state before and after is logged.
    /// </summary>
    internal void FallBackToPcm(string why)
    {
        lock (_gate)
        {
            if (!_passthrough || _passthroughFellBack) return;
            _passthroughFellBack = true;
            if (_options.PassthroughFallbackToPcm)
            {
                _passthrough = false;
                _soundBadge = null;
            }
        }
        if (!_options.PassthroughFallbackToPcm)
        {
            _log.Warn($"player: sound passthrough failed ({why}); PassthroughFallbackToPcm is off, so it is left as it is");
            return;
        }
        _log.Warn($"player: sound passthrough failed ({why}); falling back to PCM (setting PassthroughFallbackToPcm). Before: {SoundState()}");
        try
        {
            _mpv.SetProperty("audio-spdif", "");
            if (_options.AudioExclusive) _mpv.SetProperty("audio-exclusive", "no");
            _mpv.Command("ao-reload");
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: the fallback to PCM could not be applied: {ex.Message}");
            return;
        }
        _log.Line($"player: sound now decoded by the PC. After: {SoundState()}");
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    private string SoundState() =>
        $"audio-spdif '{Property("audio-spdif") ?? "?"}', audio-exclusive {Property("audio-exclusive") ?? "?"}, ao '{Property("current-ao") ?? ""}', format {Property("audio-out-params/format") ?? "?"}";

    /// <summary>The Info tab's badge: "Dolby Atmos" or "DTS:X" while bitstreaming them (Core
    /// SoundBadge).</summary>
    private void RefreshSoundBadge()
    {
        string? format = Passthrough ? Property("audio-out-params/format") : null;
        string? profile = Passthrough ? Property("current-tracks/audio/codec-profile") : null;
        string? badge = Couch.Core.Audio.SoundBadge.For(format, profile);
        bool bitstream = Couch.Core.Audio.SoundBadge.IsBitstream(format);
        bool changed;
        lock (_gate)
        {
            changed = badge != _soundBadge || bitstream != _bitstream;
            _soundBadge = badge;
            _bitstream = bitstream;
        }
        if (!changed) return;
        _log.Line($"player: sound to the receiver: {format ?? "?"} ({profile ?? "no profile"}); badge {badge ?? "none"}; "
            + (bitstream ? "passed through as it is, so voice boost and night mode cannot change it" : "decoded by the PC"));
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- RTX Video ----

    /// <summary>
    /// Once per file, when mpv knows the picture (video-params): RtxVideo.Decide on the film's
    /// size and transfer, the screen's size (display-width, else osd-width) and HDR state, and
    /// the card; adds "@maru-rtx:d3d11vpp=..." to vf when it applies. Every decision is logged.
    /// </summary>
    private void DecideRtx()
    {
        if (_options.Rtx is not { Any: true } rtx) return;
        // The picture before going away (the next episode opening) says so too, with no size yet:
        // deciding then left every film after the first without it.
        if (Whole(Property("video-params/w")) <= 0 || Whole(Property("video-params/h")) <= 0) return;
        lock (_gate)
        {
            if (_rtxDecided) return;
            _rtxDecided = true;
        }
        int outW = Whole(Property("display-width")), outH = Whole(Property("display-height"));
        if (outW <= 0 || outH <= 0) { outW = Whole(Property("osd-width")); outH = Whole(Property("osd-height")); }
        bool displayHdr;
        try { displayHdr = rtx.DisplayInHdr(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"player: rtx video: the screen's HDR state could not be read ({ex.Message}); taken as off");
            displayHdr = false;
        }
        string? gamma = Property("video-params/gamma");
        var plan = Couch.Core.Video.RtxVideo.Decide(new Couch.Core.Video.RtxVideoInput(rtx.Sharpen, rtx.Hdr, rtx.Gpu,
            Whole(Property("video-params/w")), Whole(Property("video-params/h")), outW, outH,
            Couch.Core.Video.RtxVideo.IsHdrGamma(gamma), displayHdr));
        _log.Line($"player: {plan.Why} (hwdec {Property("hwdec-current") ?? "?"}, gamma {gamma ?? "?"}, screen HDR {(displayHdr ? "on" : "off")})");
        if (plan.Filter is not { } filter) return;
        try
        {
            Do($"rtx video: vf add {filter} (vf was '{Property("vf") ?? ""}')", () => _mpv.Command("vf", "add", filter));
            lock (_gate) _rtxApplied = true;
            _log.Line($"player: rtx video: vf now '{Property("vf") ?? "?"}'");
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            _log.Warn($"player: rtx video: mpv refused {filter}: {ex.Message}; the film plays without it");
        }
    }

    private void RemoveRtx(string why)
    {
        lock (_gate)
        {
            if (!_rtxApplied) return;
            _rtxApplied = false;
        }
        try
        {
            _mpv.Command("vf", "remove", Couch.Core.Video.RtxVideoPlan.Label);
            _log.Line($"player: rtx video: filter removed ({why})");
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException) { _log.Warn($"player: rtx video: the filter could not be removed: {ex.Message}"); }
    }

    private static int Whole(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private bool _waiting;
    private int _fill = -1;
    private DateTime _waitingSinceUtc;

    public event EventHandler<int?>? BufferingChanged;

    /// <summary>The stream stalled or came back (paused-for-cache), or its read-ahead filled
    /// further.</summary>
    internal void OnWaiting(bool waiting, int fill)
    {
        bool was = _waiting;
        if (was == waiting && fill == _fill) return;
        _fill = fill;
        _waiting = waiting;
        if (waiting && !was)
        {
            _waitingSinceUtc = DateTime.UtcNow;
            _log.Line($"player: waiting for the stream at {Clock(Position)} (read-ahead {(fill < 0 ? "unknown" : fill + " %")})");
        }
        else if (!waiting && was)
            _log.Line($"player: the stream caught up after {(DateTime.UtcNow - _waitingSinceUtc).TotalSeconds:0.0} s");
        if (waiting || was) BufferingChanged?.Invoke(this, waiting ? fill : null);
    }

    /// <summary>How often a film's lost frames are looked at (and at most one log line this often).</summary>
    internal static readonly TimeSpan LostFramesEvery = TimeSpan.FromSeconds(10);

    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
    private DateTime _lostLookedUtc;
    private (long Dropped, long Decoder, long Late) _lost;

    // A stutter leaves no other trace: the position keeps time with the sound. mpv's counts start
    // again with each file, so a lower one is a new file's. Nothing is written while none are lost.
    private void NoteLostFrames(TimeSpan at)
    {
        var now = UtcNow();
        if (now - _lostLookedUtc < LostFramesEvery) return;
        double seconds = (now - _lostLookedUtc).TotalSeconds;
        _lostLookedUtc = now;
        var was = _lost;
        _lost = (Count("frame-drop-count"), Count("decoder-frame-drop-count"), Count("vo-delayed-frame-count"));
        if (_lost.Dropped < was.Dropped || _lost.Decoder < was.Decoder || _lost.Late < was.Late) was = default;
        var (dropped, decoder, late) = (_lost.Dropped - was.Dropped, _lost.Decoder - was.Decoder, _lost.Late - was.Late);
        if (dropped + decoder + late == 0) return;
        string span = seconds < 3600 ? $" in the last {seconds:0} s" : "";
        _log.Line($"player: frames lost by {Clock(at)}{span}: {dropped} dropped, {decoder} dropped by the decoder, {late} shown late");
    }

    private long Count(string name) => long.TryParse(Property(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;

    private void OnProperty(ulong id, object? value)
    {
        switch (id)
        {
            case TimePos when value is double s:
            {
                TimeSpan pos = TimeSpan.FromSeconds(Math.Max(0, s));
                TimeSpan? dur;
                lock (_gate)
                {
                    // Until mpv has ended the file a loadfile replaced, its time-pos is that file's:
                    // it would be taken as the new file's place.
                    if (ReplacedStillEnding) return;
                    _position = pos;
                    dur = _duration;
                }
                PositionChanged?.Invoke(this, (pos, dur));
                NoteLostFrames(pos);
                break;
            }
            case DurationId:
                lock (_gate)
                {
                    if (ReplacedStillEnding) return;
                    _duration = value is double d && d > 0 ? TimeSpan.FromSeconds(d) : null;
                }
                break;
            case PauseId when value is bool paused:
                _paused = paused;
                if (State is PlayerState.Playing or PlayerState.Paused) SetState(paused ? PlayerState.Paused : PlayerState.Playing);
                break;
            case TrackListId:
                RefreshTracks();
                break;
            case ChapterListId:
                RefreshChapters();
                break;
            case WaitingId:
                OnWaiting(value is true, _fill);
                break;
            case FillId:
                OnWaiting(_waiting, value is long f ? (int)Math.Clamp(f, 0, 100) : -1);
                break;
            case SpeedId when value is double sp && sp > 0:
                lock (_gate) _speed = sp;
                break;
            case AudioChannelsId:
                OnAudioLayout(value as string);
                break;
        }
    }

    // Under _gate: the next file is loading and the one it replaced has not had its end-file yet.
    private bool ReplacedStillEnding => _state == PlayerState.Loading && _replaced.TryPeek(out var r) && r.Loaded;

    private void OnEndFile(MpvEvent e)
    {
        string? path;
        TimeSpan pos;
        TimeSpan? dur;
        bool replaced;
        lock (_gate)
        {
            // Open() of the next file ends the current one while the new one is already Loading:
            // that end belongs to the file that was replaced, not the new one. It is "stop" as a
            // rule, but a file that had loaded may have reached its own end just then.
            replaced = _state == PlayerState.Loading && _replaced.TryPeek(out var old) && (old.Loaded || e.EndReason == MpvEndFileReason.Stop);
            (path, pos, dur, _) = replaced ? _replaced.Dequeue() : (_path, _position, _duration, true);
        }

        var reason = e.EndReason switch
        {
            MpvEndFileReason.Eof => EndReason.EndOfFile,
            MpvEndFileReason.Error => EndReason.Error,
            _ => EndReason.Stopped,
        };
        string? error = reason == EndReason.Error ? Describe(e.EndError) : null;
        if (reason == EndReason.Error) _log.Warn($"player: {path} could not be played ({error})");
        _log.Line($"player: ended {path}: {reason} at {Clock(pos)}{(dur is { } d ? $" of {Clock(d)}" : "")}");

        if (!replaced) { SetState(PlayerState.Idle); StopSurround("the film ended"); }

        if (path is not null) Ended?.Invoke(this, new PlaybackEnded(path, reason, pos, dur, error));
    }

    private void RefreshTracks()
    {
        var tracks = MpvTrackList.Read(_mpv.GetProperty);
        bool changed;
        lock (_gate)
        {
            changed = !tracks.SequenceEqual(_tracks);
            _tracks = tracks;
        }
        if (changed) TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshChapters()
    {
        var chapters = ReadNamedChapters(_mpv.GetProperty);
        bool changed;
        lock (_gate)
        {
            changed = !chapters.SequenceEqual(_chapters);
            _chapters = chapters;
        }
        if (changed)
        {
            _log.Line($"player: {chapters.Count} chapter(s)");
            TracksChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>chapter-list/count and chapter-list/N/time, as strings (every build answers those),
    /// in order.</summary>
    internal static IReadOnlyList<TimeSpan> ReadChapters(Func<string, string?> get) => ReadNamedChapters(get).Select(c => c.Start).ToList();

    /// <summary>The chapters with chapter-list/N/title (null when the file names none), in order, one
    /// per start.</summary>
    internal static IReadOnlyList<Chapter> ReadNamedChapters(Func<string, string?> get)
    {
        if (!int.TryParse(get("chapter-list/count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0) return [];
        var list = new List<Chapter>(count);
        for (int i = 0; i < count; i++)
            if (double.TryParse(get($"chapter-list/{i}/time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s >= 0)
                list.Add(new Chapter(TimeSpan.FromSeconds(s), get($"chapter-list/{i}/title") is { Length: > 0 } t ? t.Trim() : null));
        return list.GroupBy(c => c.Start).Select(g => g.First()).OrderBy(c => c.Start).ToList();
    }

    /// <summary>
    /// A calm sentence for mpv's end-file error (mpv_error in client.h), with the code for the
    /// log and the logs bundle. The person reads it on the error notice, so it says what it
    /// means for them, never the code alone.
    /// </summary>
    public static string Describe(int mpvError) => mpvError switch
    {
        -13 => "The file could not be opened. It may be damaged, or its drive may not be connected.",
        -16 => "The file has no picture or sound to play.",
        -17 => "The file is in a format the video player cannot read.",
        -14 => "The sound could not be started on this PC's sound device.",
        -15 => "The picture could not be started on this PC's graphics card.",
        -18 => "The file uses something the video player does not support.",
        _ => "The video player stopped while opening it.",
    } + $" (mpv error {mpvError})";

    private void SetState(PlayerState state)

    {
        PlayerState before;
        lock (_gate)
        {
            before = _state;
            _state = state;
        }
        if (before != state) StateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _log.Line($"player: closing mpv (was {State})");
        try { _mpv.Wakeup(); } catch (ObjectDisposedException) { }
        _events?.Join(TimeSpan.FromSeconds(2));
        StopSurround("the player closed");
        _mpv.Dispose();
    }

    private static string Millis(TimeSpan t) => ((int)Math.Round(t.TotalMilliseconds)).ToString("+0;-0;0", CultureInfo.InvariantCulture) + " ms";

    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
}
