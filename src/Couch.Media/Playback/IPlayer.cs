namespace Couch.Media.Playback;

public enum PlayerState
{
    Idle,
    Loading,
    Playing,
    Paused,
}

public enum TrackKind
{
    Video,
    Audio,
    Subtitle,
}

/// <summary>An audio, subtitle or video stream of the open file.</summary>
public sealed record MediaTrack(
    int Id, TrackKind Kind, string? Title, string? Language, string? Codec,
    bool IsDefault, bool IsForced, bool IsExternal, bool IsSelected, int? Channels)
{
    /// <summary>
    /// What the Shell shows in the track menu, in words people use: "English · Dolby Digital 5.1 ·
    /// Commentary" for sound; "English · SDH", "French (forced)", "German (from a file)" for
    /// subtitles (a subtitle's format, SubRip or ASS, means nothing on the couch, so it is left out).
    /// How a track is kept (forced, a file beside the film) is a note in brackets, not a name.
    /// </summary>
    public string Label
    {
        get
        {
            var parts = new List<string>();
            parts.Add(Language is { Length: > 0 } l ? LanguageName(l) : $"Track {Id}");
            var tech = new List<string>();
            if (Kind != TrackKind.Subtitle && Codec is { Length: > 0 } c) tech.Add(CodecName(c));
            if (Channels is { } ch) tech.Add(ch switch { 1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", _ => $"{ch} channels" });
            if (tech.Count > 0) parts.Add(string.Join(' ', tech));
            if (TitleBeyond(parts[0]) is { } t) parts.Add(t);
            var notes = new List<string>();
            if (IsForced) notes.Add("forced");
            if (IsExternal) notes.Add("from a file");
            string label = string.Join(" · ", parts);
            return notes.Count == 0 ? label : $"{label} ({string.Join(", ", notes)})";
        }
    }

    /// <summary>
    /// What the track's title adds to its language, or null. Files often repeat the language in
    /// the title ("English (SDH)", "Italian (Forced)"): that part goes, and "forced" goes when the
    /// flag already says so, so "English · English (SDH)" reads "English · SDH" and
    /// "Italian · Italian (Forced) (forced)" reads "Italian (forced)".
    /// </summary>
    private string? TitleBeyond(string language)
    {
        if (Title is not { Length: > 0 } t) return null;
        if (t.StartsWith(language, StringComparison.OrdinalIgnoreCase)) t = t[language.Length..];
        t = t.Trim(' ', '-', '·', ':', ',', '(', ')', '[', ']');
        if (t.Length == 0) return null;
        if (IsForced && string.Equals(t, "forced", StringComparison.OrdinalIgnoreCase)) return null;
        return t;
    }

    /// <summary>mpv's codec names as a home cinema calls them ("eac3" -> "Dolby Digital Plus"); others in capitals.</summary>

    internal static string CodecName(string codec) => codec.ToLowerInvariant() switch
    {
        "ac3" => "Dolby Digital",
        "eac3" => "Dolby Digital Plus",
        "truehd" => "Dolby TrueHD",
        "dts" => "DTS",
        "dts-hd" or "dtshd" => "DTS-HD",
        "aac" => "AAC",
        "flac" => "FLAC",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "mp3" => "MP3",
        "pcm_s16le" or "pcm_s24le" or "pcm_s32le" or "pcm" => "PCM",
        _ => codec.ToUpperInvariant(),
    };

    // ISO 639-2 has a second ("bibliographic") code for some languages; files use both.
    private static readonly Dictionary<string, string> Bibliographic = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ger"] = "deu", ["fre"] = "fra", ["dut"] = "nld", ["chi"] = "zho", ["cze"] = "ces", ["gre"] = "ell",
        ["per"] = "fas", ["rum"] = "ron", ["slo"] = "slk", ["ice"] = "isl", ["arm"] = "hye", ["alb"] = "sqi",
        ["baq"] = "eus", ["geo"] = "kat", ["mac"] = "mkd", ["may"] = "msa", ["bur"] = "mya", ["wel"] = "cym",
    };

    /// <summary>"eng" or "en" -> "English". A code the system does not know stays as it is.</summary>
    internal static string LanguageName(string code)
    {
        string c = Bibliographic.GetValueOrDefault(code, code);
        try
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(c);
            // ICU invents names for any well-formed code ("xx-nope" -> "xx (Nope)"), so only
            // trust a culture whose own language code is the one asked for.
            bool known = string.Equals(culture.ThreeLetterISOLanguageName, c, StringComparison.OrdinalIgnoreCase)
                      || string.Equals(culture.TwoLetterISOLanguageName, c, StringComparison.OrdinalIgnoreCase);
            return known ? culture.EnglishName : code;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return code;
        }
    }
}

