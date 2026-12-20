namespace Couch.Media.Playback.Mpv;

/// <summary>The RTX Video settings and what is known of the PC when the player starts.</summary>
public sealed record RtxVideoSetup(bool Sharpen, bool Hdr, Couch.Core.Video.GpuInfo? Gpu, Func<bool> DisplayInHdr)
{
    public bool Any => Sharpen || Hdr;
}

/// <summary>
/// How mpv is set up. Every choice that works around something is a named switch, so it can
/// be turned off and is written to the log.
/// </summary>
public sealed record MpvPlayerOptions
{
    /// <summary>libmpv-2.dll, or the folder holding it. Null = the standard places (see <see cref="LibMpv"/>).</summary>
    public string? LibraryPath { get; init; }

    /// <summary>The native window mpv draws into (mpv's "wid"), given by the Shell. Null = mpv opens its own window.</summary>
    public long? WindowHandle { get; init; }

    /// <summary>
    /// mpv's "vo". gpu-next is the renderer that does HDR passthrough on Windows; "gpu" after
    /// the comma is mpv's own fallback for a graphics card gpu-next cannot start on.
    /// </summary>
    public string VideoOutput { get; init; } = "gpu-next,gpu";

    /// <summary>
    /// mpv's "gpu-api". d3d11 is Windows' default, named so it is in the log: only its swap
    /// chain can carry HDR (and the colour-space hint) to the display.
    /// </summary>
    public string GpuApi { get; init; } = "d3d11";

    /// <summary>mpv's "hwdec". auto-safe uses the graphics card where mpv knows it works.</summary>
    public string HardwareDecoding { get; init; } = "auto-safe";

    /// <summary>
    /// mpv's "target-colorspace-hint": tell Windows the video's colour space so HDR films are
    /// sent to the TV as HDR when Windows HDR is on for it. Maru never switches Windows HDR
    /// itself; on a screen
    /// with HDR off, gpu-next tone-maps HDR to SDR instead. Not verified on the TV yet.
    /// </summary>
    public bool HdrPassthrough { get; init; } = true;

    /// <summary>
    /// Send Dolby and DTS sound to a receiver as it is (mpv's "audio-spdif"), for a receiver that
    /// decodes it. Off: mpv decodes it to PCM, which every TV plays. Off by default: a TV that
    /// cannot take a format plays silence. Set from the sound device in use and the settings
    /// AudioPassthroughDevices and TvAudioPassthrough (<see cref="WithPassthrough"/>).
    /// </summary>
    public bool AudioPassthrough { get; init; }

    /// <summary>
    /// The formats passed through when <see cref="AudioPassthrough"/> is on: mpv 0.42's
    /// audio-spdif names (options.rst: ac3, dts, dts-hd, eac3, truehd; "dts" is the lossy core,
    /// "dts-hd" DTS-HD MA and DTS:X).
    /// </summary>
    public string PassthroughCodecs { get; init; } = "ac3,eac3,dts,dts-hd,truehd";

    /// <summary>
    /// mpv's "audio-exclusive": take the sound device for the film alone. TrueHD and DTS-HD
    /// need it to pass through over WASAPI; it also silences other sounds while it plays.
    /// Only used with <see cref="AudioPassthrough"/>; on when the device's formats include
    /// TrueHD or DTS-HD (setting PassthroughExclusiveForHd).
    /// </summary>
    public bool AudioExclusive { get; init; }

    /// <summary>
    /// The PassthroughFallbackToPcm setting: when passed-through sound cannot start (mpv logs
    /// that the sound device would not open, or no sound output runs once playback starts), the
    /// player empties audio-spdif, lets go of exclusive mode and reloads the sound output, so
    /// the film plays on with the PC decoding. Logged with the state before and after.
    /// </summary>
    public bool PassthroughFallbackToPcm { get; init; } = true;

    /// <summary>Why passthrough is on or off for this film (PassthroughRules), for the log.</summary>
    public string PassthroughWhy { get; init; } = "";

    /// <summary>These options with a passthrough decision applied (codecs, exclusive mode, why).</summary>
    public MpvPlayerOptions WithPassthrough(Couch.Core.Audio.PassthroughPlan plan) => this with
    {
        AudioPassthrough = plan.On,
        PassthroughCodecs = plan.On ? plan.Spdif : PassthroughCodecs,
        AudioExclusive = plan.On && plan.Exclusive,
        PassthroughWhy = plan.Why,
    };

    /// <summary>
    /// RTX Video for this player: the two settings, the
    /// graphics card (read from DXGI, read only) and whether the screen is in HDR. The player
    /// decides per film once it knows the film's size and colour (RtxVideo.Decide) and adds
    /// mpv's d3d11vpp filter only when it applies. Null: never.
    /// </summary>
    public RtxVideoSetup? Rtx { get; init; }

    /// <summary>
    /// Surround from several sound devices (setting SurroundAuto): with a sound track of
    /// more than two channels the player starts the router and plays into its virtual device. Null: off.
    /// </summary>
    public Couch.Core.Audio.Surround.SurroundSetup? Surround { get; init; }

