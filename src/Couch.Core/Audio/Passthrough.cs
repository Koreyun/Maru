namespace Couch.Core.Audio;

/// <summary>
/// A sound format that can go to a receiver as it is (bitstreamed) instead of being decoded to
/// PCM by the PC. Each maps to one of mpv's audio-spdif codec
/// names (mpv 0.42 options.rst: ac3, dts, dts-hd, eac3, truehd).
/// </summary>
public enum PassthroughCodec
{
    /// <summary>Dolby Digital (AC-3).</summary>
    Ac3,
    /// <summary>Dolby Digital Plus (E-AC-3), which also carries Atmos on streaming releases.</summary>
    Eac3,
    /// <summary>Dolby TrueHD, which carries Atmos on Blu-ray releases. Needs HDMI and, on Windows, exclusive mode.</summary>
    TrueHd,
    /// <summary>DTS (its lossy core).</summary>
    Dts,
    /// <summary>DTS-HD Master Audio, which carries DTS:X. Needs HDMI and, on Windows, exclusive mode.</summary>
    DtsHd,
}

public static class PassthroughCodecs
{
    /// <summary>Every codec, in the order the settings page lists them and mpv gets them.</summary>
    public static IReadOnlyList<PassthroughCodec> All { get; } = Enum.GetValues<PassthroughCodec>();

    /// <summary>mpv's audio-spdif name (options.rst, --audio-spdif).</summary>
    public static string MpvName(PassthroughCodec c) => c switch
    {
        PassthroughCodec.Ac3 => "ac3",
        PassthroughCodec.Eac3 => "eac3",
        PassthroughCodec.TrueHd => "truehd",
        PassthroughCodec.Dts => "dts",
        PassthroughCodec.DtsHd => "dts-hd",
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };

    /// <summary>The name a receiver's front panel and the box of a film use.</summary>
    public static string Label(PassthroughCodec c) => c switch
    {
        PassthroughCodec.Ac3 => "Dolby Digital",
        PassthroughCodec.Eac3 => "Dolby Digital Plus and Atmos",
        PassthroughCodec.TrueHd => "Dolby TrueHD and Atmos",
        PassthroughCodec.Dts => "DTS",
        PassthroughCodec.DtsHd => "DTS-HD Master Audio and DTS:X",
        _ => c.ToString(),
    };

    /// <summary>
    /// The lossless formats: too much data for S/PDIF, and on Windows WASAPI only passes them
    /// with the device held in exclusive mode (mpv's audio-exclusive).
    /// </summary>
    public static bool IsLossless(PassthroughCodec c) => c is PassthroughCodec.TrueHd or PassthroughCodec.DtsHd;

