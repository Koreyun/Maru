using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// A couch session acted out on the desk, for testing launches without the TV
///. Everything that
/// would change the screens, HDR, sound, the TV or the desk's windows stays a dry run; only the
/// loading screen and the shell are real, and the loading screen covers the main desk screen
/// only. Allowed only for an isolated test copy: a test instance (MARU_INSTANCE) with its own data
/// folder (MARU_DATA_ROOT), never with --live, so it can never meet the installed Maru's session.
/// </summary>
public static class DeskSimulation
{
    public const string Flag = "--desk-sim";

    public const string ModeLine =
        "mode: DESK SIMULATION - screens, HDR, sound, TV and windows are dry runs (only logged); the loading screen and the shell are real, on the main desk screen";

    /// <summary>Why a desk simulation may not run here, or null when it may.</summary>
    public static string? Refusal(string? instance, string? instanceProblem, string? dataRoot, bool live, string? command)
    {
        if (live) return $"{Flag} never runs with --live: it is a dry run that shows the loading screen and the shell on the desk";
        if (instanceProblem is not null) return instanceProblem;
        if (instance is null) return $"{Flag} needs a test instance ({TestInstance.Variable}=test), so it cannot meet the installed Maru's pipe or session";
        if (string.IsNullOrWhiteSpace(dataRoot)) return $"{Flag} needs its own data folder ({Couch.Core.IO.DataRoot.Variable} set to a scratch folder)";
        if (command is not ("couch" or "curtain" or "desk" or "fixdesk")) return $"{Flag} is for `couch` (and the loading screen it starts), and `desk` and `fixdesk` (the way back, as a dry run), not `{command}`";
        return null;
    }

    /// <summary>The dry-run ports with the real loading screen and frontend.</summary>
    public static SessionPorts Wrap(SessionPorts real, ILogger log) =>
        DryRun.Wrap(real, log) with { Curtain = real.Curtain, Frontend = real.Frontend, PictureAnswer = real.PictureAnswer };
}
