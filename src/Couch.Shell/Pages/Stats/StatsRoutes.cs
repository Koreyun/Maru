using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Couch.Core.Logging;
using Couch.Core.Stats;
using Couch.Media.Data;
using Couch.Shell.Host;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Stats;

/// <summary>
/// Registers Play stats ("stats", from Settings) and "Your year" ("stats/recap"), over the
/// library's game sessions and media.db's watch history, read when a page opens. In December
/// the recap is offered once with a quiet toast after Home is drawn.
/// </summary>
public static class StatsRoutes
{
    public static void Register(ShellRoutes routes) => routes
        .Add(ShellRoutes.Stats, (host, _) => new StatsPage(For(host)))
        .Add(ShellRoutes.Recap, (host, _) => new RecapPage(For(host)));

    public static StatsContext For(ShellHost host)
    {
        var games = HomeRoutes.For(host);
        return new StatsContext
        {
            // Each profile's own stats: Everyone's are all of them.
            Records = () => global::Couch.Shell.Pages.Profiles.ProfilesShell.For(host).Scope.Records(StatsContext.Gather(games.Library, Watching(host))),
            OpenRecap = () => host.Navigate(ShellRoutes.Recap),
            OpenGame = id => host.Navigate(ShellRoutes.GameDetails, id),
            HasGame = id => games.Library.Find(id) is not null,
            GoBack = () => host.Frame.GoBack(),
            LoadArt = path => path.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? MediaRoute.For(host).Artwork.LoadAsync(path, ArtworkLoader.PixelsFor(StatsContext.ArtWidth))
                : games.Images.Load(path, StatsContext.ArtWidth),
        };
    }

    private static IReadOnlyList<WatchRecord> Watching(ShellHost host)
    {
        try { return MediaRoute.For(host).Database.WatchHistory(); }
        catch (Exception ex)
        {
            host.Log.Warn($"stats: the watch history could not be read ({ex.Message}); games only");
            return [];
        }
    }

    /// <summary>The file that says which year's recap was offered (in the data folder).</summary>
    public const string OfferedFile = "recap-offered.txt";

    /// <summary>
    /// In December, once a year: a toast on Home says the recap is ready (only when the year has
    /// something in it). Remembered in <see cref="OfferedFile"/>, so it never nags.
    /// </summary>
    public static void OfferRecap(ShellHost host, string dataDirectory)
    {
        var now = DateTime.Now;
        if (!YearRecap.InSeason(now)) return;
        string file = Path.Combine(dataDirectory, OfferedFile);
        string year = now.Year.ToString(CultureInfo.InvariantCulture);
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim() == year) return;
            // It is reached through Settings, which a Kids profile does not have: kept for the next start.
            if (host.SettingsHidden) return;
            var ctx = For(host);
            var cards = YearRecap.Cards(ctx.Records(), now.Year, ctx.Zone, ctx.UtcNow());
            if (cards.All(c => c.Kind == RecapCardKind.Nothing)) return;
            File.WriteAllText(file, year);
            host.Frame.ShowToast($"Your {year} is ready: Settings, then {StatsPage.Title}.");
            host.Log.Line($"stats: offered the {year} recap with a toast (once a year; {file})");
        }
        catch (Exception ex) { host.Log.Warn($"stats: the recap could not be offered ({ex.Message})"); }
    }
}
