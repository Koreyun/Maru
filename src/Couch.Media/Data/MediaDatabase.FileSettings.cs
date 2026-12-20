using System.Globalization;
using Couch.Core.Logging;

namespace Couch.Media.Data;

/// <summary>
/// What the player remembers for one file (Kodi keeps the same per file): the sound and
/// subtitle tracks chosen in the player, both sync offsets and the speed. A track is kept by its
/// id with its language, so a subtitle file added beside the film later (which can renumber the
/// tracks) still finds the right one. Null tracks mean "never chosen here": the language
/// preferences decide.
/// </summary>
public sealed record FileSettings
{
    /// <summary>The sound track chosen in the player, or null.</summary>
    public int? AudioTrack { get; init; }
    public string? AudioLanguage { get; init; }

    /// <summary>A subtitle choice was made in the player (<see cref="SubtitleTrack"/> null with this set = Off).</summary>
    public bool SubtitleChosen { get; init; }
    public int? SubtitleTrack { get; init; }
    public string? SubtitleLanguage { get; init; }

    /// <summary>Sound later (positive) or earlier, in milliseconds.</summary>
    public int AudioDelayMs { get; init; }

    /// <summary>Subtitles later (positive) or earlier, in milliseconds.</summary>
    public int SubtitleDelayMs { get; init; }

    /// <summary>The speed chosen in the player, or null (normal).</summary>
    public double? Speed { get; init; }

    public static readonly FileSettings None = new();

    /// <summary>Nothing to remember: the row is removed rather than kept empty.</summary>
    public bool IsEmpty => AudioTrack is null && !SubtitleChosen && AudioDelayMs == 0 && SubtitleDelayMs == 0 && (Speed is not { } s || Math.Abs(s - 1) < 0.001);
}

/// <summary>Where the player keeps <see cref="FileSettings"/>: the media database, or a fake in tests.</summary>
public interface IFileSettingsStore
{
    /// <summary>What was remembered for the file, or null.</summary>
    FileSettings? GetFileSettings(long fileId);

    /// <summary>Remembers the file's settings; empty settings forget them.</summary>
    void SaveFileSettings(long fileId, FileSettings settings);
}

// The file_settings side table. Like media_extras it is made
// with IF NOT EXISTS and never counted in user_version, so the installed build still opens
// media.db (it refuses only a higher user_version) and never reads it. It is made the first time
// the player asks, so this file needs nothing from MediaDatabase.cs but "partial". A file
// removed from the library (by any build: foreign keys are on) takes its row with it.
public sealed partial class MediaDatabase : IFileSettingsStore
{
    private const string FileSettingsTable = """
        CREATE TABLE IF NOT EXISTS file_settings (
            file_id INTEGER PRIMARY KEY REFERENCES files (id) ON DELETE CASCADE,
            audio_track INTEGER,
            audio_language TEXT,
            subtitle_chosen INTEGER NOT NULL DEFAULT 0,
            subtitle_track INTEGER,
            subtitle_language TEXT,
            audio_delay_ms INTEGER NOT NULL DEFAULT 0,
            subtitle_delay_ms INTEGER NOT NULL DEFAULT 0,
            speed REAL,
            saved_utc TEXT
        )
        """;

    private bool _fileSettingsReady;

    private void EnsureFileSettings()
    {
        if (_fileSettingsReady) return;
        EnsureSideTable("file_settings", FileSettingsTable);
        _fileSettingsReady = true;
    }

    public FileSettings? GetFileSettings(long fileId)
    {
        EnsureFileSettings();
        return Query("""
                     SELECT audio_track, audio_language, subtitle_chosen, subtitle_track, subtitle_language, audio_delay_ms, subtitle_delay_ms, speed
                     FROM file_settings WHERE file_id = $f
                     """,
            r => new FileSettings
            {
                AudioTrack = Int(r, 0), AudioLanguage = Str(r, 1), SubtitleChosen = r.GetInt64(2) != 0, SubtitleTrack = Int(r, 3),
                SubtitleLanguage = Str(r, 4), AudioDelayMs = r.GetInt32(5), SubtitleDelayMs = r.GetInt32(6), Speed = Dbl(r, 7),
            },
            ("$f", fileId)).FirstOrDefault();
    }

    public void SaveFileSettings(long fileId, FileSettings s)
    {
        EnsureFileSettings();
        if (s.IsEmpty)
        {
            if (Exec("DELETE FROM file_settings WHERE file_id = $f", ("$f", fileId)) > 0) _log.Line($"media: file {fileId}: player settings back to the defaults; forgotten");
            return;
        }
        if (FileById(fileId) is null) return; // a trailer or a file gone from the library: nothing to keep it against
        Exec("""
             INSERT INTO file_settings (file_id, audio_track, audio_language, subtitle_chosen, subtitle_track, subtitle_language, audio_delay_ms, subtitle_delay_ms, speed, saved_utc)
             VALUES ($f, $at, $al, $sc, $st, $sl, $ad, $sd, $sp, $t)
             ON CONFLICT (file_id) DO UPDATE SET
               audio_track = excluded.audio_track, audio_language = excluded.audio_language, subtitle_chosen = excluded.subtitle_chosen,
               subtitle_track = excluded.subtitle_track, subtitle_language = excluded.subtitle_language, audio_delay_ms = excluded.audio_delay_ms,
               subtitle_delay_ms = excluded.subtitle_delay_ms, speed = excluded.speed, saved_utc = excluded.saved_utc
             """,
            ("$f", fileId), ("$at", s.AudioTrack), ("$al", s.AudioLanguage), ("$sc", s.SubtitleChosen ? 1 : 0), ("$st", s.SubtitleTrack),
            ("$sl", s.SubtitleLanguage), ("$ad", s.AudioDelayMs), ("$sd", s.SubtitleDelayMs), ("$sp", s.Speed), ("$t", Stamp(_utcNow())));
        _log.Line($"media: file {fileId}: player settings kept (sound {s.AudioTrack?.ToString(CultureInfo.InvariantCulture) ?? "-"}, " +
                  $"subtitles {(s.SubtitleChosen ? s.SubtitleTrack?.ToString(CultureInfo.InvariantCulture) ?? "off" : "-")}, sync {s.AudioDelayMs} ms, timing {s.SubtitleDelayMs} ms, speed {s.Speed?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-"})");
    }
}
