using System.Globalization;
using Couch.Core.Browse;

namespace Couch.Core.Profiles;

/// <summary>
/// A Kids profile's limits: the highest ESRB and PEGI game
/// ratings and the highest Canadian film rating it may see. Everything rated above them is
/// hidden, and anything unrated too unless the setting KidsAllowUnrated says otherwise.
/// </summary>
public sealed record RatingLimits
{
    /// <summary>EC, E, E10+, T, M or AO.</summary>
    public string Esrb { get; init; } = "E10+";

    /// <summary>3, 7, 12, 16 or 18.</summary>
    public string Pegi { get; init; } = "7";

    /// <summary>G, PG, 14A, 18A or R (Canada's film ratings, the ones the Watch side shows first).</summary>
    public string CanadianFilm { get; init; } = "PG";

    public static readonly RatingLimits Default = new();

    public override string ToString() => $"ESRB {Esrb}, PEGI {Pegi}, films {CanadianFilm}";
}

/// <summary>
/// Turns every rating the libraries keep into a minimum age, and decides what a Kids profile may
/// see. Games carry a board's rating (PEGI, ESRB, USK, the Australian board, or a store's plain
/// minimum age); films and shows carry a country's certification (Canada first, else the US: the
/// TMDB client's order), film or TV. A rating that cannot be read counts as unrated.
/// </summary>
public static class RatingRules
{
    /// <summary>The choices the desk window offers for each limit, mildest first.</summary>
    public static readonly IReadOnlyList<string> EsrbChoices = ["EC", "E", "E10+", "T", "M", "AO"];
    public static readonly IReadOnlyList<string> PegiChoices = ["3", "7", "12", "16", "18"];
    public static readonly IReadOnlyList<string> CanadianFilmChoices = ["G", "PG", "14A", "18A", "R"];

    private static readonly Dictionary<string, int> EsrbAges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EC"] = 3, ["E"] = 6, ["E10+"] = 10, ["T"] = 13, ["M"] = 17, ["AO"] = 18,
    };

    private static readonly Dictionary<string, int> AcbAges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["G"] = 0, ["PG"] = 8, ["M"] = 15, ["MA 15+"] = 15, ["R 18+"] = 18,
    };

    // Canada's films (CHVRS): 18A and R are both adults, R the stricter. Canada's TV: C, C8, G, PG, 14+, 18+.
    private static readonly Dictionary<string, int> CanadaAges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["G"] = 0, ["PG"] = 8, ["14A"] = 14, ["18A"] = 18, ["R"] = 19, ["A"] = 19,
        ["C"] = 0, ["C8"] = 8, ["14+"] = 14, ["18+"] = 18,
    };

    // The US: MPA films and TV parental guidelines.
    private static readonly Dictionary<string, int> UsAges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["G"] = 0, ["PG"] = 8, ["PG-13"] = 13, ["R"] = 17, ["NC-17"] = 18,
        ["TV-Y"] = 0, ["TV-G"] = 0, ["TV-Y7"] = 7, ["TV-Y7-FV"] = 7, ["TV-PG"] = 8, ["TV-14"] = 14, ["TV-MA"] = 17,
    };

    /// <summary>The minimum age a rating means, or null when it is not one Maru can read (then it counts as unrated).</summary>
    public static int? Age(AgeRating? rating)
    {
        if (rating is null) return null;
        string label = rating.Label.Trim();
        switch (rating.Board.ToUpperInvariant())
        {
            case "PEGI":
            case "USK":
            case AgeRatingBoards.MinimumAge:
                return Number(label);
            case "ESRB":
                return EsrbAges.TryGetValue(label, out int e) ? e : null;
            case "ACB":
                return AcbAges.TryGetValue(label, out int a) ? a : null;
            case "CA":
                return CanadaAges.TryGetValue(label, out int c) ? c : null;
            case "US":
                return UsAges.TryGetValue(label, out int u) ? u : null;
            default:
                // Another country's certification: its number when it has one ("12A", "15", "FSK 12").
                return Number(label);
        }
    }

    private static int? Number(string label)
    {
        var digits = new string(label.Where(char.IsDigit).ToArray());
        return digits.Length is > 0 and <= 2 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
    }

    /// <summary>The age a limit stands for (E10+ is 10, PEGI 7 is 7, PG is 8).</summary>
    public static int EsrbAge(string limit) => EsrbAges.TryGetValue(limit, out int a) ? a : 10;
    public static int PegiAge(string limit) => Number(limit) ?? 7;
    public static int CanadianFilmAge(string limit) => CanadaAges.TryGetValue(limit, out int a) ? a : 8;

    /// <summary>
    /// May a Kids profile with these limits see a game rated so? An ESRB rating is held to the
    /// ESRB limit, PEGI to the PEGI limit, and every other board's age (USK, the Australian
    /// board, a store's minimum age) to the stricter of the two.
    /// </summary>
    public static bool AllowsGame(AgeRating? rating, RatingLimits limits, bool allowUnrated)
    {
        if (Age(rating) is not { } age) return allowUnrated;
        int max = rating!.Board.ToUpperInvariant() switch
        {
            "ESRB" => EsrbAge(limits.Esrb),
            "PEGI" => PegiAge(limits.Pegi),
            _ => Math.Min(EsrbAge(limits.Esrb), PegiAge(limits.Pegi)),
        };
        return age <= max;
    }

    /// <summary>May a Kids profile with these limits see a film or show certified so? Every country's certification is held to the Canadian film limit's age.</summary>
    public static bool AllowsWatch(AgeRating? certification, RatingLimits limits, bool allowUnrated) =>
        Age(certification) is { } age ? age <= CanadianFilmAge(limits.CanadianFilm) : allowUnrated;
}

/// <summary>The board name AgeRating uses for a plain minimum age (kept beside the rules so a switch can name it).</summary>
internal static class AgeRatingBoards
{
    public const string MinimumAge = "AGE";
}