    /// <summary>
    /// The same, read again at each start: the quick menu changes the channels' volumes while a film
    /// plays, and the next episode in this player starts with them. <see cref="Surround"/> when null.
    /// </summary>
    public Func<Couch.Core.Audio.Surround.SurroundSetup?>? SurroundSettings { get; init; }

    internal Couch.Core.Audio.Surround.SurroundSetup? SurroundAsSet() => SurroundSettings is { } read ? read() : Surround;

    /// <summary>What starts the router (Platform.Windows); null: surround is off.</summary>
    public Couch.Core.Audio.Surround.ISurroundSessions? SurroundSessions { get; init; }


    /// <summary>
    /// The NightMode setting: start with <see cref="NightModeFilter"/> on (mpv's "af"). The
    /// player's Audio tab switches it while a film plays.
    /// </summary>
    public bool NightMode { get; init; }

    /// <summary>The SurroundUpmixFilms setting: stereo and mono tracks go through the surround router, upmixed. The player's Audio tab switches it.</summary>
    public bool UpmixStereo { get; init; }

    /// <summary>
    /// Night mode's audio filter, a named setting so it can be changed or emptied.
    /// FFmpeg's acompressor through mpv's lavfi bridge: above about -20 dBFS (threshold 0.1)
    /// sound is turned down 4:1, attack 10 ms and release 250 ms, then everything is lifted
    /// 3 times (about +9.5 dB, "makeup"), so explosions come down and quiet dialogue comes up.
    /// A full-scale peak ends near -5.5 dBFS, so it does not clip. Chosen over dynaudnorm,
    /// which looks ahead seconds and pumps on music, and over loudnorm, which is made for
    /// whole files and adds seconds of delay in real time. The FFmpeg inside the libmpv build
    /// Maru uses (shinchiro's, for Windows) has acompressor.
    /// It does nothing to sound passed through to a receiver (<see cref="AudioPassthrough"/>):
    /// that sound is never decoded here. "@maru-night" names it in mpv's af list.
    /// </summary>
    public string NightModeFilter { get; init; } = DefaultNightModeFilter;

    public const string DefaultNightModeFilter = "@maru-night:lavfi=[acompressor=threshold=0.1:ratio=4:attack=10:release=250:makeup=3]";

    /// <summary>
    /// The VoiceBoost setting: start with Voice boost on (Couch.Core.Audio.VoiceBoost, mpv's af,
    /// before Night mode's filter so the compressor evens out the lifted dialogue). The player's
    /// Audio tab switches it while a film plays.
    /// </summary>
    public bool VoiceBoost { get; init; }

    /// <summary>
    /// mpv's af for Voice boost and Night mode: Voice boost first (built for the track's channel
    /// layout, null while it is not known), then Night mode; empty when both are off.
    /// </summary>
    public string AudioFilters(bool voiceBoost, bool nightMode, string? layout)
    {
        var parts = new List<string>(2);
        if (voiceBoost) parts.Add(Couch.Core.Audio.VoiceBoost.Filter(layout));
        if (nightMode && NightModeFilter.Length > 0) parts.Add(NightModeFilter);
        return string.Join(',', parts);
    }

    /// <summary>Preferred audio languages, mpv's "alang" ("eng,en").</summary>
    public string AudioLanguages { get; init; } = "eng,en";

    /// <summary>Preferred subtitle languages, mpv's "slang". Empty = none chosen unless the file marks one.</summary>
    public string SubtitleLanguages { get; init; } = "";

    /// <summary>
    /// Ignore the user's own mpv.conf and scripts ("config=no"), so the player behaves the same
    /// on every PC. Off: mpv reads its normal config folder.
    /// </summary>
    public bool IgnoreUserMpvConfig { get; init; } = true;

    /// <summary>
    /// Keep mpv's window up and black from the moment mpv starts until it closes ("force-window"
    /// and "background-color"), between files too. Without it mpv only has a window while a
    /// picture plays, and before the first frame and after a stop the video's window was an
    /// empty hole the desk showed through.
    /// </summary>
    public bool KeepVideoWindowBlack { get; init; } = true;

    /// <summary>Lowest mpv message level written to Couch's log.</summary>
    public string LogLevel { get; init; } = "warn";

    /// <summary>
    /// Draw text subtitles in the design system's style (DesignTokens.Subtitles: Inter, primary
    /// text colour, dark outline and shadow, on the safe area). Off: mpv's own look. Styled
    /// subtitles (ASS) keep their own styling either way.
    /// </summary>
    public bool StyleSubtitles { get; init; } = true;

    /// <summary>The SubtitleSize setting: small, medium or large.</summary>
    public string SubtitleSize { get; init; } = "medium";

    /// <summary>A folder holding Inter's font files for mpv (sub-fonts-dir); null = the fonts Windows has.</summary>
    public string? SubtitleFontsDirectory { get; init; }

