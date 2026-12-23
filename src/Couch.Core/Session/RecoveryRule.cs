using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Core.Session;

/// <summary>
/// The steps of CouchSession.Enter that change something, by the names saved in
/// CouchState.EnterSteps. Each is marked as it starts, so a crash in the middle of one is undone
/// too; undoing a step that had not really happened yet puts back what was already there.
/// </summary>
public static class EnterStep
{
    public const string Tv = "tv";
    public const string LoadingScreen = "loading-screen";
    public const string DeskSound = "desk-sound";
    public const string Windows = "windows";

    /// <summary>The desktop's icons remembered (RestoreIconsAndPointer); undone from icons.json.</summary>
    public const string Icons = "icons";
    public const string Displays = "displays";
    public const string Animations = "animations";
    public const string Couch = "couch";
    public const string Frontend = "frontend";

    /// <summary>Notification banners off (DoNotDisturbInCouchMode); undone from CouchState.SavedDoNotDisturb.</summary>
    public const string DoNotDisturb = "do-not-disturb";

    /// <summary>Windows Update's active hours moved (HoldUpdateRestartsInCouchMode); undone from CouchState.SavedActiveHours.</summary>
    public const string UpdateHold = "update-hold";

    /// <summary>Other programs' taskbar flashes stopped (StopTaskbarFlashesInCouchMode); undone by no longer watching.</summary>
    public const string TaskbarFlashes = "taskbar-flashes";

    /// <summary>Windows' Auto HDR turned on (AutoHdrInCouchMode); undone from CouchState.SavedAutoHdr.</summary>
    public const string AutoHdr = "auto-hdr";

    /// <summary>
    /// Every step in the order Enter takes them (the frontend not started held). The quiet steps come
    /// after the frontend is told to show: nobody sees them, and they took about a second the shell's
    /// window waited for. The animations stay before it (its first show would zoom on the TV).
    /// </summary>
    public static readonly IReadOnlyList<string> InOrder = [Tv, LoadingScreen, DeskSound, Windows, Icons, Displays, Animations, Couch, Frontend, DoNotDisturb, UpdateHold, TaskbarFlashes, AutoHdr];
}

/// <summary>What a start finds in state.json.</summary>
public enum RecoveryKind
{
    /// <summary>At the desk, or a session that its own agent is still running.</summary>
    None,
    /// <summary>Couch mode was on and never left (the agent was killed, crashed or the power went).</summary>
    LeftInCouch,
    /// <summary>Enter was halfway: some steps ran and it never finished or rolled back.</summary>
    LeftEntering,
}

/// <summary>What to do about it.</summary>
public enum RecoveryAction
{
    Nothing,
    /// <summary>RecoverDeskOnStart is on: put the desk back now, logged.</summary>
    Restore,
    /// <summary>RecoverDeskOnStart is off: offer it (the tray's notification), change nothing.</summary>
    Offer,
}

public sealed record RecoveryCheck(RecoveryKind Kind, string Line)
{
    public bool Needed => Kind != RecoveryKind.None;
}

/// <summary>
/// Desk safety on start: if state.json shows a session that did not
/// finish leaving, and the agent that ran it is gone, the desk is put back from what was saved
/// before couch mode (the desk snapshot, the window list, the sound devices and the animation
/// setting in the state). The same restore the fixdesk command runs; made automatic by the
/// setting RecoverDeskOnStart. Pure rules: the caller says whether the session's agent still runs.
/// </summary>
public static class RecoveryRule
{
    /// <summary>
    /// Could the agent that ran this session still be running? It recorded its process ID and
    /// Windows' start time; another boot, no ID, or this very process mean no. Only then is
    /// <paramref name="isAgentRunning"/> asked (an agent process with that ID).
    /// </summary>
    public static bool OwnerMayBeAlive(CouchState s, int currentPid, DateTime bootUtc, Func<int, bool> isAgentRunning)
    {
        if (s.SessionPid <= 0 || s.SessionPid == currentPid) return false;
        if (s.SessionBootTicks > 0 && !DisplaySwitcher.SameBoot(new DateTime(s.SessionBootTicks, DateTimeKind.Utc), bootUtc)) return false;
        try { return isAgentRunning(s.SessionPid); }
        catch { return false; }
    }