public enum EndReason
{
    /// <summary>Played to the end of the file.</summary>
    EndOfFile,
    /// <summary>Stopped by Stop(), or replaced by Open() of another file.</summary>
    Stopped,
    /// <summary>The file could not be played.</summary>
    Error,
}

/// <summary>A chapter of the open file: where it starts and its name in the file (null when it has none).</summary>
public sealed record Chapter(TimeSpan Start, string? Title);

public sealed record PlaybackEnded(string Path, EndReason Reason, TimeSpan Position, TimeSpan? Duration, string? Error);

/// <summary>What subtitles make room for at the foot of the picture.</summary>
public enum SubtitleLift { None, OverBar, OverMenu }

/// <summary>
/// A video player the Shell can host. Events arrive on the player's own thread; the Shell
/// moves them to its UI thread. The Shell decides resume points with <see cref="PlaybackRules"/>
/// from <see cref="Ended"/>.
/// </summary>
public interface IPlayer : IDisposable
{
    PlayerState State { get; }

    /// <summary>The file that is open, or null.</summary>
    string? Path { get; }

    TimeSpan Position { get; }

    TimeSpan? Duration { get; }

    IReadOnlyList<MediaTrack> AudioTracks { get; }

    IReadOnlyList<MediaTrack> SubtitleTracks { get; }

    /// <summary>Where the open file's chapters start, in order; empty when it has none. Changes raise <see cref="TracksChanged"/>.</summary>
    IReadOnlyList<TimeSpan> Chapters { get; }

    /// <summary>The chapters with their names, in order (for Skip intro). Changes raise <see cref="TracksChanged"/>.</summary>
    IReadOnlyList<Chapter> NamedChapters => Chapters.Select(c => new Chapter(c, null)).ToList();

    /// <summary>Playback speed, 1 = normal.</summary>
    double Speed { get; }

    /// <summary>How late the sound plays against the picture (mpv's audio-delay); negative = earlier. Zero when opened.</summary>
    TimeSpan AudioDelay { get; }

    /// <summary>How late subtitles show (mpv's sub-delay); negative = earlier.</summary>
    TimeSpan SubtitleDelay { get; }

    /// <summary>Night mode: loud moments quieter and quiet dialogue louder (mpv's af, <see cref="Mpv.MpvPlayerOptions.NightModeFilter"/>).</summary>
    bool NightMode { get; }

    /// <summary>Voice boost: dialogue louder against music and effects (mpv's af, Couch.Core.Audio.VoiceBoost).</summary>
    bool VoiceBoost { get; }

    /// <summary>Stereo tracks on every speaker through the surround router's upmix (setting SurroundUpmixFilms).</summary>
    bool UpmixStereo => false;

    /// <summary>Surround speakers are set up, so the Audio tab offers <see cref="UpmixStereo"/>.</summary>
    bool CanUpmixStereo => false;

    /// <summary>The track playing now has more than two channels: it plays on every speaker as mixed, whatever <see cref="UpmixStereo"/> says.</summary>
    bool TrackIsSurround => false;

    /// <summary>
    /// The sound goes to a receiver as it is (bitstreamed Dolby or DTS), so Voice boost and Night
    /// mode cannot change it. Changes raise <see cref="TracksChanged"/>.
    /// </summary>
    bool SoundPassedThrough => false;

    event EventHandler<PlayerState>? StateChanged;

    /// <summary>About every frame while playing; position then duration (null while unknown).</summary>
    event EventHandler<(TimeSpan Position, TimeSpan? Duration)>? PositionChanged;

    event EventHandler? TracksChanged;

    /// <summary>
    /// The player is waiting for the file to arrive (a stream from a server, Plex): playback stopped
    /// until enough is read. Null when not waiting; otherwise how full the read-ahead is, 0 to 100
    /// (null percent while unknown is told as -1).
    /// </summary>
    event EventHandler<int?>? BufferingChanged { add { } remove { } }

