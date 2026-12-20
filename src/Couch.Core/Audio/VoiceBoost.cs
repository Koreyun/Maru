using System.Globalization;

namespace Couch.Core.Audio;

/// <summary>
/// Voice boost: dialogue louder against music and effects, built for the sound track's channel
/// layout (mpv's audio-params/channels) as an FFmpeg filter graph for mpv's af. Not ported from
/// the prototype or Kodi (Kodi only has a centre mix level for downmixing); a parity addition.
/// <list type="bullet">
/// <item>A track with a centre channel (5.1, 7.1...), where films put dialogue: the centre is lifted
/// about +3 dB and every other channel lowered about -3 dB, so voices stand about 6 dB clearer.
/// The layout is kept (pan writes the same channels out), so the sound device is never reopened.</item>
/// <item>Stereo: what is in both speakers alike (where dialogue sits) is kept and what differs
/// between them (the width of music and effects) is halved (extrastereo).</item>
/// <item>Every layout: a gentle presence lift around 1 to 4 kHz, where speech is understood, and a
/// limiter so nothing clips.</item>
/// </list>
/// A layout this does not know (or not known yet, as a file opens) gets only the presence lift
/// and the limiter, which keep any layout as it is. Sound passed through to a receiver is never
/// decoded on the PC, so no filter reaches it.
/// </summary>
public static class VoiceBoost
{
    /// <summary>"@maru-voice" names it in mpv's af list, beside Night mode's "@maru-night".</summary>
    public const string Label = "maru-voice";

    /// <summary>The centre channel's gain (about +3 dB).</summary>
    public const double CentreGain = 1.41;

    /// <summary>Every other channel's gain when there is a centre (about -3 dB).</summary>
    public const double OthersGain = 0.71;

    /// <summary>extrastereo's m for stereo: 0.5 halves the difference between the speakers.</summary>
    public const double StereoWidth = 0.5;

    /// <summary>The presence lift: an octave-wide band either side of 2 kHz, +3 dB.</summary>
    public const string Presence = "equalizer=f=2000:t=o:w=2:g=3";

    /// <summary>A limiter just under full scale, without alimiter's own loudness lift (level=0).</summary>
    public const string Limiter = "alimiter=limit=0.95:level=0";

    /// <summary>FFmpeg's standard layouts that have a centre, by name, with their channels in order (ffmpeg -layouts).</summary>
    private static readonly Dictionary<string, string[]> CentreLayouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["3.0"] = ["FL", "FR", "FC"],
        ["4.0"] = ["FL", "FR", "FC", "BC"],
        ["3.1"] = ["FL", "FR", "FC", "LFE"],
        ["5.0"] = ["FL", "FR", "FC", "BL", "BR"],
        ["5.0(side)"] = ["FL", "FR", "FC", "SL", "SR"],
        ["4.1"] = ["FL", "FR", "FC", "LFE", "BC"],
        ["5.1"] = ["FL", "FR", "FC", "LFE", "BL", "BR"],
        ["5.1(side)"] = ["FL", "FR", "FC", "LFE", "SL", "SR"],
        ["6.0"] = ["FL", "FR", "FC", "BC", "SL", "SR"],
        ["hexagonal"] = ["FL", "FR", "FC", "BL", "BR", "BC"],
        ["6.1"] = ["FL", "FR", "FC", "LFE", "BC", "SL", "SR"],
        ["6.1(back)"] = ["FL", "FR", "FC", "LFE", "BL", "BR", "BC"],
        ["7.0"] = ["FL", "FR", "FC", "BL", "BR", "SL", "SR"],
        ["7.0(front)"] = ["FL", "FR", "FC", "FLC", "FRC", "SL", "SR"],
        ["7.1"] = ["FL", "FR", "FC", "LFE", "BL", "BR", "SL", "SR"],
        ["7.1(wide)"] = ["FL", "FR", "FC", "LFE", "BL", "BR", "FLC", "FRC"],
        ["7.1(wide-side)"] = ["FL", "FR", "FC", "LFE", "FLC", "FRC", "SL", "SR"],
        ["7.1(top)"] = ["FL", "FR", "FC", "LFE", "BL", "BR", "TFL", "TFR"],
        ["octagonal"] = ["FL", "FR", "FC", "BL", "BR", "BC", "SL", "SR"],
    };

    /// <summary>What the boost does for a layout, for the log.</summary>
    public enum Shape { General, Centre, Stereo }

    /// <summary>
    /// The channels of a layout as mpv names it: a standard name ("5.1(side)") or mpv's own list
    /// ("fl-fr-fc-lfe-sl-sr"). Null when not known.
    /// </summary>
    public static IReadOnlyList<string>? Channels(string? layout)
    {
        if (string.IsNullOrWhiteSpace(layout)) return null;
        string name = layout.Trim();
        if (CentreLayouts.TryGetValue(name, out var known)) return known;
        if (name.Equals("stereo", StringComparison.OrdinalIgnoreCase)) return ["FL", "FR"];
        if (name.Equals("mono", StringComparison.OrdinalIgnoreCase)) return ["FC"];
        if (!name.Contains('-')) return null;
        var parts = name.Split('-', StringSplitOptions.RemoveEmptyEntries);
        // "na" is a channel mpv cannot name: pan could not write it back, so the layout is not used.
        if (parts.Length == 0 || parts.Any(p => p.Equals("na", StringComparison.OrdinalIgnoreCase) || !p.All(char.IsAsciiLetterOrDigit))) return null;
        return parts.Select(p => p.ToUpperInvariant()).ToList();
    }

    public static Shape ShapeFor(string? layout)
    {
        var channels = Channels(layout);
        if (channels is null) return Shape.General;
        if (channels.Count >= 2 && channels.Contains("FC") && channels.Contains("FL") && channels.Contains("FR")) return Shape.Centre;
        if (channels is ["FL", "FR"]) return Shape.Stereo;
        return Shape.General;
    }

    /// <summary>The filter graph (inside mpv's lavfi=[...]) for a layout; null or unknown gets the general one.</summary>
    public static string Graph(string? layout)
    {
        string tail = Presence + "," + Limiter;
        switch (ShapeFor(layout))
        {
            case Shape.Centre:
                var channels = Channels(layout)!;
                var gains = channels.Select(c => $"{c}={Number(c == "FC" ? CentreGain : OthersGain)}*{c}");
                return $"pan={string.Join('+', channels)}|{string.Join('|', gains)},{tail}";
            case Shape.Stereo:
                return $"extrastereo=m={Number(StereoWidth)},{tail}";
            default:
                return tail;
        }
    }

    /// <summary>The whole af entry: "@maru-voice:lavfi=[...]".</summary>
    public static string Filter(string? layout) => $"@{Label}:lavfi=[{Graph(layout)}]";

    /// <summary>For the log: "centre +3 dB, the rest -3 dB (5.1(side))".</summary>
    public static string Describe(string? layout) => ShapeFor(layout) switch
    {
        Shape.Centre => $"centre channel up, the rest down, presence lift ({layout})",
        Shape.Stereo => "stereo width halved, presence lift (stereo)",
        _ => $"presence lift only ({(string.IsNullOrWhiteSpace(layout) ? "layout not known yet" : layout)})",
    };

    private static string Number(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
