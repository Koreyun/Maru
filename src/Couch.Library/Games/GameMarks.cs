namespace Couch.Library.Games;

/// <summary>
/// How far the person got with a game, set from X on a game (the six common completion
/// states). Stored by name in library.db's game_marks side table, so never rename.
/// </summary>
public enum CompletionStatus
{
    NotPlayed,
    Playing,
    Beaten,
    Completed,
    Abandoned,
    OnHold,
}

/// <summary>
/// What the person says about a game, beyond favourite and hidden: how far they got
/// (<see cref="Completion"/>) and their own rating, 1 to <see cref="GameMarks.MaxRating"/> stars.
/// Either may be unset (null). Kept apart from <see cref="Game"/> in its own side table
/// (Data/SqliteGameMarks), so an older Maru opens the library as before.
/// </summary>
public sealed record GameMark(CompletionStatus? Completion = null, int? Rating = null)
{
    public static readonly GameMark None = new();

    public bool IsEmpty => Completion is null && Rating is null;
}

/// <summary>The rules for completion and rating: words and the effective status.</summary>
public static class GameMarks
{
    /// <summary>The most stars a game can have.</summary>
    public const int MaxRating = 5;

    /// <summary>The statuses in the order the sheet and the filter offer them.</summary>
    public static readonly IReadOnlyList<CompletionStatus> Statuses =
        [CompletionStatus.NotPlayed, CompletionStatus.Playing, CompletionStatus.Beaten, CompletionStatus.Completed, CompletionStatus.Abandoned, CompletionStatus.OnHold];

    /// <summary>The words a person reads: "Not played", "On hold".</summary>
    public static string Name(CompletionStatus status) => status switch
    {
        CompletionStatus.NotPlayed => "Not played",
        CompletionStatus.Playing => "Playing",
        CompletionStatus.Beaten => "Beaten",
        CompletionStatus.Completed => "Completed",
        CompletionStatus.Abandoned => "Abandoned",
        CompletionStatus.OnHold => "On hold",
        _ => status.ToString(),
    };

    /// <summary>A rating inside 1 to <see cref="MaxRating"/>, or null for none (0 or less clears it).</summary>
    public static int? ClampRating(int? stars) => stars is not { } s || s <= 0 ? null : Math.Min(s, MaxRating);

    /// <summary>The mark kept for a game, or <see cref="GameMark.None"/>.</summary>
    public static GameMark Of(IReadOnlyDictionary<string, GameMark>? marks, string gameId) =>
        marks is not null && marks.TryGetValue(gameId, out var m) ? m : GameMark.None;

    /// <summary>
    /// The status the filter goes by: the one the person set, else Not played for a game with no
    /// play time and no last played (so "Not played" finds every untouched game), else none.
    /// </summary>
    public static CompletionStatus? StatusOf(Game game, GameMark mark) =>
        mark.Completion ?? (game.TotalPlayTime <= TimeSpan.Zero && game.LastPlayedUtc is null ? CompletionStatus.NotPlayed : null);
}
