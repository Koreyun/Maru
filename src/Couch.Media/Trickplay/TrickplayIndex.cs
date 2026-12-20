using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couch.Media.Trickplay;

/// <summary>Where one thumbnail lies: sheet <see cref="Sheet"/> (0-based), its top-left pixel, and the moment it shows.</summary>
public readonly record struct TrickplayTile(int Index, int Sheet, int X, int Y, int Width, int Height, TimeSpan At);

/// <summary>
/// A film's scrub thumbnails ("trickplay", as tvOS and Jellyfin call them): one frame every
/// <see cref="IntervalSeconds"/>, <see cref="TileWidth"/> x <see cref="TileHeight"/> pixels,
/// laid left to right, top to bottom in JPEG sprite sheets of <see cref="Columns"/> x
/// <see cref="Rows"/> tiles (sheet-000.jpg, sheet-001.jpg, ...), described by index.json beside
/// them. Thumbnail i covers [i x interval, (i + 1) x interval) and is the frame from the middle of
/// that slot (or the keyframe before it), so the picture under the playhead is the slot's own.
/// Pure: the math is tested without a file (TrickplayIndexTests).
/// </summary>
public sealed record TrickplayIndex
{
    /// <summary>The layout version this build writes and reads; an index of another version is made again.</summary>
    public const int CurrentVersion = 1;

    public const string FileName = "index.json";

    public int Version { get; init; } = CurrentVersion;

    /// <summary>The media library's file id the strip belongs to (the cache folder's name).</summary>
    public long FileId { get; init; }

    /// <summary>The film's file, its size and last write (UTC ticks) when the strip was made: a changed file gets a new strip.</summary>
    public string SourcePath { get; init; } = "";
    public long SourceBytes { get; init; }
    public long SourceWriteTicks { get; init; }

    public double DurationSeconds { get; init; }
    public int IntervalSeconds { get; init; } = 10;
    public int TileWidth { get; init; } = 320;
    public int TileHeight { get; init; } = 180;
    public int Columns { get; init; } = 10;
    public int Rows { get; init; } = 10;

    /// <summary>How many thumbnails there are (the last sheet may be part full).</summary>
    public int Count { get; init; }

    public DateTime MadeUtc { get; init; }

    [JsonIgnore] public int PerSheet => Math.Max(1, Columns * Rows);

    [JsonIgnore] public int SheetCount => Count <= 0 ? 0 : (Count + PerSheet - 1) / PerSheet;

    [JsonIgnore] public TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(1, IntervalSeconds));

    public static string SheetName(int sheet) => "sheet-" + sheet.ToString("000", CultureInfo.InvariantCulture) + ".jpg";

    /// <summary>How many thumbnails a film this long has at this interval: one per started slot, at least one.</summary>
    public static int CountFor(TimeSpan duration, int intervalSeconds)
    {
        if (duration <= TimeSpan.Zero) return 0;
        int interval = Math.Max(1, intervalSeconds);
        return Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds / interval - 1e-9));
    }

    /// <summary>
    /// The height a tile of <paramref name="width"/> gets for a picture of this display size
    /// (even, for the JPEG encoder), at least 2; 16:9 when the size is not known.
    /// </summary>
    public static int HeightFor(int width, int displayWidth, int displayHeight)
    {
        double aspect = displayWidth > 0 && displayHeight > 0 ? (double)displayHeight / displayWidth : 9.0 / 16.0;
        int h = (int)Math.Round(width * aspect / 2) * 2;
        return Math.Max(2, h);
    }

    /// <summary>Where in the film thumbnail <paramref name="index"/> is taken: the middle of its slot, never past the end.</summary>
    public TimeSpan CaptureAt(int index)
    {
        double mid = (index + 0.5) * Math.Max(1, IntervalSeconds);
        double last = Math.Max(0, DurationSeconds - 0.5);
        return TimeSpan.FromSeconds(Math.Min(mid, last));
    }

    /// <summary>The thumbnail for a moment of the film (clamped to the first and last), or -1 when there are none.</summary>
    public int IndexAt(TimeSpan position)
    {
        if (Count <= 0) return -1;
        if (position <= TimeSpan.Zero) return 0;
        int i = (int)Math.Floor(position.TotalSeconds / Math.Max(1, IntervalSeconds));
        return Math.Clamp(i, 0, Count - 1);
    }

    /// <summary>The sheet and pixel box of thumbnail <paramref name="index"/>.</summary>
    public TrickplayTile Tile(int index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index), index, $"0 to {Count - 1}");
        int sheet = index / PerSheet;
        int within = index % PerSheet;
        int col = within % Math.Max(1, Columns), row = within / Math.Max(1, Columns);
        return new TrickplayTile(index, sheet, col * TileWidth, row * TileHeight, TileWidth, TileHeight, CaptureAt(index));
    }

    /// <summary>The tile under a moment of the film, or null without thumbnails.</summary>
    public TrickplayTile? TileAt(TimeSpan position) => IndexAt(position) is var i and >= 0 ? Tile(i) : null;

    /// <summary>A sheet's pixel size: full sheets are Columns x Rows tiles; the last one only as many rows as it needs.</summary>
    public (int Width, int Height) SheetSize(int sheet)
    {
        int inSheet = Math.Min(PerSheet, Count - sheet * PerSheet);
        int rows = Math.Max(1, (inSheet + Columns - 1) / Math.Max(1, Columns));
        int cols = inSheet >= Columns ? Columns : Math.Max(1, inSheet);
        return (cols * TileWidth, rows * TileHeight);
    }

    /// <summary>True when the strip still describes this file (same size and last write) and this build's layout.</summary>
    public bool Matches(long bytes, long writeTicks) => Version == CurrentVersion && SourceBytes == bytes && SourceWriteTicks == writeTicks;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The index from its JSON, or null when it cannot be read or makes no sense.</summary>
    public static TrickplayIndex? FromJson(string json)
    {
        try
        {
            var i = JsonSerializer.Deserialize<TrickplayIndex>(json, Json);
            if (i is null || i.Count <= 0 || i.TileWidth <= 0 || i.TileHeight <= 0 || i.Columns <= 0 || i.Rows <= 0 || i.IntervalSeconds <= 0) return null;
            return i;
        }
        catch (JsonException) { return null; }
    }
}