    /// <summary>An mpv name back to the codec, or null.</summary>
    public static PassthroughCodec? Parse(string name) => All.Cast<PassthroughCodec?>()
        .FirstOrDefault(c => string.Equals(MpvName(c!.Value), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"ac3,eac3,truehd": mpv's list, in <see cref="All"/>'s order, without repeats.</summary>
    public static string MpvList(IEnumerable<PassthroughCodec> codecs) =>
        string.Join(',', All.Where(codecs.Contains).Select(MpvName));
}

/// <summary>One Windows sound device (its endpoint ID) and the formats sent to it as they are.</summary>
public sealed record PassthroughDevice(string EndpointId, IReadOnlyList<PassthroughCodec> Codecs)
{
    public bool Any => Codecs.Count > 0;

    public bool HasLossless => Codecs.Any(PassthroughCodecs.IsLossless);
}

/// <summary>
/// The setting AudioPassthroughDevices: one entry per sound device, "endpoint-id|ac3,eac3,truehd".
/// Keyed by Windows' endpoint ID (stable across restarts and renames), never by its name. A
/// device with no entry gets nothing passed through: every device starts off.
/// </summary>
public static class PassthroughDevices
{
    public const char Separator = '|';

    /// <summary>The well-formed entries; anything else (a hand edit) is skipped.</summary>
    public static IReadOnlyList<PassthroughDevice> Parse(IEnumerable<string> entries)
    {
        var list = new List<PassthroughDevice>();
        foreach (var e in entries)
            if (ParseEntry(e) is { } d && !list.Any(x => SameId(x.EndpointId, d.EndpointId))) list.Add(d);
        return list;
    }

    /// <summary>One entry, or null when it is not "id|codec,codec" with known codecs.</summary>
    public static PassthroughDevice? ParseEntry(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return null;
        int bar = entry.LastIndexOf(Separator);
        if (bar <= 0) return null;
        string id = entry[..bar].Trim();
        if (id.Length == 0) return null;
        var codecs = new List<PassthroughCodec>();
        foreach (var name in entry[(bar + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (PassthroughCodecs.Parse(name) is not { } c) return null;
            if (!codecs.Contains(c)) codecs.Add(c);
        }
        return new PassthroughDevice(id, PassthroughCodecs.All.Where(codecs.Contains).ToList());
    }

    /// <summary>Why an entry cannot be stored (SettingValidation), or null.</summary>
    public static string? Problem(string entry) =>
        ParseEntry(entry) is null ? $"\"{entry}\" is not a sound device and its formats (id|ac3,eac3,truehd,dts,dts-hd)." : null;

    public static string Entry(PassthroughDevice d) => d.EndpointId + Separator + PassthroughCodecs.MpvList(d.Codecs);

    /// <summary>The formats for this device; none when it has no entry.</summary>
    public static PassthroughDevice For(IEnumerable<string> entries, string endpointId) =>
        Parse(entries).FirstOrDefault(d => SameId(d.EndpointId, endpointId)) ?? new PassthroughDevice(endpointId, []);

    /// <summary>The setting with one device's formats replaced (the entry goes when none is left).</summary>
    public static string[] With(IEnumerable<string> entries, string endpointId, IEnumerable<PassthroughCodec> codecs)
    {
        var kept = Parse(entries).Where(d => !SameId(d.EndpointId, endpointId)).ToList();
        var set = PassthroughCodecs.All.Where(codecs.Contains).ToList();
        if (set.Count > 0) kept.Add(new PassthroughDevice(endpointId, set));
        return kept.Select(Entry).ToArray();
    }

    /// <summary>The setting with one format of one device switched.</summary>
    public static string[] Toggle(IEnumerable<string> entries, string endpointId, PassthroughCodec codec)
    {
        var list = entries.ToArray();
        var now = For(list, endpointId).Codecs;
        return With(list, endpointId, now.Contains(codec) ? now.Where(c => c != codec) : now.Append(codec));
    }

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the player is told for the sound device in use, and why (for the log).</summary>
public sealed record PassthroughPlan(IReadOnlyList<PassthroughCodec> Codecs, bool Exclusive, string Why)
{
    public bool On => Codecs.Count > 0;

    /// <summary>mpv's audio-spdif value; empty = decode everything to PCM.</summary>
    public string Spdif => PassthroughCodecs.MpvList(Codecs);

    public static PassthroughPlan Pcm(string why) => new([], false, why);
}

/// <summary>The sound device Windows plays to now (read only), as the player sees it.</summary>
public sealed record SoundOutput(string Id, string Name);

/// <summary>
/// Which formats go to the sound device in use as they are. Rules, in order:
/// <list type="number">
/// <item>No device known: PCM.</item>
/// <item>The device has formats ticked in "Sound to a receiver": those, with exclusive mode for
/// TrueHD and DTS-HD (WASAPI passes them only so) unless PassthroughExclusiveForHd is off.</item>
/// <item>Otherwise the older all-devices switch (TvAudioPassthrough), except on the TV's own
/// device (its name holds CouchAudioDevice): a TV's speakers play PCM, and a TV that cannot take
/// a format plays silence. The TV-speaker fallback.</item>
/// <item>Otherwise PCM: every device starts off.</item>
/// </list>
/// A device whose formats fail at play time drops back to PCM in the player (PassthroughFallbackToPcm).
/// </summary>
public static class PassthroughRules
{
    /// <summary>The older switch's formats (MpvPlayerOptions' list before per-device settings).</summary>
    public static IReadOnlyList<PassthroughCodec> LegacyCodecs { get; } = PassthroughCodecs.All;

    public static PassthroughPlan Decide(IEnumerable<string> devices, bool everyDevice, SoundOutput? output, string tvDeviceName, bool exclusiveForLossless)
    {
        if (output is null || output.Id.Length == 0) return PassthroughPlan.Pcm("sound passthrough: the sound device in use is not known; the PC decodes (PCM)");
        string who = $"{output.Name} ({output.Id})";
        var device = PassthroughDevices.For(devices, output.Id);
        if (device.Any)
        {
            bool exclusive = device.HasLossless && exclusiveForLossless;
            string ex = device.HasLossless
                ? exclusiveForLossless ? "; exclusive mode for TrueHD and DTS-HD (setting PassthroughExclusiveForHd)" : "; exclusive mode off (PassthroughExclusiveForHd), so TrueHD and DTS-HD may not reach the receiver"
                : "";
            return new(device.Codecs, exclusive, $"sound passthrough: {who} is set to pass {PassthroughCodecs.MpvList(device.Codecs)} through{ex}");
        }
        if (everyDevice)
        {
            if (IsTvSpeakers(output, tvDeviceName))
                return PassthroughPlan.Pcm($"sound passthrough: {who} is the TV's own sound (its name holds '{tvDeviceName}'), so the PC decodes (PCM); TvAudioPassthrough is for a receiver");
            return new(LegacyCodecs, false, $"sound passthrough: {who} gets every format as it is (TvAudioPassthrough, the older all-devices switch)");
        }
        return PassthroughPlan.Pcm($"sound passthrough: nothing ticked for {who} in Sound to a receiver; the PC decodes (PCM)");
    }

    /// <summary>The TV's own sound device: its name holds the CouchAudioDevice part (the TV's name, "HISENSE").</summary>
    public static bool IsTvSpeakers(SoundOutput output, string tvDeviceName) =>
        tvDeviceName.Trim().Length > 0 && output.Name.Contains(tvDeviceName.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The small badge in the player's Info tab while sound goes to a receiver as it is: "Dolby
/// Atmos" or "DTS:X", when the track carries them. Read from mpv: audio-out-params/format is
/// "spdif-truehd", "spdif-eac3", "spdif-dtshd"... while bitstreaming (mpv's audio/format.c), and
/// the track's codec-profile is FFmpeg's profile name ("Dolby TrueHD + Dolby Atmos",
/// "Dolby Digital Plus + Dolby Atmos", "DTS-HD MA + DTS:X"; FFmpeg 6.1 and later).
/// </summary>
public static class SoundBadge
{
    public const string Atmos = "Dolby Atmos";
    public const string DtsX = "DTS:X";

    /// <summary>The sound leaves the PC as it is (an spdif format), not decoded.</summary>
    public static bool IsBitstream(string? outputFormat) =>
        outputFormat is { } f && f.StartsWith("spdif-", StringComparison.OrdinalIgnoreCase);

    /// <summary>The badge, or null: only while bitstreaming, and only for Atmos or DTS:X (a decoded track lost them).</summary>
    public static string? For(string? outputFormat, string? codecProfile)
    {
        if (!IsBitstream(outputFormat) || string.IsNullOrWhiteSpace(codecProfile)) return null;
        if (codecProfile.Contains("Atmos", StringComparison.OrdinalIgnoreCase)) return Atmos;
        if (codecProfile.Contains("DTS:X", StringComparison.OrdinalIgnoreCase) || codecProfile.Contains("DTS-X", StringComparison.OrdinalIgnoreCase)) return DtsX;
        return null;
    }
}

/// <summary>Reads the sound device Windows plays to now, through IAudio's reads only (never SetDefault).</summary>
public static class SoundOutputs
{
    /// <summary>The default playback device with its name, or null when there is none or it cannot be read.</summary>
    public static SoundOutput? Current(Couch.Core.Session.IAudio audio)
    {
        string? id = audio.DefaultPlaybackId();
        if (string.IsNullOrEmpty(id)) return null;
        var device = audio.PlaybackDevices().FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        return new SoundOutput(id, device?.Name ?? "");
    }
}
