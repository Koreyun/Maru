namespace Couch.Core.Session;

/// <summary>What the tray does when Quit is chosen.</summary>
public enum QuitStep
{
    /// <summary>At the desk: quit now.</summary>
    QuitNow,
    /// <summary>On the TV (or halfway there): ask "Leave couch mode and quit?" first.</summary>
    AskFirst,
}

/// <summary>
/// Quitting the tray never leaves the TV as the only screen. In couch
/// mode, or while an entry is halfway, the tray asks first; Yes leaves couch mode the normal
/// way (Desk mode) and quits only once the state says desk; No keeps everything running.
/// Windows signing out or shutting down cannot be asked: the desk is put back without a question.
/// </summary>
public static class QuitRule
{
    public static QuitStep OnQuit(CouchState s) => s.Couch || s.Entering ? QuitStep.AskFirst : QuitStep.QuitNow;

    /// <summary>After "leave and quit" ran Desk mode: quit only if the desk really is back.</summary>
    public static bool MayQuitAfterLeaving(CouchState s) => !s.Couch && !s.Entering;

    /// <summary>Windows is signing out or shutting down: does the desk need putting back first?</summary>
    public static bool RestoreBeforeSessionEnds(CouchState s) => s.Couch || s.Entering;
}
