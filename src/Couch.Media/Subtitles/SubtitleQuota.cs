using System.Text.Json;

namespace Couch.Media.Subtitles;

/// <summary>
/// The downloads left today, as OpenSubtitles last reported them (every /download answer carries
/// "remaining" and "reset_time_utc"). Searching is free; only downloads count. When none are left
/// nothing is asked of the service until the reset time has passed, so a spent quota costs no
/// requests and the screen can say when more come.
/// </summary>
public sealed record SubtitleQuota(int Remaining, DateTime? ResetUtc, DateTime SeenUtc)
{
    /// <summary>Whose downloads these are: a short mark made from the key and the account, which cannot be read back. Null: not known (an older file).</summary>
    public string? For { get; init; }

    /// <summary>How long a spent quota is believed without a reset time (the service's window is a day).</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>The figure is out of date: its reset time (or a day after it was seen) has passed.</summary>
    public bool IsStale(DateTime nowUtc) => nowUtc >= (ResetUtc ?? SeenUtc + Window);

    /// <summary>No downloads left, and the reset has not come yet.</summary>
    public bool IsSpent(DateTime nowUtc) => Remaining <= 0 && !IsStale(nowUtc);

    /// <summary>Downloads left now, or null when not known (never asked, or the reset has passed).</summary>
    public int? Left(DateTime nowUtc) => IsStale(nowUtc) ? null : Math.Max(0, Remaining);
}

/// <summary>
/// Keeps the last quota on disk (quota.json in the subtitles folder), so a quota spent before a
/// restart is still known after it. Holds no key and nothing about the person.
/// </summary>
public sealed class SubtitleQuotaStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public string FilePath { get; } = path;

    public SubtitleQuota? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<SubtitleQuota>(File.ReadAllText(FilePath), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(SubtitleQuota quota)
    {
        try
        {
            if (Path.GetDirectoryName(FilePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            string temp = FilePath + ".new";
            File.WriteAllText(temp, JsonSerializer.Serialize(quota, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The figure is a courtesy; the service still says no when the quota is spent.
        }
    }
}