    /// <summary>
    /// Where mpv keeps the video shaders it has compiled (gpu-shader-cache-dir); null = none. With
    /// config=no mpv has no folder of its own, so it compiled them again at every shell start:
    /// "translating GLSL to SPIR-V (slow!)", 2.2 s of a 5 s first film.
    /// </summary>
    public string? ShaderCacheDirectory { get; init; }

    /// <summary>mpv measures subtitle sizes in pixels of a 720-line window; the design system in pixels of 1080.</summary>
    public static double ToMpvUnits(double designPixels) => Math.Round(designPixels * 720.0 / Couch.Core.Design.DesignTokens.ReferenceHeight, 1);

    /// <summary>The subtitle options, from the design tokens. Outline names are mpv 0.38+; see MpvPlayer for older ones.</summary>
    public IReadOnlyList<(string Name, string Value)> SubtitleOptions()
    {
        if (!StyleSubtitles) return [];
        static string N(double v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var size = Couch.Core.Design.DesignTokens.Subtitles.For(SubtitleSize);
        var list = new List<(string, string)>
        {
            ("sub-font", Couch.Core.Design.DesignTokens.Subtitles.FontFamily),
            ("sub-font-size", N(ToMpvUnits(size.Size))),
            ("sub-color", Couch.Core.Design.DesignTokens.Subtitles.Text.Hex),
            ("sub-outline-color", Couch.Core.Design.DesignTokens.Subtitles.Outline.Hex),
            ("sub-outline-size", N(ToMpvUnits(Couch.Core.Design.DesignTokens.Subtitles.OutlineWidth))),
            ("sub-shadow-color", Couch.Core.Design.DesignTokens.Subtitles.Shadow.Hex),
            ("sub-shadow-offset", N(ToMpvUnits(Couch.Core.Design.DesignTokens.Subtitles.ShadowOffset))),
            ("sub-margin-y", N(ToMpvUnits(Couch.Core.Design.DesignTokens.Subtitles.BottomMargin))),
        };
        if (SubtitleFontsDirectory is { Length: > 0 } dir) list.Add(("sub-fonts-dir", dir));
        return list;
    }

    /// <summary>The name mpv before 0.38 used for an option it has since renamed, or null.</summary>
    public static string? OlderName(string name) => name switch
    {
        "sub-outline-color" => "sub-border-color",
        "sub-outline-size" => "sub-border-size",
        _ => null,
    };

    /// <summary>Any other mpv options, set last (so they can override the above).</summary>
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();

    /// <summary>The environment variable that adds <see cref="Extra"/> options for testing ("volume=10;mute=yes").</summary>
    public const string ExtraVariable = "MARU_MPV_OPTIONS";

    /// <summary>"name=value;name=value" as options; blank or malformed parts are skipped.</summary>
    public static IReadOnlyDictionary<string, string> ParseExtra(string? text)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            d[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return d;
    }

    /// <summary>The subtitle font size mpv gets for a SubtitleSize value (mpv's 720-line units).</summary>
    public static string SubtitleFontSize(string size) =>
        ToMpvUnits(Couch.Core.Design.DesignTokens.Subtitles.For(size).Size).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);


    /// <summary>The options in the order they are given to mpv.</summary>
    public IReadOnlyList<(string Name, string Value)> ToMpvOptions()
    {
        var list = new List<(string, string)>
        {
            // The Shell owns the controller and keyboard; mpv draws video only.
            ("input-default-bindings", "no"),
            ("input-vo-keyboard", "no"),
            ("osc", "no"),
            ("terminal", "no"),
            // Stay open after a file ends so the Shell decides what happens next.
            ("idle", "yes"),
            ("keep-open", "no"),
            ("config", IgnoreUserMpvConfig ? "no" : "yes"),
            // No on-screen messages from mpv (Maru's overlay says everything) and no web fetching.
            ("osd-level", "0"),
            ("ytdl", "no"),
            ("vo", VideoOutput),
            ("gpu-api", GpuApi),
            ("hwdec", HardwareDecoding),
            ("target-colorspace-hint", HdrPassthrough ? "yes" : "no"),
            ("alang", AudioLanguages),
        };
        if (KeepVideoWindowBlack)
        {
            list.Add(("force-window", "yes"));
            list.Add(("background-color", "#000000"));
        }
        if (AudioPassthrough)
        {
            list.Add(("audio-spdif", PassthroughCodecs));
            if (AudioExclusive) list.Add(("audio-exclusive", "yes"));
        }
        if (ShaderCacheDirectory is { Length: > 0 } shaders)
        {
            list.Add(("gpu-shader-cache", "yes"));
            list.Add(("gpu-shader-cache-dir", shaders));
        }
        if (SubtitleLanguages.Length > 0) list.Add(("slang", SubtitleLanguages));
        // The layout is not known before a file opens: Voice boost starts with its general form.
        if (AudioFilters(VoiceBoost, NightMode, layout: null) is { Length: > 0 } af) list.Add(("af", af));
        if (WindowHandle is { } wid) list.Add(("wid", wid.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        list.AddRange(SubtitleOptions());
        foreach (var kv in Extra) list.Add((kv.Key, kv.Value));
        return list;
    }
}