    event EventHandler<PlaybackEnded>? Ended;

    /// <summary>Opens and plays a file, from <paramref name="startAt"/> when given (a resume point).</summary>
    void Open(string path, TimeSpan? startAt = null);

    /// <summary>
    /// Opens a file and, with <paramref name="paused"/>, holds it paused on its first picture
    /// until <see cref="Play"/> (the TV's refresh rate is matched first, P8).
    /// </summary>
    void Open(string path, TimeSpan? startAt, bool paused)
    {
        Open(path, startAt);
        if (paused) Pause();
    }

    /// <summary>
    /// The open file's frame rate (mpv's container-fps, else estimated-vf-fps), or null while
    /// it is not known. Read once the file has loaded.
    /// </summary>
    double? FrameRate => null;

    void Play();

    void Pause();

    void TogglePause();

    /// <param name="exact">False: the nearest keyframe (fast; for a scrub still under way). True: the exact frame.</param>
    void Seek(TimeSpan position, bool exact = true);

    void SeekBy(TimeSpan offset);

    void SelectAudio(int trackId);

    /// <summary>Null switches subtitles off.</summary>
    void SelectSubtitle(int? trackId);

    /// <summary>0.5 to 2; the pitch is kept.</summary>
    void SetSpeed(double speed);

    /// <summary>The SubtitleSize setting's value (small, medium, large), applied to the file playing.</summary>
    void SetSubtitleSize(string size);

    /// <summary>Sound later (positive) or earlier (negative) than the picture, at once. Kept for the next file until changed.</summary>
    void SetAudioDelay(TimeSpan delay);

    /// <summary>Subtitles later (positive) or earlier (negative), at once. Kept for the next file until changed.</summary>
    void SetSubtitleDelay(TimeSpan delay);

    /// <summary>Night mode on or off, at once. False when the player could not switch it (logged).</summary>
    bool SetNightMode(bool on);

    /// <summary>Voice boost on or off, at once. False when the player could not switch it (logged).</summary>
    bool SetVoiceBoost(bool on);

    /// <summary>Upmix stereo on or off, at once (the router starts or stops for a stereo track). False when it cannot.</summary>
    bool SetUpmixStereo(bool on) => false;

    void Stop();

    /// <summary>
    /// Adds a subtitle file to the file playing (mpv's sub-add; a subtitle found online, P6),
    /// shown at once when <paramref name="select"/>. False when it could not be added (logged).
    /// </summary>
    bool AddSubtitle(string path, string? language, bool select) => false;

    /// <summary>
    /// Draws <paramref name="image"/> over the video as overlay <paramref name="id"/> (mpv's
    /// overlay-add; 0 to 63), replacing what that id showed. The player composites it into its
    /// own frames, so it shows over full-screen video and HDR, where a window over the video
    /// may not. The pixels are copied before this returns.
    /// False when the player cannot draw overlays (logged once by the caller).
    /// </summary>
    bool ShowOverlay(int id, OverlayImage image) => false;

    /// <summary>Takes overlay <paramref name="id"/> away (mpv's overlay-remove); nothing happens if it is not shown.</summary>
    void RemoveOverlay(int id) { }

    /// <summary>
    /// Writes the frame on screen as the decoder made it (no overlay, no subtitles) to an image
    /// file (its extension says which kind), for the page to show while another window is over the
    /// film. False when it could not (logged).
    /// </summary>
    bool SaveFrame(string path) => false;

    /// <summary>
    /// "Dolby Atmos" or "DTS:X" while that sound goes to a receiver as it is (bitstreamed), for a
    /// small badge in the Info tab; null otherwise. Changes raise <see cref="TracksChanged"/>.
    /// </summary>
    string? SoundBadge => null;

    /// <summary>Subtitles stand above the player's bar, or above its menu, while that shows; at their own margin otherwise (mpv's sub-margin-y).</summary>
    void LiftSubtitles(SubtitleLift lift) { }

    /// <summary>
    /// Headers sent with every request for a file opened from a web address (mpv's
    /// http-header-fields), such as a Plex server's token: kept out of the address, so the
    /// address can be logged. Each is "Name: value"; empty sends none. The values are never logged.
    /// </summary>
    void SetRequestHeaders(IReadOnlyList<string> headers) { }
}
