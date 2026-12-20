using System.Globalization;
using Couch.Core.Settings;

namespace Couch.Core.Audio.Surround;

/// <summary>
/// The speakers and timing for surround from several sound devices, as the
/// settings give them. Device names are matched by part of their Windows name; Left or Right may
/// be empty (that surround then plays from the front).
/// </summary>
public sealed record SurroundSetup(
    string Front, string Left, string Right, string Virtual,
    int FrontDelayMs, int LeftDelayMs, int RightDelayMs,
    bool DolbyDigital, string Ffmpeg, int LipSyncMs, bool SteadyDolbyDigital = true,
    int FrontLevelDb = 0, int LeftLevelDb = 0, int RightLevelDb = 0, IReadOnlyList<int>? ChannelLevelsDb = null,
    bool OnePair = false, bool SwapPair = false, bool AiSplit = false)
{
    /// <summary>Each channel's volume in dB by <see cref="SurroundBus"/> (setting SurroundChannelLevels); six entries.</summary>
    public IReadOnlyList<int> Channels => ChannelLevelsDb is { Count: 6 } c ? c : [0, 0, 0, 0, 0, 0];

    /// <summary>The mix with each speaker's volume (setting SurroundLevels).</summary>
    public SurroundMix Mix => new()
    {
        Front = new OutputTrim(FrontLevelDb), Left = new OutputTrim(LeftLevelDb), Right = new OutputTrim(RightLevelDb),
        ChannelDb = Channels.Select(v => (double)v).ToArray(),
        LeftOnly = OnePair ? (SwapPair ? 1 : 0) : null,
        RightOnly = OnePair ? (SwapPair ? 0 : 1) : null,
    };

    public int DelayOf(SurroundOutput o) => o switch { SurroundOutput.Left => LeftDelayMs, SurroundOutput.Right => RightDelayMs, _ => FrontDelayMs };
    public int LevelOf(SurroundOutput o) => o switch { SurroundOutput.Left => LeftLevelDb, SurroundOutput.Right => RightLevelDb, _ => FrontLevelDb };
    public string DeviceOf(SurroundOutput o) => o switch { SurroundOutput.Left => Left, SurroundOutput.Right => Right, _ => Front };

    public string Describe() =>
        $"front {Front} (+{FrontDelayMs} ms{(DolbyDigital ? ", Dolby Digital" : "")}), " +
        $"left {(Left.Length > 0 ? $"{Left} (+{LeftDelayMs} ms)" : "from the front")}, " +
        $"right {(Right.Length > 0 ? $"{Right} (+{RightDelayMs} ms)" : "from the front")}, through {Virtual}; picture held {LipSyncMs} ms" +
        (OnePair ? $"; one pair plays both surrounds{(SwapPair ? ", swapped" : "")}" : "") +
        (FrontLevelDb != 0 || LeftLevelDb != 0 || RightLevelDb != 0 ? $"; volumes {FrontLevelDb},{LeftLevelDb},{RightLevelDb} dB" : "");
}

/// <summary>Surround speakers the TV remote's volume can move: a film's, or Speaker sync's.</summary>
public interface ISurroundFollow
{
    /// <summary>The TV remote's volume on the surround speakers (dB from where they were matched; muted with the TV).</summary>
    void SetFollow(double db, bool muted) { }
}

/// <summary>A running surround router; disposing it stops it and lets every device go.</summary>
public interface ISurroundSession : ISurroundFollow, IDisposable
{
    /// <summary>The Windows endpoint ID of the virtual device the player sends its sound to.</summary>
    string VirtualDeviceId { get; }

    /// <summary>One channel's volume while it plays (the quick menu's sliders).</summary>
    void SetChannelLevel(SurroundBus channel, int db) { }

    /// <summary>How much later than it came in the router plays, on top of its usual delay (the voice split's, <see cref="VoiceUpmix.Latency"/>).</summary>
    TimeSpan AddedDelay => TimeSpan.Zero;
}

/// <summary>
/// The surround playing now in Maru's player, if any, so the quick menu can show a volume for each
/// channel in place of Volume up and down (one player plays at a time; it sets and clears this).
/// </summary>
public static class SurroundNow
{
    private static ISurroundSession? _playing;

    public static ISurroundSession? Playing => Volatile.Read(ref _playing);

    /// <summary>
    /// Raised (on the starting thread, before the router opens anything) so whatever else plays on
    /// the TV's device lets go of it: an exclusive open fails while any other stream is open there.
    /// </summary>
    public static event Action? Claiming;

    /// <summary>Raised when surround stopped or could not start: the others may use the device again.</summary>
    public static event Action? Released;

    public static void Claim() => Claiming?.Invoke();

