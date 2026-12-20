using System;
using System.Linq;
using Couch.Library.Games;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Session bookends: a quiet line on the way into a game
/// ("Played 2 days ago") and a quiet card on the way out ("Cyberpunk 2077 · 2 h 14 min ·
/// 3 achievements · 12 captures"). Built only from what the PC already has: the library's last
/// played time, the run's play time, Steam's own achievement file and the capture folders the game
/// page reads. Nothing goes online, and nothing here makes anything wait: the counts are read off
/// the interface thread after the shell is back.
/// </summary>
public static class SessionBookends
{
    /// <summary>Shorter than this (a crash at start, a launcher closed at once): no card.</summary>
    public static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(1);

    /// <summary>"Played 2 days ago" ("Played today", "Played 4 March"), worded as the tiles and the shelf say it; null for a game never played.</summary>
    public static string? LastTime(DateTime? lastPlayedUtc, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        if (lastPlayedUtc is null) return null;
        string when = GameText.LastPlayed(lastPlayedUtc, nowUtc, zone);
        return "Played " + char.ToLowerInvariant(when[0]) + when[1..];
    }

    /// <summary>"2 h 14 min", "45 min", "1 h" (whole minutes, as the rest of Maru writes them).</summary>
    public static string Duration(TimeSpan played)
    {
        int minutes = (int)played.TotalMinutes;
        int h = minutes / 60, m = minutes % 60;
        return h == 0 ? $"{m} min" : m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// <summary>The card after a game: its name, how long, and what is new (left out when none); null for a run too short to count.</summary>
    public static string? AfterPlay(string name, TimeSpan played, int achievements, int captures)
    {
        if (played < ShortestSession) return null;
        var parts = new System.Collections.Generic.List<string> { name, Duration(played) };
        if (achievements > 0) parts.Add(achievements == 1 ? "1 achievement" : $"{achievements} achievements");
        if (captures > 0) parts.Add(captures == 1 ? "1 capture" : $"{captures} captures");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Achievements unlocked and pictures taken since <paramref name="sinceUtc"/>. Reads files:
    /// call it off the interface thread. Achievements only for Steam games (Steam's own file).
    /// </summary>
    public static (int Achievements, int Captures) CountNew(Game game, DateTime sinceUtc, CaptureFolders where)
    {
        int achievements = 0;
        if (game.Store == GameStore.Steam && where.SteamPath is { } steam
            && SteamAchievements.Read(steam, game.StoreId) is { } summary)
            achievements = summary.AllUnlocked.Count(a => a.UnlockedUtc is { } at && at >= sinceUtc);
        int captures = GameCaptures.FindTaken(game, where).Count(c => c.TakenUtc >= sinceUtc);
        return (achievements, captures);
    }
}
