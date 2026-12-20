using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Intros;

/// <summary>
/// What is kept for one episode: its prints (so the season is compared without reading the sound
/// again), the intro its chapters mark, and the opening found for it, with the episodes it was
/// compared with (when that set changes, a new episode came, it is looked for again).
/// </summary>
public sealed record IntroRecord
{
    /// <summary>Raised when the prints or the matching change, so every record is made again.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public long FileId { get; init; }
    public string SourcePath { get; init; } = "";
    public long SourceBytes { get; init; }
    public long SourceWriteTicks { get; init; }

    /// <summary>The prints, 16 bits each, little-endian, base64.</summary>
    public string Prints { get; init; } = "";

    public double? MarkedStartSeconds { get; init; }
    public double? MarkedEndSeconds { get; init; }

    /// <summary>The episodes compared with when the opening was last looked for ("" before it was), sorted file ids.</summary>
    public string ComparedWith { get; init; } = "";

    public double? FoundStartSeconds { get; init; }
    public double? FoundEndSeconds { get; init; }
    public int Agreeing { get; init; }

    [JsonIgnore] public IntroSpan? Marked => Span(MarkedStartSeconds, MarkedEndSeconds);

    [JsonIgnore] public IntroSpan? Found => Span(FoundStartSeconds, FoundEndSeconds);

    public bool Matches(long bytes, long ticks) => Version == CurrentVersion && SourceBytes == bytes && SourceWriteTicks == ticks;

    public ushort[] DecodePrints()
    {
        var bytes = Convert.FromBase64String(Prints);
        var prints = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, prints, 0, prints.Length * 2);
        return prints;
    }

    public static string EncodePrints(ushort[] prints)
    {
        var bytes = new byte[prints.Length * 2];
        Buffer.BlockCopy(prints, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    public static string Key(IEnumerable<long> fileIds) => string.Join(",", fileIds.Order().Select(i => i.ToString(CultureInfo.InvariantCulture)));

    private static IntroSpan? Span(double? start, double? end) =>
        start is { } s && end is { } e && e > s ? new IntroSpan(TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(e)) : null;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static IntroRecord? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<IntroRecord>(json, Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The records on disk: %LOCALAPPDATA%\Maru\cache\intros\&lt;file-id&gt;.json (about 16 KB each),
/// plus the scratch WAV a reading writes and deletes. A record made from another version of the
/// file, or by an older matcher, is not used.
/// </summary>
public sealed class IntroCache(string root, ILogger log)
{
    public string Root { get; } = root;

    public string PathFor(long fileId) => Path.Combine(Root, fileId.ToString(CultureInfo.InvariantCulture) + ".json");

    /// <summary>The file's record if it still matches the file, else null.</summary>
    public IntroRecord? Load(long fileId, long bytes, long ticks)
    {
        string path = PathFor(fileId);
        try
        {
            if (!File.Exists(path)) return null;
            var r = IntroRecord.FromJson(File.ReadAllText(path));
            return r is not null && r.FileId == fileId && r.Matches(bytes, ticks) ? r : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            log.Warn($"intros: the record of file {fileId} could not be read ({ex.Message})");
            return null;
        }
    }

    public void Save(IntroRecord record)
    {
        string path = PathFor(record.FileId);
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(path + ".tmp", record.ToJson());
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"intros: the record of file {record.FileId} could not be saved ({ex.Message})");
        }
    }
}
