using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Browse;
using Couch.Core.Profiles;
using Couch.Library.Games;
using Couch.Shell.Pages.Games;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// Made-up profiles for the screenshots, the gallery and the layout tests: Everyone, Mia (Kids), Sam
/// and Jo, kept in memory with the PIN "2468". Nothing is
/// read from or written to the data folder.
/// </summary>
public static class ProfileSamples
{
    public const string SamplePin = "2468";

    public static readonly UserProfile Mia = new() { Id = "mia", Name = "Mia", Picture = "teal", Kids = true, Limits = new RatingLimits { Esrb = "E10+", Pegi = "7", CanadianFilm = "PG" } };
    public static readonly UserProfile Sam = new() { Id = "sam", Name = "Sam", Picture = "blue" };
    public static readonly UserProfile Jo = new() { Id = "jo", Name = "Jo", Picture = "rose" };

    public static ProfilesShell Profiles(string current = UserProfile.EveryoneId, Func<DateTime>? utcNow = null) =>
        ProfilesShell.InMemory([Mia, Sam, Jo], current, utcNow, SamplePin);

    /// <summary>"Who's watching?" as couch mode starts, Everyone in use.</summary>
    public static WhoIsWatchingPage WhoIsWatching(string current = UserProfile.EveryoneId) =>
        new(Profiles(current), _ => { }, _ => { }, capture: true);

    /// <summary>The PIN pad, leaving Mia's Kids profile for Sam's, two digits typed.</summary>
    public static PinPage Pin(int typed = 2)
    {
        var page = new PinPage(Profiles(Mia.Id), Sam, () => { }, capture: true);
        page.TypeText(SamplePin[..Math.Clamp(typed, 0, 3)]);
        return page;
    }

    /// <summary>
    /// The games rated for the samples: every other one PEGI 3 or ESRB E, the rest PEGI 16 or
    /// ESRB M, so a Kids profile sees half of them.
    /// </summary>
    public static IReadOnlyList<Game> Rated(IEnumerable<Game> games) =>
    [
        .. games.Select((g, i) => g with
        {
            Info = g.Info with
            {
                AgeRating = (i % 4) switch
                {
                    0 => new AgeRating("PEGI", "3"),
                    1 => new AgeRating("PEGI", "16"),
                    2 => new AgeRating("ESRB", "E"),
                    _ => new AgeRating("ESRB", "M"),
                },
            },
        }),
    ];

    /// <summary>Home under Mia's Kids profile: only the games inside her limits, her own Continue
    /// (the first two she may play), no apps.</summary>
    public static Home.HomePage KidsHome(IEnumerable<Game> games, DateTime? now = null, GamesContext? like = null)
    {
        var at = now ?? DateTime.UtcNow;
        var profiles = Profiles(Mia.Id, () => at);
        var rated = Rated(games);
        foreach (var (g, i) in rated.Where(g => profiles.Scope.AllowsGame(g.Info.AgeRating)).Take(2).Select((g, i) => (g, i)))
            profiles.Record(ProfileSession.Game, TitleKeys.Game(g.Id), at.AddHours(-3 - i * 24), at.AddHours(-2 - i * 24));
        var state = new GameLibraryState(new InMemoryGameLibrary(rated), null, () => at, Serilog.Core.Logger.None)
        {
            Profile = () => profiles.Scope,
            ProfileFavourite = profiles.SetFavourite,
        };
        state.Reload();
        var ctx = new GamesContext
        {
            Library = state,
            Profile = () => profiles.Scope,
            Capture = true,
            Images = like?.Images ?? new ArtworkImages(),
            Apps = () => profiles.Scope.WebAppsHidden ? [] : Couch.Core.WebApps.WebAppCatalog.BuiltIns,
            Continue = new Home.ContinueRemovals(profiles.Dismissals(new InMemoryContinueDismissals())),
        };
        return new Home.HomePage(ctx);
    }
}
