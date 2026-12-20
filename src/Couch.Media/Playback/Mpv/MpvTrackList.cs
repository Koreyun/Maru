using System.Globalization;

namespace Couch.Media.Playback.Mpv;

/// <summary>
/// Reads mpv's track-list property through its sub-properties (track-list/count,
/// track-list/N/type, .../id, .../lang, ...), which every libmpv build answers as plain
/// strings. See "track-list" in mpv's manual (DOCS/man/input.rst).
/// </summary>
public static class MpvTrackList
{
    public static IReadOnlyList<MediaTrack> Read(Func<string, string?> get)
    {
        if (!int.TryParse(get("track-list/count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0)
            return [];

        var tracks = new List<MediaTrack>(count);
        for (int i = 0; i < count; i++)
        {
            string p = $"track-list/{i}/";
            TrackKind? kind = get(p + "type") switch
            {
                "audio" => TrackKind.Audio,
                "sub" => TrackKind.Subtitle,
                "video" => TrackKind.Video,
                _ => null,
            };
            if (kind is null) continue;
            if (!int.TryParse(get(p + "id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) continue;

            tracks.Add(new MediaTrack(
                Id: id,
                Kind: kind.Value,
                Title: Blank(get(p + "title")),
                Language: Blank(get(p + "lang")),
                Codec: Blank(get(p + "codec")),
                IsDefault: Flag(get(p + "default")),
                IsForced: Flag(get(p + "forced")),
                IsExternal: Flag(get(p + "external")),
                IsSelected: Flag(get(p + "selected")),
                Channels: kind == TrackKind.Audio && int.TryParse(get(p + "demux-channel-count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ch) ? ch : null));
        }
        return tracks;
    }

    private static bool Flag(string? s) => s is "yes" or "1" or "true";

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
