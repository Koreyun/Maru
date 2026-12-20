namespace Couch.Library.Data;

/// <summary>
/// Every play session the library holds. Its
/// own interface, as <see cref="IGameCollections"/>, so a library without it (a test fake) simply
/// has no stats. The sessions are library.db's plays table, written by the exit tracker
/// (GameRunner) when a game Maru launched ends; nothing new is stored for games.
/// </summary>
public interface IPlayHistory
{
    /// <summary>Every session, oldest first.</summary>
    IReadOnlyList<PlaySession> AllSessions();
}