    public static RecoveryCheck Check(CouchState s, bool ownerAlive)
    {
        if (!s.Couch && !s.Entering) return new(RecoveryKind.None, "recovery: at the desk; nothing to put back");
        string who = s.SessionPid > 0 ? $"agent pid {s.SessionPid}" : "an agent from before this version";
        if (ownerAlive)
            return new(RecoveryKind.None, $"recovery: a session is on, run by {who}, which is still running; left to it");
        if (s.Entering)
            return new(RecoveryKind.LeftEntering,
                $"recovery: couch mode was being entered by {who}, which is gone; steps begun: [{string.Join(", ", s.EnterSteps)}]");
        return new(RecoveryKind.LeftInCouch, $"recovery: couch mode was left on by {who}, which is gone");
    }

    public static RecoveryAction Decide(RecoveryCheck check, bool recoverDeskOnStart) =>
        !check.Needed ? RecoveryAction.Nothing : recoverDeskOnStart ? RecoveryAction.Restore : RecoveryAction.Offer;

    /// <summary>
    /// What the restore will do, in order, from what was saved: one line each, logged before it
    /// runs ("recovery: would restore ..."), so a dry run can be checked against the snapshot.
    /// </summary>
    public static IReadOnlyList<string> Plan(RecoveryCheck check, CouchState s, CouchSettings settings, SessionFiles files, IFileSystem fs)
    {
        var lines = new List<string>();
        if (!check.Needed) return lines;
        IEnumerable<string> steps = check.Kind == RecoveryKind.LeftInCouch
            ? [EnterStep.Tv, EnterStep.Frontend, EnterStep.Displays, EnterStep.Windows, EnterStep.Icons, EnterStep.DeskSound, EnterStep.Animations,
               EnterStep.DoNotDisturb, EnterStep.UpdateHold, EnterStep.TaskbarFlashes, EnterStep.AutoHdr, EnterStep.Couch, EnterStep.LoadingScreen]
            : s.EnterSteps.Reverse();
        // A film had switched the TV's refresh rate (P8): put back while the TV is still a screen,
        // before the desk arrangement (leaving), or first (a rollback), as CouchSession does.
        // Then a title's own picture and sound, right after the film's rate.
        string? refresh = Couch.Core.Displays.RefreshRateSwitcher.PlanLine(fs, files.RefreshRate);
        string? title = Couch.Core.Profiles.TitleProfileSwitcher.PlanLine(fs, files.TitleProfile);
        void TvLines()
        {
            if (refresh is not null) lines.Add("recovery: would restore " + refresh);
            if (title is not null) lines.Add("recovery: would restore " + title);
            refresh = title = null;
        }
        if (check.Kind == RecoveryKind.LeftEntering) TvLines();
        foreach (var step in steps)
        {
            if (step == EnterStep.Displays) TvLines();
            string? line = PlanLine(step, s, settings, files, fs);
            if (line is not null) lines.Add("recovery: would restore " + line);
        }
        TvLines();
        lines.Add("recovery: would restore the state: desk");
        return lines;
    }

    private static string? PlanLine(string step, CouchState s, CouchSettings settings, SessionFiles files, IFileSystem fs) => step switch
    {
        EnterStep.Tv => settings.TvControl && !string.Equals(settings.TvOnExit, "none", StringComparison.OrdinalIgnoreCase)
            ? $"the TV: {settings.TvOnExit} (TvOnExit)" : null,
        EnterStep.Frontend => string.Equals(settings.Frontend, "none", StringComparison.OrdinalIgnoreCase) ? null : $"the {settings.Frontend} frontend: closed",
        EnterStep.Displays => DisplaysLine(settings, files, fs),
        EnterStep.Windows => settings.RestoreWindowPositions && fs.FileExists(files.Windows)
            ? $"window positions: {Count(fs.ReadAllText(files.Windows))} from {Path.GetFileName(files.Windows)}" : "window positions: none saved",
        EnterStep.Icons => settings.RestoreIconsAndPointer && fs.FileExists(files.Icons) ? $"the desktop's icons: from {Path.GetFileName(files.Icons)}" : null,
        EnterStep.DeskSound => s.SavedAudioId.Length == 0 && s.SavedCommsAudioId.Length == 0 ? "the sound devices: none saved, left as they are"
            : $"the sound device {Dash(s.SavedAudioId)}, communications {Dash(s.SavedCommsAudioId)}",
        EnterStep.Animations => s.SavedMinAnimate >= 0 ? $"window animations: {s.SavedMinAnimate} (as before couch mode)" : "window animations: none saved, left as they are",
        EnterStep.LoadingScreen => settings.ShowSplash ? "the loading screen: ended" : null,
        EnterStep.DoNotDisturb => s.SavedDoNotDisturb.Length > 0
            ? $"notifications: {SavedValues.Describe(s.SavedDoNotDisturb)} (as before couch mode, DoNotDisturbInCouchMode)"
            : settings.DoNotDisturbInCouchMode ? "notifications: none saved, left as they are" : null,
        EnterStep.UpdateHold => s.SavedActiveHours.Length > 0
            ? $"Windows Update's active hours: {SavedValues.Describe(s.SavedActiveHours)} (as before couch mode, HoldUpdateRestartsInCouchMode)"
            : settings.HoldUpdateRestartsInCouchMode ? "Windows Update's active hours: none saved, left as they are" : null,
        EnterStep.TaskbarFlashes => settings.StopTaskbarFlashesInCouchMode || s.EnterSteps.Contains(EnterStep.TaskbarFlashes)
            ? "taskbar flashes: nothing to put back (they were only watched while couch mode ran)" : null,
        EnterStep.AutoHdr => s.SavedAutoHdr.Length > 0
            ? $"Auto HDR: {SavedValues.Describe(s.SavedAutoHdr)} (as before couch mode, AutoHdrInCouchMode)"
            : settings.AutoHdrInCouchMode ? "Auto HDR: none saved, left as it is" : null,
        _ => null,
    };

