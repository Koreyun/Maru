using System.Globalization;

namespace Couch.Core.Browse;

/// <summary>
/// An age rating as a board gives it: PEGI 16, ESRB M, BBFC 15, MPA PG-13, or a plain minimum
/// age ("18+") when a store gives only that. Shown as a small outlined badge beside the meta
/// line (the design system's RatingBadge), never as a sentence.
/// </summary>
public sealed record AgeRating(string Board, string Label)
{
    /// <summary>The board for a plain minimum age (Steam's required_age with no board's rating).</summary>
    public const string MinimumAge = "Age";

    /// <summary>
    /// What the badge says. Game boards keep their name (a bare "16" or "M" means nothing across
    /// boards); a film's certification is already its own name ("PG-13", "12A", "15").
    /// </summary>
    public string Badge => Board switch
    {
        MinimumAge => Label + "+",
        "PEGI" or "ESRB" or "USK" or "ACB" => Board + " " + Label,
        _ => Label,
    };

    /// <summary>"PEGI|16": how the libraries save it in one text column.</summary>
    public string Encode() => Board + "|" + Label;

    public static AgeRating? Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int bar = text.IndexOf('|');
        if (bar <= 0 || bar == text.Length - 1) return null;
        return new AgeRating(text[..bar], text[(bar + 1)..]);
    }

    public override string ToString() => Badge;
}

/// <summary>
/// The rules for reading ratings out of what stores and film databases send. Only values a
/// board really uses are kept, so a typo or "rp" (rating pending) never reaches the screen.
/// </summary>
public static class AgeRatings
{
    /// <summary>
    /// The game boards in the order Maru prefers them: PEGI, then ESRB,
    /// USK and the Australian board. The first one the store gives wins.
    /// </summary>
    public static readonly IReadOnlyList<string> GameBoardOrder = ["pegi", "esrb", "usk", "oflc"];

    private static readonly HashSet<string> Pegi = ["3", "7", "12", "16", "18"];
    private static readonly HashSet<string> Usk = ["0", "6", "12", "16", "18"];
    private static readonly Dictionary<string, string> Esrb = new(StringComparer.OrdinalIgnoreCase)
    {
        ["e"] = "E", ["ec"] = "EC", ["e10"] = "E10+", ["e10+"] = "E10+", ["t"] = "T", ["m"] = "M", ["ao"] = "AO",
    };
    private static readonly Dictionary<string, string> Acb = new(StringComparer.OrdinalIgnoreCase)
    {
        ["g"] = "G", ["pg"] = "PG", ["m"] = "M", ["ma15"] = "MA 15+", ["ma15+"] = "MA 15+", ["r18"] = "R 18+", ["r18+"] = "R 18+",
    };

    /// <summary>One board's rating as a store wrote it ("pegi", "16"), or null when it is not a rating that board gives.</summary>
    public static AgeRating? FromBoard(string board, string? value)
    {
        string v = (value ?? "").Trim();
        if (v.Length == 0) return null;
        return board.ToLowerInvariant() switch
        {
            "pegi" => Pegi.Contains(v) ? new AgeRating("PEGI", v) : null,
            "usk" => Usk.Contains(v) ? new AgeRating("USK", v) : null,
            "esrb" => Esrb.TryGetValue(v, out var e) ? new AgeRating("ESRB", e) : null,
            "oflc" or "acb" => Acb.TryGetValue(v.Replace(" ", "", StringComparison.Ordinal), out var a) ? new AgeRating("ACB", a) : null,
            _ => null,
        };
    }

    /// <summary>The preferred board's rating among those given (board, value), else a plain minimum age above zero, else null.</summary>
    public static AgeRating? PickForGame(IReadOnlyDictionary<string, string?> boards, string? requiredAge)
    {
        var byBoard = new Dictionary<string, string?>(boards, StringComparer.OrdinalIgnoreCase);
        foreach (var board in GameBoardOrder)
            if (byBoard.TryGetValue(board, out var value) && FromBoard(board, value) is { } rating) return rating;
        if (int.TryParse(requiredAge, NumberStyles.Integer, CultureInfo.InvariantCulture, out int age) && age is > 0 and <= 21)
            return new AgeRating(AgeRating.MinimumAge, age.ToString(CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>
    /// A film or show certification for one country ("GB", "15"): kept as written, trimmed;
    /// empty, "NR" (not rated) and over-long values are dropped.
    /// </summary>
    public static AgeRating? Certification(string country, string? value)
    {
        string v = (value ?? "").Trim();
        if (v.Length == 0 || v.Length > 8 || string.Equals(v, "NR", StringComparison.OrdinalIgnoreCase)) return null;
        return new AgeRating(country.ToUpperInvariant(), v);
    }
}
