using System.Net;

namespace Couch.Media.Spotify;

/// <summary>Signing in again is the only way on: the refresh token is spent, revoked or past its six months, or there is none.</summary>
public sealed class SpotifySignedOutException(string message) : Exception(message);

/// <summary>An answer from Spotify that was not a success: its status, and why when it says so ("NO_ACTIVE_DEVICE", "PREMIUM_REQUIRED").</summary>
public sealed class SpotifyHttpException(string message, HttpStatusCode status, string? reason, TimeSpan retryAfter) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string? Reason { get; } = reason;
    public TimeSpan RetryAfter { get; } = retryAfter;
}

public enum SpotifyRepeat { Off, Context, Track }

/// <summary>A speaker Spotify can play on (Spotify Connect). <see cref="Volume"/> is null when it has none to set.</summary>
public sealed record SpotifyDevice(string? Id, string Name, string Type, bool Active, bool Restricted, int? Volume)
{
    public bool IsComputer => string.Equals(Type, "Computer", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What plays on the account now, or is paused: a song, or a podcast's episode with its show as the artist.</summary>
public sealed record SpotifyPlayback(
    string Uri, string Title, string Artist, string? Art, string? ContextUri,
    TimeSpan Progress, TimeSpan Duration, bool Playing, bool Shuffle, SpotifyRepeat Repeat, SpotifyDevice? Device);

public enum SpotifyKind { Track, Album, Playlist, Artist }

/// <summary>Something to play: a song, an album, a playlist or an artist, as a cover shows it.</summary>
public sealed record SpotifyTile(string Uri, string Title, string? Subtitle, string? Art, SpotifyKind Kind, TimeSpan? Length = null)
{
    /// <summary>The id in the address ("spotify:playlist:ID").</summary>
    public string Id => Uri[(Uri.LastIndexOf(':') + 1)..];
}

/// <summary>The shelves of the Music page, kept on disk so they show at once the next time.</summary>
public sealed record SpotifyShelves(IReadOnlyList<SpotifyTile> Playlists, IReadOnlyList<SpotifyTile> Recent, IReadOnlyList<SpotifyTile> Liked)
{
    public static readonly SpotifyShelves Empty = new([], [], []);
    public bool IsEmpty => Playlists.Count == 0 && Recent.Count == 0 && Liked.Count == 0;
}

/// <summary>What a search found, each kind in Spotify's own order.</summary>
public sealed record SpotifyFound(IReadOnlyList<SpotifyTile> Tracks, IReadOnlyList<SpotifyTile> Albums, IReadOnlyList<SpotifyTile> Artists, IReadOnlyList<SpotifyTile> Playlists)
{
    public static readonly SpotifyFound Nothing = new([], [], [], []);
    public bool IsEmpty => Tracks.Count == 0 && Albums.Count == 0 && Artists.Count == 0 && Playlists.Count == 0;
}