    public static void Release() => Released?.Invoke();

    /// <summary>Raised when surround or Speaker sync starts playing (its speakers) and when it stops (null).</summary>
    public static event Action<ISurroundFollow?>? PlayingChanged;

    /// <summary>Speaker sync plays (null: it stopped), so the speakers follow the remote there as they do over a film.</summary>
    public static void LiningUp(ISurroundSync? sync) => PlayingChanged?.Invoke(sync);

    public static void Started(ISurroundSession session)
    {
        Volatile.Write(ref _playing, session);
        PlayingChanged?.Invoke(session);
    }

    /// <summary>Clears it only if it is still this session (a newer one may have started).</summary>
    public static void Stopped(ISurroundSession session)
    {
        if (Interlocked.CompareExchange(ref _playing, null, session) == session) PlayingChanged?.Invoke(null);
    }
}

/// <summary>
/// The Speaker sync page's sound: a voice or a metronome looping on every speaker through the router, each
/// speaker's delay, volume and on/off changed as it plays.
/// </summary>
public interface ISurroundSync : ISurroundFollow, IDisposable
{
    /// <summary>Whether the speaker's device was found (the left or right otherwise plays from the front).</summary>
    bool Has(SurroundOutput speaker);
    void SetDelay(SurroundOutput speaker, int ms);
    void SetLevel(SurroundOutput speaker, int db);
    void SetMuted(SurroundOutput speaker, bool muted);

    /// <summary>The voice or the metronome from now on, without a restart; false when it can't play here (what played goes on).</summary>
    bool SetSound(SurroundSyncSound sound);
}

/// <summary>Starts the router (Platform.Windows: the WASAPI router; tests: a fake).</summary>
public interface ISurroundSessions
{
    /// <summary>The session, or null with the reason when it could not start (a device missing, no ffmpeg, ...).</summary>
    ISurroundSession? Start(SurroundSetup setup, out string why);

    /// <summary>The router for stereo music sent to the virtual device, spread over every speaker (<see cref="StereoUpmix"/>); null with the reason as in <see cref="Start"/>.</summary>
    ISurroundSession? StartMusic(SurroundSetup setup, out string why)
    {
        why = "spreading music is not available here";
        return null;
    }

    /// <summary>
    /// As <see cref="StartMusic(SurroundSetup, out string)"/>, the voices pulled out to the centre
    /// while <paramref name="split"/> says so (<see cref="VoiceUpmix"/>; setting SurroundAiSplit).
    /// </summary>
    ISurroundSession? StartMusic(SurroundSetup setup, Func<bool> split, out string why) => StartMusic(setup, out why);

    /// <summary>The virtual device's Windows endpoint ID, so the player can move to it before the router starts; null if not found.</summary>
    string? FindVirtualDevice(SurroundSetup setup) => null;

    /// <summary>The voice or metronome for the Speaker sync page, or null with the reason.</summary>
    ISurroundSync? StartSync(SurroundSetup setup, SurroundSyncSound sound, out string why)
    {
        why = "speaker sync is not available here";
        return null;
    }
}

/// <summary>
/// When Maru's player starts surround by itself: the SurroundAuto setting on, a front named, and
/// a sound track of more than two channels, decoded by the PC (sound passed through to a receiver
/// is left alone). Stereo and mono play as before.
/// </summary>
public static class SurroundAuto
{
    /// <summary>The setup from the settings, or null when SurroundAuto is off or no front is named.</summary>
    public static SurroundSetup? From(CouchSettings s) => s.SurroundAuto ? Setup(s) : null;

    /// <summary>The setup for spreading music, or null when surround or SurroundMusic is off.</summary>
    public static SurroundSetup? ForMusic(CouchSettings s) => s.SurroundMusic ? From(s) : null;

    /// <summary>The setup for the YouTube tile's sound, or null when surround or SurroundAiSplit is off (it plays from the TV then, as before).</summary>
    public static SurroundSetup? ForYouTube(CouchSettings s) => s.SurroundAiSplit ? From(s) : null;

    /// <summary>SurroundUpmixStyle's choices: the receiver-style upmix (Core SpectralUpmix), or the AI voice split (Core VoiceUpmix).</summary>
    public const string UpmixReceiver = "receiver", UpmixAi = "ai";

    /// <summary>The quietest and loudest a speaker can be set (setting SurroundLevels).</summary>
    public const int MinLevelDb = -20, MaxLevelDb = 10;

