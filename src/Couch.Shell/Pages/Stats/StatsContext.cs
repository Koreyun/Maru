using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Couch.Core.Stats;
using Couch.Library.Data;
using Couch.Media.Data;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Stats;

/// <summary>What the Stats page and the recap need: the sessions, the clock, and where their buttons lead.</summary>
public sealed class StatsContext
{
    /// <summary>Every recorded session (games and watching), read when a page opens.</summary>
    public Func<IReadOnlyList<PlayRecord>> Records { get; init; } = () => [];

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

    /// <summary>The week starts where the PC's region says.</summary>
    public DayOfWeek FirstDay { get; init; } = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    /// <summary>"Your year": the recap's cards.</summary>
    public Action OpenRecap { get; init; } = () => { };

    /// <summary>A most-played game's details page.</summary>
    public Action<string> OpenGame { get; init; } = _ => { };

    /// <summary>The game is still in the library: one that is not has no page to open.</summary>
    public Func<string, bool> HasGame { get; init; } = _ => true;

    /// <summary>Back one page (the recap's Done).</summary>
    public Action GoBack { get; init; } = () => { };

    /// <summary>A picture for a recap card (a game's hero, a film's backdrop), decoded at the screen's size; null when there is none.</summary>
    public Func<string, Task<Bitmap?>> LoadArt { get; init; } = _ => Task.FromResult<Bitmap?>(null);

    /// <summary>Rendered offscreen for screenshots: changes land at once.</summary>
    public bool Capture { get; init; }

    /// <summary>Now, in local time.</summary>
    public DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(UtcNow(), DateTimeKind.Utc), Zone);

    /// <summary>
    /// The sessions as the stats read them: each game session the exit tracker recorded, named and
    /// pictured from the library (a game no longer there keeps a plain name), and each stretch of
    /// watching from media.db's watch history.
    /// </summary>
    public static IReadOnlyList<PlayRecord> Gather(GameLibraryState? games, IEnumerable<WatchRecord>? watching)
    {
        var records = new List<PlayRecord>();
        if (games is not null)
        {
            foreach (var s in games.AllSessions())
            {
                var game = games.Find(s.GameId);
                records.Add(new PlayRecord(PlayKind.Game, s.GameId, game?.Name ?? "A game no longer in the library", s.StartedUtc, s.Duration)
                {
                    Art = game is null ? null : global::Couch.Shell.Pages.Games.GameArt.Shelf(game),
                });
            }
        }
        foreach (var w in watching ?? [])
            records.Add(new PlayRecord(w.Kind == "episode" ? PlayKind.Episode : PlayKind.Film, w.ItemKey, w.Title, w.StartedUtc, TimeSpan.FromSeconds(w.Seconds))
            {
                Finished = w.Finished,
                Art = w.Art,
            });
        return records;
    }

    /// <summary>Width in physical pixels a recap's picture is decoded at (the screen's).</summary>
    public static double ArtWidth => T.ReferenceWidth;
}
