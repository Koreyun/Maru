using System;
using Couch.Core.Ipc;

namespace Couch.Shell.Host;

/// <summary>
/// The game the shell has told the agent about (GameStarted sent, GameEnded not yet), so a new
/// link can tell it again. The Play controller's Current alone is not enough: it is set before
/// GameStarted goes (the loading screen, the title profile) and cleared only after GameEnded has
/// gone, so telling the agent from it alone could start a game the agent then never hears end
/// (music held paused, View kept from mouse mode). A web app too: the agent turns the controller
/// into YouTube's keys only while it knows the app runs. It is sent as told again
/// (GameStarted.Again), so the agent does not pause the browser's own sound as "music".
/// </summary>
public sealed class GameAnnouncement
{
    private readonly object _gate = new();
    private string? _told;

    /// <summary>Every message the shell sends to the agent passes here, sent or not.</summary>
    public void Sent(IpcMessage message)
    {
        lock (_gate)
        {
            if (message is GameStarted s) _told = s.GameId;
            else if (message is GameEnded e && string.Equals(_told, e.GameId, StringComparison.Ordinal)) _told = null;
        }
    }

    /// <summary>The game to tell a new link about: the one told and still running, else null.</summary>
    public string? ToRetell(string? runningId)
    {
        lock (_gate)
        {
            return _told is not null && string.Equals(_told, runningId, StringComparison.Ordinal) ? _told : null;
        }
    }
}
