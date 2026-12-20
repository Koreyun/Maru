using System.Globalization;

namespace Couch.Library.Import;

/// <summary>One Steam account on this PC, from config\loginusers.vdf.</summary>
public sealed record SteamUser(string SteamId64, string AccountId, bool MostRecent, long Timestamp, bool AutoLogin);

/// <summary>Steam's own record of one app: total play time and when it was last started.</summary>
public sealed record SteamPlayRecord(TimeSpan PlayTime, DateTime? LastPlayedUtc);

/// <summary>
/// Steam's local play history, read only: which account is the person's
/// (config\loginusers.vdf) and that account's userdata\&lt;account id&gt;\config\localconfig.vdf,
/// whose UserLocalConfigStore\Software\Valve\Steam\apps\&lt;app id&gt; holds "Playtime"
/// (minutes, all time, on every PC) and "LastPlayed" (Unix seconds). Steam keeps these up to
/// date even for sessions it did not start, so they include the sessions Couch launched.
/// </summary>
public static class SteamLocalConfig
{
    /// <summary>The difference between a 64-bit Steam id and the account id userdata folders are named by.</summary>
    public const long SteamId64Base = 76561197960265728;

    /// <summary>More minutes than anyone has played (a thousand years): a damaged number.</summary>
    internal const long MaxMinutes = 1000L * 366 * 24 * 60;

    public static IReadOnlyList<SteamUser> ParseLoginUsers(string text)
    {
        var users = new List<SteamUser>();
        var top = KeyValues.Parse(text).Root["users"];
        foreach (var u in top?.Children ?? [])
        {
            if (!long.TryParse(u.Name, NumberStyles.None, CultureInfo.InvariantCulture, out long id64) || id64 <= SteamId64Base) continue;
            users.Add(new SteamUser(u.Name, (id64 - SteamId64Base).ToString(CultureInfo.InvariantCulture),
                u.Get("MostRecent") == "1", u.GetLong("Timestamp") ?? 0, u.Get("AutoLogin") == "1"));
        }
        return users;
    }

    /// <summary>
    /// The account whose play time counts: the one Steam marks MostRecent; else (newer Steam
    /// builds no longer write MostRecent) the latest Timestamp, with AutoLogin breaking a tie.
    /// </summary>
    public static SteamUser? PickUser(IReadOnlyList<SteamUser> users) =>
        users.FirstOrDefault(u => u.MostRecent)
        ?? users.OrderByDescending(u => u.Timestamp).ThenByDescending(u => u.AutoLogin).FirstOrDefault();

    /// <summary>Play records by app id. Apps Steam lists with no play time and no last played are left out.</summary>
    public static IReadOnlyDictionary<string, SteamPlayRecord> ParseApps(string text, out string? error)
    {
        var doc = KeyValues.Parse(text);
        error = doc.Error;
        var result = new Dictionary<string, SteamPlayRecord>(StringComparer.Ordinal);
        var apps = doc.Root["UserLocalConfigStore"]?["Software"]?["Valve"]?["Steam"]?["apps"];
        foreach (var app in apps?.Children ?? [])
        {
            if (app.Value is not null || !app.Name.All(char.IsAsciiDigit)) continue;
            // Damaged numbers count as none: past what a date or a time can hold they threw, and every
            // game lost its play time.
            long minutes = app.GetLong("Playtime") is > 0 and <= MaxMinutes and var m ? m : 0;
            long last = app.GetLong("LastPlayed") ?? 0;
            if (minutes == 0 && last <= 0) continue;
            result[app.Name] = new SteamPlayRecord(TimeSpan.FromMinutes(minutes),
                last is > 0 and <= SteamImporter.MaxUnixSeconds ? DateTimeOffset.FromUnixTimeSeconds(last).UtcDateTime : null);
        }
        return result;
    }
}
