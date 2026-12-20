using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Support;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// What is not working right now that Home should mention without stopping: the background part
/// not answering (the shell's link to it), no internet, media folders that cannot be reached,
/// online details that did not answer, and the library's own problems. Home shows the most
/// important one as its quiet note (<see cref="Note"/>); everything else on the page still
/// works. The inputs are plain functions, so the rule is tested without a shell, a network or a
/// drive; <see cref="Recheck"/> reads them again (the shell does every few seconds).
/// </summary>
public sealed class HomeStatus
{
    /// <summary>How long the link may be down before the note shows (a restart of the background part
    /// is quicker).</summary>
    public static readonly TimeSpan AgentGrace = TimeSpan.FromSeconds(5);

    private readonly Func<DateTime> _utcNow;
    private readonly DateTime _started;
    private DateTime? _downSince;
    private StatusNote? _last;

    /// <param name="agentExpected">The shell should have a link.</param>
    public HomeStatus(bool agentExpected, Func<DateTime> utcNow)
    {
        AgentExpected = agentExpected;
        _utcNow = utcNow;
        _started = utcNow();
    }

    /// <summary>A status with nothing to say (screenshots and tests that do not care).</summary>
    public static HomeStatus None() => new(false, () => DateTime.UtcNow);

    public bool AgentExpected { get; }

    /// <summary>The link to the background part is up now.</summary>
    public bool AgentConnected { get; private set; }

    /// <summary>The PC has a network (System.Net's own answer in the shell).</summary>
    public Func<bool> Online { get; init; } = () => true;

    /// <summary>The media folders from settings that cannot be reached now.</summary>
    public IReadOnlyList<string> UnreachableFolders { get; private set; } = [];

    /// <summary>The last look for online details (TMDB) found the service unreachable.</summary>
    public Func<bool> DetailsUnreachable { get; init; } = () => false;

    /// <summary>Raised when the note to show has changed.</summary>
    public event Action? Changed;

    /// <summary>The link came up or went down (ShellHost.AgentConnectionChanged).</summary>
    public void AgentLink(bool up)
    {
        AgentConnected = up;
        _downSince = up ? null : _utcNow();
        Recheck();
    }

    /// <summary>The folder check's answer (made off the interface thread: a share that is down can
    /// take seconds).</summary>
    public void FoldersChecked(IReadOnlyList<string> unreachable)
    {
        UnreachableFolders = unreachable;
        Recheck();
    }

    /// <summary>Reads the inputs again; raises Changed when the note is not the one shown.</summary>
    public void Recheck()
    {
        var now = Note(null);
        if (now == _last) return;
        _last = now;
        Changed?.Invoke();
    }

    /// <summary>The link is expected and has been down (or never up) for longer than the grace.</summary>
    public bool AgentMissing
    {
        get
        {
            if (!AgentExpected || AgentConnected) return false;
            var since = _downSince ?? _started;
            return _utcNow() - since >= AgentGrace;
        }
    }

    /// <summary>
    /// The one note Home shows, most important first: the background part (going back to the desk
    /// needs it), the library's own problem, folders not connected, no internet, online details
    /// unreachable. Null when everything works.
    /// </summary>
    public StatusNote? Note(GameLibraryState? library)
    {
        if (AgentMissing) return States.AgentNotConnected;
        if (library?.Problem is { } problem && library.Games.Count > 0)
            return problem.Kind == CouchErrorKind.LibraryUnreadable ? States.LibraryUnreadable : States.ScanFailed;
        if (library?.Problem?.Kind == CouchErrorKind.LibraryUnreadable) return States.LibraryUnreadable;
        if (UnreachableFolders.Count > 0) return States.FoldersOffline(UnreachableFolders);
        if (!Online()) return States.Offline;
        if (DetailsUnreachable()) return States.DetailsUnreachable;
        return null;
    }

    /// <summary>
    /// Why a game did not start, in the error screens' words: its program file is gone
    /// (<see cref="CouchErrorKind.GameMissing"/>), or it simply did not open
    /// (<see cref="CouchErrorKind.GameLaunchFailed"/>), or Windows' administrator prompt was
    /// cancelled (<see cref="CouchErrorKind.GameNeedsAdmin"/>). Null when it launched.
    /// </summary>
    public static CouchErrorKind? LaunchProblem(Game game, GameRunResult result, Func<string, bool> fileExists)
    {
        if (result.Launched) return null;
        if (result.AdminDeclined) return CouchErrorKind.GameNeedsAdmin;
        if (game.Launch.Executable is { Length: > 0 } exe && !fileExists(exe)) return CouchErrorKind.GameMissing;
        if (game.Launch.IsEmpty) return CouchErrorKind.GameMissing;
        return CouchErrorKind.GameLaunchFailed;
    }
}