    /// <summary>The setup whether or not SurroundAuto is on (the Speaker sync page), or null when no front is named.</summary>
    public static SurroundSetup? Setup(CouchSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.SurroundFront)) return null;
        var d = ParseDelays(s.SurroundDelays);
        var l = ParseLevels(s.SurroundLevels);
        return new SurroundSetup(s.SurroundFront.Trim(), s.SurroundLeft.Trim(), s.SurroundRight.Trim(),
            string.IsNullOrWhiteSpace(s.SurroundVirtualDevice) ? "CABLE Input" : s.SurroundVirtualDevice.Trim(),
            d[0], d[1], d[2], s.SurroundDolbyDigital, s.SurroundFfmpeg.Trim(), Math.Clamp(s.SurroundLipSyncMs, 0, 2000),
            s.SurroundSteadyDolbyDigital, l[0], l[1], l[2], ParseChannelLevels(s.SurroundChannelLevels),
            SwapPair: s.SurroundSwapPair,
            AiSplit: string.Equals(s.SurroundUpmixStyle?.Trim(), UpmixAi, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The six channels' names for people, by <see cref="SurroundBus"/>.</summary>
    public static string ChannelName(SurroundBus b) => b switch
    {
        SurroundBus.FrontLeft => "Front left",
        SurroundBus.FrontRight => "Front right",
        SurroundBus.Centre => "Centre",
        SurroundBus.Lfe => "Subwoofer",
        SurroundBus.SurroundLeft => "Left surround",
        _ => "Right surround",
    };

    /// <summary>"fl,fr,c,lfe,sl,sr" in dB, each <see cref="MinLevelDb"/> to <see cref="MaxLevelDb"/>; missing or bad parts are 0.</summary>
    public static int[] ParseChannelLevels(string? text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        var d = new int[6];
        for (int i = 0; i < 6 && i < parts.Length; i++)
            if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) d[i] = Math.Clamp(v, MinLevelDb, MaxLevelDb);
        return d;
    }

    /// <summary>"front,left,right" in dB, each <see cref="MinLevelDb"/> to <see cref="MaxLevelDb"/>; missing or bad parts are 0.</summary>
    public static int[] ParseLevels(string? text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        var d = new int[3];
        for (int i = 0; i < 3 && i < parts.Length; i++)
            if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) d[i] = Math.Clamp(v, MinLevelDb, MaxLevelDb);
        return d;
    }

    /// <summary>Three numbers back into the settings' text ("0,-3,2").</summary>
    public static string Join(IReadOnlyList<int> values) => string.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Null to start surround for this sound track, else why not (for the log).</summary>
    /// <param name="upmixStereo">Stereo and mono go through the router too, upmixed (setting SurroundUpmixFilms).</param>
    public static string? Decide(SurroundSetup? setup, int channels, bool passedThrough, bool upmixStereo = false)
    {
        if (setup is null) return "surround is off (SurroundAuto) or has no front speaker";
        if (passedThrough) return "the sound goes to a receiver as it is";
        if (channels <= 0) return "the sound track's channels are not known";
        if (channels <= 2 && !upmixStereo) return $"the sound track has {channels} channel(s) and Upmix stereo films is off";
        return null;
    }

    /// <summary>A track this many channels long goes through the router upmixed, not as mixed.</summary>
    public static bool Upmixed(int channels) => channels is 1 or 2;

    /// <summary>"front,left,right" in ms, each 0 to <see cref="OutputTiming.MaxDelayMs"/>; missing or bad parts are 0.</summary>
    public static int[] ParseDelays(string? text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        var d = new int[3];
        for (int i = 0; i < 3 && i < parts.Length; i++)
            if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) d[i] = Math.Clamp(v, 0, OutputTiming.MaxDelayMs);
        return d;
    }

    /// <summary>
    /// The channel count of an mpv channel layout ("5.1(side)", "7.1", "stereo", "mono", "quad",
    /// "unknown6"); 0 when it cannot be told.
    /// </summary>
    public static int ChannelsOf(string? layout)
    {
        if (string.IsNullOrWhiteSpace(layout)) return 0;
        string l = layout.Trim().ToLowerInvariant();
        int paren = l.IndexOf('(');
        if (paren > 0) l = l[..paren];
        switch (l)
        {
            case "mono": return 1;
            case "stereo": case "downmix": return 2;
            case "2.1": return 3;
            case "quad": return 4;
            case "hexagonal": return 6;
            case "octagonal": return 8;
        }
        if (l.StartsWith("unknown", StringComparison.Ordinal) && int.TryParse(l["unknown".Length..], out int u)) return u;
        var dot = l.Split('.');
        if (dot.Length == 2 && int.TryParse(dot[0], out int main) && int.TryParse(dot[1], out int lfe)) return main + lfe;
        // A list of speakers ("fl-fr-fc-lfe-sl-sr").
        if (l.Contains('-')) return l.Split('-').Length;
        return 0;
    }
}
