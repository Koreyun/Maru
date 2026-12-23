namespace Couch.Core.Session;

/// <summary>The words of the tray icon, kept here so they can be tested.</summary>
public static class TrayText
{
    /// <summary>The tray menu, top to bottom (plain words; VisibleWordingTests reads them).</summary>
    public const string Open = $"Open {Brand.AppName}";
    public const string Settings = "Settings…";
    public const string CheckForUpdates = "Check for updates";
    public const string Quit = "Quit";

    /// <summary>
    /// The manual way between the TV and the desk, by mouse, for when the controller or the
    /// keyboard shortcut fails: TV mode starts couch mode; Desk mode leaves it and puts the desk back.
    /// </summary>
    public const string TvMode = "TV mode";
    public const string DeskMode = "Desk mode";

    /// <summary>A small Help submenu: a new report on the project page, and the logs folder.</summary>
    public const string Help = "Help";
    public const string Report = Support.ProblemReport.Title + "…";
    public const string OpenLogs = "Open logs";

    /// <summary>Every item the menu can show, in its order (the video player item comes from VideoPlayerGuide).</summary>
    public static readonly IReadOnlyList<string> MenuItems =
        [Open, Settings, CheckForUpdates, TvMode, DeskMode, Support.VideoPlayerGuide.TrayItem, Help, Report, OpenLogs, Quit];

    /// <summary>Windows cuts a tray tooltip at 127 characters.</summary>
    public const int MaxTooltip = 127;

    /// <summary>Where things stand: "Maru: at the desk", "Maru: on the TV", plus "(dry run)" and the shortcut.</summary>
    public static string Tooltip(bool couch, bool live, string hotkey)
    {
        string text = Brand.AppName + ": " + (couch ? "on the TV" : "at the desk") + (live ? "" : " (dry run)");
        if (hotkey.Length > 0) text += $"\n{hotkey} switches";
        return text.Length > MaxTooltip ? text[..MaxTooltip] : text;
    }

    // ---- desk safety ----

    /// <summary>Quit during couch mode (QuitRule): the question, and what Yes does.</summary>
    public const string QuitQuestionTitle = "Leave couch mode and quit?";
    public const string QuitQuestionText = $"{Brand.AppName} is on the TV. Yes puts your desk back exactly as it was, then quits. No keeps {Brand.AppName} running.";

    /// <summary>Yes was chosen, but the desk did not come back (the state still says couch): the tray stays.</summary>
    public const string QuitNotDoneTitle = "Still on the TV";
    public const string QuitNotDoneText = $"The desk did not come back, so {Brand.AppName} keeps running. Try Desk mode, or open the logs.";

    /// <summary>The controller watcher failed too often (WatcherSupervisor gave up): the tooltip and a notification.</summary>
    public const string WatcherStoppedTooltip = $"{Brand.AppName}: controller watching stopped, see logs";
    public const string WatcherStoppedTitle = "Controller watching stopped";
    public const string WatcherStoppedText = $"Switching on the controller does not start couch mode right now. TV mode and Desk mode still work. Quit and start {Brand.AppName} again, or open the logs.";

    /// <summary>Nobody answered "Can you see this?" on a new TV (PictureCheck).</summary>
    public const string NobodyAnsweredTitle = "The desk is back";
    public const string NobodyAnsweredText = "Nobody answered on the TV. Check that it shows this PC's input, then choose TV mode again.";

    /// <summary>On start, a session that never finished leaving (RecoveryRule): put back by itself, or offered.</summary>
    public const string RecoveredTitle = "Your desk is back";
    public const string RecoveredText = $"{Brand.AppName} stopped while on the TV, so it put your desk back as it was.";
    public const string RecoverOfferTitle = $"{Brand.AppName} stopped while on the TV";
    public const string RecoverOfferText = "Put the desk back? Click here to put the screens, sound and windows back as they were.";

    /// <summary>Something in the tray failed and was caught (Application.ThreadException): it carries on.</summary>
    public const string TrayErrorTitle = "Something went wrong";
    public const string TrayErrorText = $"{Brand.AppName} carries on. A crash report is in the logs (Help, Open logs).";
}
