namespace Couch.Media.Plex;

/// <summary>
/// Who Maru is to plex.tv and to a Plex server: the X-Plex-* headers every request carries.
/// <see cref="ClientId"/> is this PC's own lasting id (kept beside the sign-in, PlexSignIn), so
/// plex.tv lists Maru once under the account's authorised devices, however often it signs in.
/// </summary>
public sealed record PlexIdentity(string ClientId, string Version)
{
    public const string Product = Couch.Core.Brand.AppName;

    /// <summary>The headers for a request; the token, when given, as X-Plex-Token (never in the address, so never in a log line).</summary>
    public IEnumerable<KeyValuePair<string, string>> Headers(string? token = null)
    {
        yield return new("X-Plex-Product", Product);
        yield return new("X-Plex-Version", Version);
        yield return new("X-Plex-Client-Identifier", ClientId);
        yield return new("X-Plex-Platform", "Windows");
        yield return new("X-Plex-Device", "PC");
        // Only the product's name: the PC's own name is not sent to plex.tv.
        yield return new("X-Plex-Device-Name", Product);
        yield return new("Accept", "application/json");
        if (!string.IsNullOrEmpty(token)) yield return new("X-Plex-Token", token);
    }
}

/// <summary>A sign-in code from plex.tv (<see cref="PlexAccountClient.CreatePinAsync"/>): the four letters typed at plex.tv/link.</summary>
public sealed record PlexPin(long Id, string Code, DateTime? ExpiresUtc)
{
    /// <summary>How long the code lasts from when it was given, by plex.tv's clock alone, when it says.</summary>
    public TimeSpan? Lifetime { get; init; }

    /// <summary>The code with its end by this PC's clock: one that runs ahead of plex.tv's called every new code a dead one.</summary>
    public PlexPin GivenAt(DateTime utcNow) => Lifetime is { } l ? this with { ExpiresUtc = utcNow + l } : this;

    /// <summary>Where the code is typed, on a phone or a computer.</summary>
    public const string LinkPage = "plex.tv/link";
}

/// <summary>One way to reach a server: its address, and whether it is on this network or Plex's relay.</summary>
public sealed record PlexConnection(Uri Uri, bool Local, bool Relay, bool IPv6)
{
    /// <summary>
    /// The order connections are preferred in: this network first (fastest, no upload limit),
    /// then the server's own address over the internet, then Plex's relay (slow, capped by Plex).
    /// IPv6 after IPv4 of the same kind.
    /// </summary>
    public int Rank => (Relay ? 20 : Local ? 0 : 10) + (IPv6 ? 1 : 0) + (Uri.Scheme == Uri.UriSchemeHttps ? 0 : 2);
}

/// <summary>
/// A Plex Media Server the account can use: its own, or one shared with it (<see cref="Owned"/>
/// false). A shared server has its own <see cref="AccessToken"/>, not the account's. The token is
/// kept out of <see cref="ToString"/>, so a server written to the log never carries it.
/// </summary>
public sealed class PlexServer(string name, string machineId, bool owned, string? ownerName, string accessToken, IReadOnlyList<PlexConnection> connections)
{
    public string Name { get; } = name;
    public string MachineId { get; } = machineId;
    public bool Owned { get; } = owned;

    /// <summary>Whose server it is, when plex.tv says, else null.</summary>
    public string? OwnerName { get; } = ownerName;

    public string AccessToken { get; } = accessToken;
    public IReadOnlyList<PlexConnection> Connections { get; } = connections;

    public override string ToString() => $"{Name} ({(Owned ? "own" : "shared")}, {Connections.Count} address(es))";
}

/// <summary>A library on a server: films ("movie") or shows ("show"); music and photos are left out.</summary>
public sealed record PlexSection(string Key, string Type, string Title)
{
    public bool IsFilms => Type == "movie";
    public bool IsShows => Type == "show";
}

/// <summary>One file of a film or episode: what the server streams at <see cref="Key"/>.</summary>
public sealed record PlexPart(long Id, string Key, long Size, string? File)
{
    /// <summary>How long this file is, when the server says.</summary>
    public long? DurationMs { get; init; }
}

/// <summary>A subtitle file the server keeps beside a video (its path on the server, e.g. /library/streams/123).</summary>
public sealed record PlexSubtitle(string Key, string? Language, string? Title, string? Codec, bool Forced);

/// <summary>
/// A film, show, season or episode as the server lists it. Times are the server's: milliseconds
/// for <see cref="DurationMs"/> and <see cref="ViewOffsetMs"/>, Unix seconds for the dates.
/// </summary>
public sealed record PlexItem(string RatingKey, string Type, string Title)
{
    public int? Year { get; init; }
    public string? Summary { get; init; }
    public string? Thumb { get; init; }
    public string? Art { get; init; }
    public long? DurationMs { get; init; }
    public long? ViewOffsetMs { get; init; }
    public int ViewCount { get; init; }
    public long? LastViewedAt { get; init; }
    public long? AddedAt { get; init; }
    public string? ContentRating { get; init; }

    /// <summary>IMDb's score, when that is the one the server shows; another site's score is not kept.</summary>
    public double? ImdbRating { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Cast { get; init; } = [];

    /// <summary>The film's or show's TMDB id, from its Guid list (tmdb://…; asked for with includeGuids), when the server has matched it.</summary>
    public int? TmdbId { get; init; }

    /// <summary>The film's or show's IMDb id (imdb://…), from the same list.</summary>
    public string? ImdbId { get; init; }

    /// <summary>An episode's show, or a season's show.</summary>
    public string? GrandparentRatingKey { get; init; }
    public string? ParentRatingKey { get; init; }

    /// <summary>An episode's season number (parentIndex), or a season's own number for a season.</summary>
    public int? ParentIndex { get; init; }

    /// <summary>An episode's number in its season, or a season's number.</summary>
    public int? Index { get; init; }

    public DateOnly? Aired { get; init; }

    /// <summary>The files of each version, in order: one version usually, each with one part.</summary>
    public IReadOnlyList<IReadOnlyList<PlexPart>> Versions { get; init; } = [];

    /// <summary>The picture's size by name ("4k", "1080"), of the first version, when the server says.</summary>
    public string? VideoResolution { get; init; }
}
