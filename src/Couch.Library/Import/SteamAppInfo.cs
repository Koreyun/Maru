using System.Buffers.Binary;

namespace Couch.Library.Import;

/// <summary>What appinfo.vdf says about one app that Couch uses.</summary>
public sealed record SteamAppDetails(string AppId, string? Type, IReadOnlyList<string> Genres)
{
    /// <summary>commonssociations' developer(s), or common\developer in older files.</summary>
    public string? Developer { get; init; }

    public string? Publisher { get; init; }

    /// <summary>common\steam_release_date (else original_release_date): a Unix time, as a date.</summary>
    public DateOnly? Released { get; init; }

    /// <summary>What a game keeps from it (Game.Info): offline, so it is there before any online lookup.</summary>
    public Couch.Library.Games.GameInfo Info => new()
    {
        Developer = Developer,
        Publisher = Publisher,
        Released = Released,
        ReleaseYear = Released?.Year,
    };
}

/// <summary>
/// Steam's app cache, steam\appcache\appinfo.vdf: the store's details for every app the
/// client has seen, in binary KeyValues (see <see cref="BinaryKeyValues"/>). Couch reads the
/// genres (common\genres, Steam's numeric genre ids) for the installed games, so search can
/// filter by genre without going online. Steam rewrites the file while it runs and changes
/// the format now and then; anything this reader does not know is reported, never thrown.
/// </summary>
/// <remarks>
/// Layout, version 27 to 29 (the magic's low byte): a uint32 magic, a uint32 universe, and
/// from version 29 an int64 offset of the key string table. Then per app: uint32 app id
/// (0 ends the list), uint32 size of the rest of the entry, uint32 info state, uint32 last
/// updated, uint64 access token, 20-byte SHA-1 of the text form, uint32 change number,
/// from version 28 a 20-byte SHA-1 of the binary form, then the app's KeyValues. The string
/// table is a uint32 count and that many null-terminated UTF-8 strings.
/// </remarks>
public static class SteamAppInfo
{
    public const uint Version27 = 0x07564427, Version28 = 0x07564428, Version29 = 0x07564429;

    /// <summary>Details for the wanted apps (all apps when <paramref name="wanted"/> is null).</summary>
    public static IReadOnlyDictionary<string, SteamAppDetails> Read(ReadOnlySpan<byte> data, IReadOnlySet<string>? wanted, out string? problem)
    {
        problem = null;
        var result = new Dictionary<string, SteamAppDetails>(StringComparer.Ordinal);
        if (data.Length < 8) { problem = "appinfo.vdf is too short"; return result; }
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (magic is not (Version27 or Version28 or Version29))
        {
            problem = $"appinfo.vdf has a format this Maru does not know (0x{magic:X8})";
            return result;
        }
        int p = 8;
        IReadOnlyList<string>? strings = null;
        int end = data.Length;
        try
        {
            if (magic == Version29)
            {
                long tableAt = BinaryPrimitives.ReadInt64LittleEndian(data[8..]);
                p = 16;
                if (tableAt < p || tableAt >= data.Length) { problem = "appinfo.vdf's string table offset is outside the file"; return result; }
                strings = ReadStringTable(data, (int)tableAt);
                end = (int)tableAt;
            }
            int headerAfterSize = magic == Version27 ? 4 + 4 + 8 + 20 + 4 : 4 + 4 + 8 + 20 + 4 + 20;
            while (p + 4 <= end)
            {
                uint appId = BinaryPrimitives.ReadUInt32LittleEndian(data[p..]);
                p += 4;
                if (appId == 0) break;
                if (p + 4 > end) throw new FormatException("the file ends inside an entry header");
                int size = BinaryPrimitives.ReadInt32LittleEndian(data[p..]);
                p += 4;
                int entryEnd = p + size;
                if (size < headerAfterSize || entryEnd > end) throw new FormatException($"app {appId} has a size ({size}) that does not fit the file");
                string id = appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (wanted is null || wanted.Contains(id))
                {
                    var root = new KvNode("");
                    try
                    {
                        BinaryKeyValues.ReadBlock(data, p + headerAfterSize, entryEnd, root, strings);
                        result[id] = Details(id, root);
                    }
                    catch (FormatException ex) { problem ??= $"app {id} could not be read: {ex.Message}"; }
                }
                p = entryEnd;
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
        {
            problem = "appinfo.vdf is partly unreadable: " + ex.Message;
        }
        return result;
    }

    private static List<string> ReadStringTable(ReadOnlySpan<byte> data, int at)
    {
        if (at + 4 > data.Length) throw new FormatException("the string table is cut short");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
        if (count < 0 || count > data.Length) throw new FormatException($"the string table claims {count} strings");
        int p = at + 4;
        var list = new List<string>(count);
        for (int i = 0; i < count; i++) list.Add(BinaryKeyValues.ReadCString(data, ref p, data.Length));
        return list;
    }

    private static SteamAppDetails Details(string id, KvNode root)
    {
        var common = (root["appinfo"] ?? root)["common"];
        var genres = new List<string>();
        foreach (var g in common?["genres"]?.Children ?? [])
        {
            if (SteamGenres.Name(g.Value) is { } name && !genres.Contains(name)) genres.Add(name);
        }
        var developers = new List<string>();
        var publishers = new List<string>();
        foreach (var a in common?["associations"]?.Children ?? [])
        {
            string? name = a.Get("name")?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            var list = string.Equals(a.Get("type"), "developer", StringComparison.OrdinalIgnoreCase) ? developers
                : string.Equals(a.Get("type"), "publisher", StringComparison.OrdinalIgnoreCase) ? publishers : null;
            if (list is not null && !list.Contains(name)) list.Add(name);
        }
        if (developers.Count == 0 && common?.Get("developer") is { Length: > 0 } dev) developers.Add(dev.Trim());
        if (publishers.Count == 0 && common?.Get("publisher") is { Length: > 0 } pub) publishers.Add(pub.Trim());
        DateOnly? released = null;
        long? stamp = common?.GetLong("steam_release_date") ?? common?.GetLong("original_release_date");
        if (stamp is > 0 and < 4_102_444_800) released = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(stamp.Value).UtcDateTime);
        return new SteamAppDetails(id, common?.Get("type"), genres)
        {
            Developer = Couch.Library.Metadata.SteamStore.Names(developers),
            Publisher = Couch.Library.Metadata.SteamStore.Names(publishers),
            Released = released,
        };
    }
}

/// <summary>
/// Steam's store genre ids (the store's own genre list; the ids are stable). Only genres
/// that describe what something is are kept: pricing and release state (Free to Play, Early
/// Access) and content descriptors are left out, since a filter chip for them would mislead.
/// </summary>
public static class SteamGenres
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["1"] = "Action",
        ["2"] = "Strategy",
        ["3"] = "RPG",
        ["4"] = "Casual",
        ["9"] = "Racing",
        ["18"] = "Sports",
        ["23"] = "Indie",
        ["25"] = "Adventure",
        ["28"] = "Simulation",
        ["29"] = "Massively Multiplayer",
        ["51"] = "Animation & Modeling",
        ["52"] = "Audio Production",
        ["53"] = "Design & Illustration",
        ["54"] = "Education",
        ["55"] = "Photo Editing",
        ["56"] = "Software Training",
        ["57"] = "Utilities",
        ["58"] = "Video Production",
        ["59"] = "Web Publishing",
        ["60"] = "Game Development",
    };

    /// <summary>The genre's name, or null for an id that is not a genre (or not known).</summary>
    public static string? Name(string? id) => id is not null && Names.TryGetValue(id.Trim(), out var n) ? n : null;
}