    private static string DisplaysLine(CouchSettings settings, SessionFiles files, IFileSystem fs)
    {
        string mode = settings.CouchDisplay;
        if (string.Equals(mode, "none", StringComparison.OrdinalIgnoreCase)) return "the screens: left alone (CouchDisplay none)";
        if (!string.Equals(mode, "tv", StringComparison.OrdinalIgnoreCase)) return $"the screens: the desk's {mode} arrangement";
        string hdr = settings.RefreshHdrOnReturn ? ", then HDR refreshed (RefreshHdrOnReturn)" : "";
        if (fs.FileExists(files.DeskSnapshot))
            return $"the screens: the desk arrangement captured before couch mode ({Path.GetFileName(files.DeskSnapshot)}, {fs.ReadAllBytes(files.DeskSnapshot).Length} bytes){hdr}";
        return fs.FileExists(files.DeskLayout)
            ? $"the screens: the saved desk layout ({Path.GetFileName(files.DeskLayout)}){hdr}"
            : $"the screens: no saved arrangement; the TV switched off step by step{hdr}";
    }

    private static int Count(string text) => text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Dash(string s) => s.Length == 0 ? "-" : s;
}

/// <summary>What happens when the shell has gone during couch mode.</summary>
public enum ShellExitAction
{
    /// <summary>Not the Maru shell, or it closed normally (exit code 0): back to the desk, as before.</summary>
    Desk,
    /// <summary>It crashed and has restarts left (ShellRestartsAfterCrash): start it again.</summary>
    Restart,
    /// <summary>It crashed again (no restarts left): back to the desk.</summary>
    DeskAfterCrash,
}

/// <summary>
/// The agent noticed the frontend went away during couch mode. The
/// Maru shell that ended with an error (any exit code but 0, which a kill gives too) is started
/// again ShellRestartsAfterCrash times per session (default once); after that, or when it closed
/// normally, the desk comes back. An unknown exit (another frontend, or a shell this agent never
/// saw) keeps the prototype's rule: back to the desk.
/// </summary>
public static class ShellExitRule
{
    public static (ShellExitAction Action, string Line) Decide(bool isMaruShell, int? exitCode, int restartsSoFar, int restartsAllowed)
    {
        if (!isMaruShell || exitCode is null) return (ShellExitAction.Desk, "the frontend closed (no exit code known) -> desk");
        if (exitCode == 0) return (ShellExitAction.Desk, "the shell closed normally (exit code 0) -> desk");
        string crash = $"the shell ended with exit code {exitCode} (a crash or a kill)";
        if (restartsSoFar < restartsAllowed)
            return (ShellExitAction.Restart, $"{crash}; starting it again ({restartsSoFar + 1} of {restartsAllowed}, ShellRestartsAfterCrash)");
        return (ShellExitAction.DeskAfterCrash, restartsAllowed == 0
            ? $"{crash}; ShellRestartsAfterCrash is 0 -> desk"
            : $"{crash} again after {restartsSoFar} restart(s) -> desk");
    }
}
