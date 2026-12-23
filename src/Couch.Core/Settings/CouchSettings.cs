namespace Couch.Core.Settings;

/// <summary>
/// Maru's settings (settings.json), one property each, with their defaults. Paths under the
/// user's folder are kept as %LOCALAPPDATA% strings and expanded where they are used. The other
/// parts of this class are in the CouchSettings.*.cs files.
/// </summary>
public sealed partial class CouchSettings
{
    // ---- Displays ----

    /// <summary>How to move the picture to the TV: tv, layout, external, internal, clone, extend, none.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Picture in couch mode", "How the picture moves to the TV. TV only is the usual choice.", Choices = ["tv|TV only", "layout|Saved couch layout", "external|Second screen only (Win+P)", "internal|PC screen only (Win+P)", "clone|Duplicate (Win+P)", "extend|Extend (Win+P)", "none|Leave the screens alone"], Tier = SettingTier.More, WaitsForDesk = true)]
    public string CouchDisplay { get; init; } = "tv";

    /// <summary>Short monitor ID of the TV (from its EDID).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV screen", "Which screen is the TV. Setup finds it for you.", IsScreen = true, Tier = SettingTier.More, WaitsForDesk = true)]
    public string TvMonitorId { get; init; } = "";

    /// <summary>Short monitor IDs of the desk screens; the main desk monitor is listed first.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Desk screens", "The screens at your desk, the main one first. Setup finds them for you.", IsScreen = true, Tier = SettingTier.More, WaitsForDesk = true)]
    public string[] DeskMonitorIds { get; init; } = [];

    /// <summary>Switch off minimize/restore animations during couch mode; the user's own value is put back.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Turn off window animations", "No minimise and restore animations on the TV. Your own setting is put back at the desk.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool DisableWindowAnimationsInCouchMode { get; init; } = true;

    /// <summary>Workaround: switch HDR off and on again on desk monitors when returning to the desk.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Refresh HDR on return", "Workaround: switch HDR off and on again on the desk screens after couch mode, so they are not choppy.", Workaround = true, Tier = SettingTier.Tester, WaitsForDesk = true)]
    public bool RefreshHdrOnReturn { get; init; } = true;

    /// <summary>Is the TV part of the normal desk layout? false = TV is switched off as a display after couch mode.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV is part of the desk", "Off: the TV is switched off as a display after couch mode.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool TvInDeskLayout { get; init; } = false;

    /// <summary>Only used with Win+P presets, if the previous preset could not be read.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Desk fallback", "Only for Win+P modes: what the desk goes back to if the earlier mode could not be read.", Choices = ["extend|Extend", "clone|Duplicate", "internal|PC screen only", "external|Second screen only"], Tier = SettingTier.More, WaitsForDesk = true)]
    public string DeskDisplayFallback { get; init; } = "extend";

    // ---- TV ----

    /// <summary>
    /// Which TV driver to use: lg, androidtv or none. TvControl = false still
    /// switches all TV control off. TV type comes first on its page. Not in the prototype, which only knew Android TV. Like the
    /// built-in adb client, lg is chosen in settings.json until setup's TV step knows it.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV type", $"Which kind of TV {Couch.Core.Brand.AppName} wakes and switches to this PC. None: the TV is left alone.", Choices = ["androidtv|Android TV", "lg|LG (webOS)", "none|None"])]
    public string TvBrand { get; init; } = "androidtv";

    /// <summary>Control the Android TV over the network (needs one-time setup).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Control the TV", "Wake the TV and switch it to this PC over the network. Shown as TV type: None turns it off.", Tier = SettingTier.More, NoLongerShown = true)]
    public bool TvControl { get; init; } = true;

    /// <summary>Which HDMI input on the TV the PC is plugged into (1-4).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV input", "Which HDMI input on the TV this PC is plugged into.", Min = 1, Max = 4)]
    public int TvHdmiPort { get; init; } = 1;

    /// <summary>
    /// LG only: the input this PC is on, as webOS names it. HDMI_1: the LG's EDID gives this PC
    /// the HDMI physical address 1.0.0.0, that is HDMI 1 (TvHdmiPort is the Android TV's).
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV input", "Which HDMI input on the TV this PC is plugged into.", Choices = ["HDMI_1|HDMI 1", "HDMI_2|HDMI 2", "HDMI_3|HDMI 3", "HDMI_4|HDMI 4"])]
    public string TvWebOsInputId { get; init; } = "HDMI_1";

    /// <summary>What the TV does when couch mode ends: home, sleep or none.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "When couch mode ends", "What the TV does when couch mode ends.", Choices = ["home|Go to the home screen", "sleep|Go to sleep", "none|Nothing"])]
    public string TvOnExit { get; init; } = "home";

    /// <summary>Shell command that switches the TV to the PC's input ('' = the standard Android HDMI key). Some TVs need their own, a Hisense among them.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV input switch", "How the TV is told to switch to this PC. Empty: the standard HDMI key.", EmptyText = "Standard HDMI key", IsCommand = true, Tier = SettingTier.More)]
    public string TvInputShellCommand { get; init; } =
        "";

    /// <summary>
    /// Workaround: from standby this TV ignores the first input request, so ask again 6 s later
    /// when it was asleep. false = ask once.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Ask twice from standby", $"Workaround: from standby the TV ignores the first input request, so {Couch.Core.Brand.AppName} asks again 6 s later.", Workaround = true, Tier = SettingTier.Tester)]
    public bool TvResendInputFromStandby { get; init; } = true;

    /// <summary>Path to adb.exe.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "TV connection tool", "Where Google's Android tool is, when the TV is reached through it.", IsPath = true, IsProgram = true, Tier = SettingTier.More)]
    public string AdbPath { get; init; } = @"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe";

    /// <summary>LG only: the app the TV opens for "home screen" (TvOnExit = home).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "LG home screen app", "LG TVs: the app the TV shows as its home screen when couch mode ends.", Tier = SettingTier.More)]
    public string TvWebOsHomeAppId { get; init; } = "com.webos.app.home";

    /// <summary>LG only: how long to keep trying to reach the TV after the Wake-on-LAN packet.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "LG wake time", "LG TVs: how long to wait for the TV to wake up before giving up.", Min = 5, Max = 60, Tier = SettingTier.More)]
    public int TvWebOsWakeSeconds { get; init; } = 20;

    /// <summary>
    /// How an Android TV is reached: adb.exe (Google's program) or builtin
    /// (Maru speaks the adb protocol itself, so adb.exe need not be installed).
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Connection", $"Google's Android tool, or built in: {Couch.Core.Brand.AppName} talks to the TV itself.", Choices = ["adb.exe|Google's Android tool", "builtin|Built in"], RequiresRestart = true, Tier = SettingTier.Tester)]
    public string TvAdbClient { get; init; } = "adb.exe";

    /// <summary>
    /// builtin only: sign in to the TV with the Android SDK's own key (%USERPROFILE%\.android\adbkey)
    /// instead of Couch's (%LOCALAPPDATA%\Maru\adbkey). The TV already trusts the SDK key if
    /// adb.exe was allowed, so no new prompt appears; but Couch then shares a key with every
    /// other adb tool on this PC. Couch never writes to that folder.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Sign in as Google's Android tool", "Built-in connection only: use the permission the TV already gave Google's Android tool, so the TV asks nothing new.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool TvAdbUseSdkKey { get; init; } = false;

    // ---- Windows on the desk ----

    /// <summary>Remember every desk window's position before couch mode and put it back afterwards.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Put windows back", "Remember where every desk window was and put it back after couch mode.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool RestoreWindowPositions { get; init; } = true;

    /// <summary>
    /// Remember where the desktop's icons and the mouse pointer are before couch mode, and put them back
    /// afterwards (IconKeeper): Windows moves the icons of a screen that goes away, and does not always
    /// move them back. Off: the icons are left to Windows, and the pointer goes to the middle.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Put icons and pointer back", "Remember where the desktop icons and the mouse pointer were, and put them back after couch mode.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool RestoreIconsAndPointer { get; init; } = true;

    /// <summary>
    /// Workaround: a window that changes its DPI late shrinks to a third after it was put back,
    /// or minimizes. This long after putting windows back they are read again, and any that moved
    /// is put back once more (logged before and after). 0: off.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Check windows again after", "Workaround: some apps shrink or minimize a moment after they are put back (a late change of scaling). Look again this long after and put back any that moved.", Min = 0, Max = 15, Unit = "s", Workaround = true, Tier = SettingTier.Tester, WaitsForDesk = true)]
    public int WindowRecheckSeconds { get; init; } = 3;

    // ---- Controller and idle ----

    /// <summary>Part of the HID hardware id of the controller that means "couch" ('' = any controller).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Controller", "The controller that starts couch mode. Empty: any controller.", EmptyText = "Any controller", IsController = true, Tier = SettingTier.More)]
    public string ControllerHardwareId { get; init; } = "";

    /// <summary>
    /// Holding CouchButtons for two seconds starts couch mode from the desk, also when the keyboard or
    /// mouse was used within CouchIdleSeconds, where a controller that only connects is ignored.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Start with buttons", $"Hold the controller buttons below for 2 seconds to open {Couch.Core.Brand.AppName} on the TV, even while the PC is in use.", Tier = SettingTier.More)]
    public bool CouchChord { get; init; } = true;

    /// <summary>The buttons for CouchChord (PadCombo).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Buttons that start it", $"Which buttons open {Couch.Core.Brand.AppName} on the TV. The Xbox button alone needs one press; Windows can open its Game Bar with it too. View and Menu are Create and Options on PlayStation, minus and plus on Switch.", IsPadCombo = true, Tier = SettingTier.More)]
    public string CouchButtons { get; init; } = "View+Menu";

    /// <summary>Seconds without keyboard/mouse before the desk counts as idle (0 = screen-off time minus 5).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Desk idle after", "How long without keyboard or mouse before the desk counts as idle. 0: the screen-off time minus 5 s.", Min = 0, Max = 3600, Step = 5, Unit = "s", Tier = SettingTier.More)]
    public int CouchIdleSeconds { get; init; } = 20;

    /// <summary>After couch mode starts, keyboard/mouse only means "back at the desk" after this many seconds.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Desk grace period", "After couch mode starts, keyboard or mouse only means you are back at the desk after this long.", Min = 10, Max = 600, Step = 10, Unit = "s", Tier = SettingTier.More)]
    public int DeskReturnGraceSeconds { get; init; } = 90;

    /// <summary>How long after wake to wait for the controller to reconnect before deciding "desk".</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Wait for the controller", "After the PC wakes, how long to wait for the controller to reconnect.", Min = 0, Max = 120, Unit = "s", Tier = SettingTier.More)]
    public int ControllerWaitSeconds { get; init; } = 15;

    /// <summary>
    /// Holding QuickMenuButtons opens the quick menu over whatever is in front: Maru, a film, a game
    /// or a web app. false = off.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Quick menu with buttons", "Hold the quick menu's buttons to open it anywhere, over a game or a web app too.", Tier = SettingTier.Tester)]
    public bool QuickMenuChord { get; init; } = true;

    /// <summary>The buttons for QuickMenuChord (PadCombo).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Quick menu buttons", "Which buttons open the quick menu anywhere, over a game or a web app too.", IsPadCombo = true, Tier = SettingTier.More)]
    public string QuickMenuButtons { get; init; } = "View+Menu";

    /// <summary>Held for two seconds in couch mode, these buttons go back to the desk (PadCombo). Empty: none do.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Exit to desktop buttons", "Hold these for 2 seconds, in a game too, to exit to the desktop. Choose other buttons than the quick menu's.", IsPadCombo = true, EmptyText = "Off", Tier = SettingTier.More)]
    public string DeskButtons { get; init; } = "";

    /// <summary>
    /// Workaround: the public XInputGetState leaves the Xbox button (Guide) out, so where a combination
    /// has it the pad is read through Windows' unnamed XInputGetStateEx. false = the button is not seen.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Read the Xbox button", "Workaround: Windows does not officially tell programs about the Xbox button. Read it another way when one of your button choices uses it.", Workaround = true, Tier = SettingTier.Tester)]
    public bool ReadXboxButton { get; init; } = true;

    /// <summary>How long QuickMenuButtons must be held to open the quick menu, in milliseconds.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Quick menu hold time", "How long the buttons must be held to open the quick menu.", Min = 100, Max = 3000, Step = 100, Unit = "ms", RequiresRestart = true, Tier = SettingTier.More)]
    public int QuickMenuChordHoldMs { get; init; } = 500;

    /// <summary>
    /// Workaround: Windows lets only the program last used move the focus, so the quick menu
    /// taps Alt before it takes the focus from a game or an app (Core AltTap). false = off.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Tap Alt to move focus", "Workaround: Windows lets only the program used last move the focus, so the quick menu taps Alt first.", Workaround = true, RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool QuickMenuTapAltForFocus { get; init; } = true;

    /// <summary>
    /// Workaround: some games minimise as soon as another window has the focus, and the quick menu then stood
    /// over Maru's loading screen (Overcooked, 2026-12-23). The game's last picture is shown behind the menu.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Keep the game's picture behind the quick menu", "Workaround: some games minimise themselves when the quick menu opens. On: what the game was showing stays behind the menu until the game is back.", Workaround = true, Tier = SettingTier.Tester)]
    public bool QuickMenuKeepsGamePicture { get; init; } = true;

    /// <summary>
    /// Keyboard shortcut that switches between the TV and the desk while the tray runs, such as
    /// Win+Alt+C ('' = off). Checked by Couch.Core.Input.Hotkey.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Keyboard shortcut", $"Keys that switch between the TV and the desk while {Couch.Core.Brand.AppName} runs, such as Win+Alt+C. Empty: off.", EmptyText = "Off", Tier = SettingTier.More)]
    public string Hotkey { get; init; } = "Win+Alt+C";

    // ---- Loading screen ----

    /// <summary>Show the loading screen while screens switch over.</summary>
    [SettingInfo(SettingGroup.Look, "Show the loading screen", "Cover the screens while they switch over.", Tier = SettingTier.More)]
    public bool ShowSplash { get; init; } = true;

    /// <summary>
    /// Couch mode remembers the desk's sound devices and window positions while the loading
    /// screen's process starts, and waits for it only
    /// before the screens change. Off: it waits first, as before. Nothing on screen changes order.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Start faster", "Remember the desk while the loading screen opens, instead of after. Off: one after the other, as before.", Tier = SettingTier.Tester)]
    public bool CurtainOverlapsEnter { get; init; } = true;

    /// <summary>
    /// The Maru shell is started as couch mode begins and loads under the loading screen while the
    /// screens switch (2 to 3 s), opening its window only once they are on the TV (or after 10 s
    /// on its own). It used to start after the switch, and Home took another 2 s. The screens,
    /// TV and sound switch exactly as before. Off: started after the switch.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Open Maru while the screens switch", "Maru gets ready while the screens switch to the TV, and shows once they have. Off: it starts after the switch.", Tier = SettingTier.Tester)]
    public bool ShellStartsDuringSwitch { get; init; } = true;

    /// <summary>
    /// While the TV shows Ondol (it asks the link for its shelf), a loading screen waits ready but
    /// unseen: started and drawn once, then asleep (no CPU, nothing on screen) until couch mode
    /// starts, so it comes up without starting a program first (0.9 to 1.4 s on the TV, 5 s cold).
    /// It ends with the agent, or after 30 minutes unused. Live only. Off: started when needed, as before.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Keep the loading screen ready", "While the TV shows its home screen, the loading screen waits ready (unseen, idle), so couch mode starts sooner. Off: it starts when needed.", Tier = SettingTier.Tester)]
    public bool KeepLoadingScreenReady { get; init; } = true;

    [SettingInfo(SettingGroup.Look, "Starting words", "Shown while couch mode starts.", ShownInCapitals = true, Tier = SettingTier.More)]
    public string SplashStartText { get; init; } = "STARTING";
    [SettingInfo(SettingGroup.Look, "Leaving words", "Shown during Exit to desktop.", ShownInCapitals = true, Tier = SettingTier.More)]
    public string SplashLeaveText { get; init; } = "Returning to desk"; // shown as written, in sentence case
    [SettingInfo(SettingGroup.Look, "Loading words", "Shown while a game starts.", ShownInCapitals = true, Tier = SettingTier.More)]
    public string SplashLoadingText { get; init; } = "LOADING";

    /// <summary>Loading tone volume, 0 = silent, 100 = loudest. Off the settings screens: the agent's loading tone went on 2026-11-25, so it changed nothing.</summary>
    [SettingInfo(SettingGroup.Look, "Tone volume", "How loud the loading screen's soft tone is. 0 is silent.", Min = 0, Max = 100, Step = 5, Unit = "%", NoLongerShown = true, Tier = SettingTier.More)]
    public int SplashSoundVolume { get; init; } = 35;

    /// <summary>Hide the desktop and desk apps whenever they would show through during a couch session.</summary>
    [SettingInfo(SettingGroup.Look, "Hide the desk", "Cover the desk and its apps whenever they would show through during couch mode.", Tier = SettingTier.Tester)]
    public bool CoverDesktopInCouchMode { get; init; } = true;

    /// <summary>Seconds a small launcher window stays hidden behind the loading screen.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Launcher reveal delay", "How long a small launcher window stays hidden behind the loading screen.", Min = 0, Max = 60, Unit = "s", Tier = SettingTier.Tester)]
    public int LauncherRevealSeconds { get; init; } = 8;

    /// <summary>Apps that were open before couch mode but must never be hidden (process names without .exe).</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Never hide", "Apps that are never hidden by the loading screen.", ItemNoun = "app|apps", IsProcess = true, Tier = SettingTier.More)]
    public string[] NeverCoverApps { get; init; } =
    [
        "steam", "steamwebhelper", "EpicGamesLauncher", "EADesktop", "EALauncher", "upc",
        "UbisoftConnect", "GalaxyClient", "Battle.net", "RockstarService", "Launcher",
        "GameBar", "GameBarFTServer", "NVIDIA Overlay", "NVIDIA Share", "TextInputHost",
    ];

    // ---- Games and the frontend ----

    /// <summary>Programs launched from the frontend that should be pulled to the front (process names).</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Bring to the front", "Programs started from the library app that open without focus and are pulled to the front.", ItemNoun = "program|programs", IsProcess = true, Tier = SettingTier.More)]
    public string[] BringToFrontApps { get; init; } = [];

    /// <summary>Games that are ended if still running this long after their window closed. Empty = never.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "End lingering games", "Games that are ended if they still run after their window closed.", RequiresRestart = true, ItemNoun = "game|games", IsProcess = true, Tier = SettingTier.More)]
    public string[] EndLingeringGames { get; init; } = [];

    [SettingInfo(SettingGroup.GamesAndApps, "End lingering games after", "How long after the window closes a lingering game is ended.", Min = 0, Max = 300, Step = 5, Unit = "s", RequiresRestart = true, Tier = SettingTier.More)]
    public int EndLingeringAfterSeconds { get; init; } = 10;

    /// <summary>
    /// Workaround for the wait after quitting a game. Every process of the game is waited for anyway;
    /// this is how long the library waits
    /// after the last one has gone before coming back, for a game that had been playing with its
    /// window for at least a minute (a real quit, not a launcher handing over or a game restarting
    /// itself at start-up, which keep the 10 s hand-off). 0 = off: always the 10 s hand-off.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Back after a game", "Workaround: the library comes back this long after a game has fully closed. 0: it waits 10 s every time, in case the game starts again.", Min = 0, Max = 10, Unit = "s", Workaround = true, RequiresRestart = true, Tier = SettingTier.Tester)]
    public int GameEndSettleSeconds { get; init; } = 2;

    /// <summary>
    /// couch (Maru's own TV program, the default; the value keeps the old working name) or none.
    /// If the shell cannot be found, nothing opens (logged; see FrontendChoice). Values older
    /// versions allowed (playnite, steam) are read as couch (SettingsLoader.RetiredFrontends).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Library app", "What opens on the TV in couch mode.", Choices = [$"couch|{Couch.Core.Brand.AppName}", "none|Nothing"], RequiresRestart = true, Tier = SettingTier.More, NoLongerShown = true)]
    public string Frontend { get; init; } = "couch";

    /// <summary>
    /// Only used when Frontend = couch: Maru.exe ('' = next to maru-agent.exe, or the
    /// shell's build folder when run from the source tree).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, $"{Couch.Core.Brand.AppName} TV program", $"Only when {Couch.Core.Brand.AppName} is the library app: where its TV program is. Empty: found automatically.", IsPath = true, IsProgram = true, RequiresRestart = true, EmptyText = "Automatic", Tier = SettingTier.Tester)]
    public string ShellExe { get; init; } = "";

    /// <summary>Put the desk back as soon as the frontend is closed.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Desk when the library app closes", "Exit to desktop as soon as the library app is closed.", Tier = SettingTier.More, NoLongerShown = true)]
    public bool RestoreDeskWhenFrontendCloses { get; init; } = true;

    // ---- Sound ----

    /// <summary>Part of the playback device name to switch to in couch mode ('' = skip).</summary>
    [SettingInfo(SettingGroup.Sound, "Sound in couch mode", "Part of the name of the sound device for the couch. Empty: the sound is not switched.", EmptyText = "Not switched", IsSoundDevice = true, Tier = SettingTier.More)]
    public string CouchAudioDevice { get; init; } = "";

    /// <summary>
    /// Part of the desk playback device's name, used only if a session starts with the couch
    /// device already the default and no desk device has been seen before ('' = none).
    ///
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Desk sound", "Part of the desk device's name, used only if couch mode starts with the TV already the default.", IsSoundDevice = true, Tier = SettingTier.More)]
    public string DeskAudioDevice { get; init; } = "";

    /// <summary>
    /// Workaround: a desk monitor's HDMI sound appears a few seconds after its screen, so on
    /// leaving, a desk sound device that is not there yet is tried again every second for this
    /// long (logged). 0: once, as before.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Wait for the desk sound", "Workaround: on leaving the couch, a desk sound device that is not back yet (a monitor's HDMI sound comes a few seconds after its screen) is tried again for this long.", Min = 0, Max = 30, Unit = "s", Workaround = true, Tier = SettingTier.Tester)]
    public int DeskAudioWaitSeconds { get; init; } = 10;

    /// <summary>
    /// Workaround: entering couch mode waits up to 15 s for the couch sound device to appear, under
    /// the loading screen. Once the list of sound devices has not changed for this long, it stops
    /// waiting (logged with the names there are). A name that matched nothing held the loading
    /// screen over a ready Maru for 15 s at every start. 0: the full 15 s.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Stop waiting for the couch sound", "Workaround: entering the couch stops waiting for the couch sound device once the sound devices have not changed for this long. 0: always wait 15 s.", Min = 0, Max = 15, Unit = "s", Workaround = true, Tier = SettingTier.Tester)]
    public int CouchAudioSettleSeconds { get; init; } = 6;

    /// <summary>
    /// Folders whose sub folders are games installed outside any store, one game per sub
    /// folder (e.g. D:\Games). Only read; nothing in them is changed.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Game folders", "Folders whose sub folders are games installed outside any store, one game each. Only read.", IsPath = true, RequiresRestart = true, ItemNoun = "folder|folders")]
    public string[] GameFolders { get; init; } = [];

    /// <summary>
    /// Ask the Steam store's public pages (no key) for game genres and artwork: Steam games by
    /// their app id, other games by a careful name match. Off: nothing about games goes online
    /// unless a SteamGridDB or IGDB key is set.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Steam store details", "Get game genres and artwork from the Steam store. No account or key needed.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool UseSteamStoreMetadata { get; init; } = true;

    // ---- Films and shows ----

    /// <summary>
    /// Folders scanned (with their subfolders) for films and shows; empty = no media library.
    /// Only ever read.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Media folders", "Folders (and their subfolders) scanned for films and shows.", IsPath = true, RequiresRestart = true, ItemNoun = "folder|folders")]
    public string[] MediaFolders { get; init; } = [];

    /// <summary>
    /// How big subtitles are, as the design system's subtitle sizes (DesignTokens.Subtitles):
    /// small, medium or large. Font, colour and outline always come from the design system.
    ///
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Subtitle size", "How big subtitles are on the TV.", Choices = ["small|Small", "medium|Medium", "large|Large"])]
    public string SubtitleSize { get; init; } = "medium";

    /// <summary>
    /// Whose age ratings films and shows show (TMDB's region, ISO 3166-1): Canada by default
    /// (G, PG, 14A, 18A, R); when TMDB has none for that country, the US one is shown. A
    /// changed country is fetched again from the next library scan.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Rating country", "Whose age ratings films and shows show. Used from the next library scan.",
        Choices = ["CA|Canada", "US|United States", "GB|United Kingdom", "IE|Ireland", "AU|Australia", "NZ|New Zealand", "DE|Germany", "FR|France"], Tier = SettingTier.More)]
    public string RatingCountry { get; init; } = RegionRatingCountry();

    /// <summary>
    /// The rating country a new PC starts with: Windows' region when it is one of the choices,
    /// else the United States (2026-12-20; it was Canada for everyone).
    /// </summary>
    public static string RegionRatingCountry()
    {
        string[] offered = ["CA", "US", "GB", "IE", "AU", "NZ", "DE", "FR"];
        try
        {
            string region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
            return offered.Contains(region, StringComparer.OrdinalIgnoreCase) ? region.ToUpperInvariant() : "US";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return "US"; }
    }

    /// <summary>
    /// Films and shows show IMDb's score, from the list IMDb publishes for personal use: one file,
    /// no key, fetched about once a day while the library has titles to look up. Off: nothing is
    /// asked of IMDb; scores already found stay.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "IMDb scores", "Get film and show scores from IMDb's public list, about once a day. No account or key needed.", Tier = SettingTier.More)]
    public bool UseImdbRatings { get; init; } = true;

    /// <summary>
    /// The older all-devices switch: send Dolby and DTS sound as it is (mpv's audio-spdif) to
    /// whatever sound device is in use, except the TV's own (Couch.Core.Audio.PassthroughRules: a
    /// TV's speakers get PCM). "Sound to a receiver" (AudioPassthroughDevices) sets it per device
    /// and wins for a device it names. Off by default. Used from the next film.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround sound through on every device", "Dolby and DTS go as they are to any sound device but the TV's own. Sound to a receiver sets it per device.", Tier = SettingTier.More)]
    public bool TvAudioPassthrough { get; init; }
    // ---- Sound to a receiver, the TV's volume and RTX Video. Read each time a film opens or a volume button is pressed. ----

    /// <summary>
    /// Per sound device (Windows' endpoint ID), the formats sent to it as they are for a receiver
    /// to decode: "endpoint-id|ac3,eac3,truehd,dts,dts-hd" (Couch.Core.Audio.PassthroughDevices).
    /// Every device starts off (the PC decodes to PCM, which every TV plays). TrueHD and DTS-HD
    /// take the device in exclusive mode (PassthroughExclusiveForHd).
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Sound to a receiver", "Which sound devices get Dolby and DTS sound as it is, for a receiver to decode. Every device starts off.",
        IsPassthroughDevices = true, EmptyText = "Off", ItemNoun = "device|devices", Tier = SettingTier.More)]
    public string[] AudioPassthroughDevices { get; init; } = [];

    /// <summary>
    /// mpv's audio-exclusive while TrueHD or DTS-HD is passed through: Windows (WASAPI) only
    /// sends those to HDMI with the device held by one program. Other sounds are silent meanwhile.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Hold the sound device for lossless sound",
        "Workaround: TrueHD and DTS-HD reach a receiver only while the film holds the sound device alone, so other sounds are silent meanwhile.", Workaround = true, Tier = SettingTier.Tester)]
    public bool PassthroughExclusiveForHd { get; init; } = true;

    /// <summary>
    /// When sound passed through cannot start (mpv says the sound device would not open, or no
    /// sound output is running), the player switches passthrough off for the film and the PC
    /// decodes instead. Off: the film plays on without sound, as mpv leaves it.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Decode when a receiver refuses",
        "Workaround: when sound passed through to a receiver will not start, the film goes on with the PC decoding the sound.", Workaround = true, Tier = SettingTier.Tester)]
    public bool PassthroughFallbackToPcm { get; init; } = true;

    // ---- Surround from several sound devices. Experimental, off by default; read
    // each time a film's sound track is known. ----

    /// <summary>
    /// A film or show with 5.1 or 7.1 sound plays through the surround router: the front device
    /// (a soundbar, as Dolby Digital) plus surround speakers on other devices, lined up by the delays.
    /// Windows' own sound device is never changed: the player sends its sound to the virtual device.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround from several speakers",
        "Experimental, off unless you set it up. Films and shows with 5.1 or 7.1 sound play from the TV or soundbar and speakers beside you, lined up.", Tier = SettingTier.More)]
    public bool SurroundAuto { get; init; }

    /// <summary>
    /// Spotify's stereo is spread over the surround speakers while nothing else needs the sound
    /// (Core Audio/Surround/MusicSpread). Windows is told to send only Spotify's sound to the virtual
    /// device, with the same switch as its Volume mixer, and back again after: a workaround, as that
    /// switch is not documented for apps. Does nothing while SurroundAuto is off.
    /// </summary>
    public bool SurroundMusic => !string.Equals(SurroundUpmix, "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An experiment (2026-12-19): an AI model (DeepFilterNet3, run by ONNX Runtime on the
    /// processor, Core VoiceUpmix) hears the voices in stereo, which then play from the centre while
    /// the rest is spread as before. For Spotify (with SurroundMusic) and for the YouTube tile, whose
    /// sound then goes to every speaker too, its picture held back as long as the sound is late
    /// (SurroundLipSyncMs and the split's own delay; Core TvPage.PictureHoldScript). Off: Spotify is
    /// spread without it and YouTube plays from the TV as before. Does nothing while SurroundAuto is off.
    /// </summary>
    public bool SurroundAiSplit => !string.Equals(SurroundUpmix, "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How SurroundAiSplit upmixes (2026-12-19, "proper live upmixing"): "receiver", the way an AV
    /// receiver's music modes do it (Core SpectralUpmix: each band placed by how the two sides compare,
    /// nothing in two places, 21 ms); or "ai", the AI voice split it replaced (Core VoiceUpmix, 40 ms).
    /// </summary>
    public string SurroundUpmixStyle => string.Equals(SurroundUpmix, "ai", StringComparison.OrdinalIgnoreCase) ? "ai" : "receiver";

    /// <summary>
    /// YouTube and Spotify on every surround speaker, and how: "off" (Spotify and YouTube play as
    /// they would without surround), "receiver" (SurroundUpmixStyle receiver, the default) or "ai"
    /// (the AI voice split). One setting since 2026-12-20, in place of SurroundMusic,
    /// SurroundAiSplit and SurroundUpmixStyle, which are read from here; SettingsLoader reads
    /// those three from an older settings.json.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround: YouTube and Spotify",
        "YouTube and Spotify on every speaker: voices from the centre, the room around you. YouTube's picture waits for the sound.",
        Choices = ["off|Off", "receiver|Like an AV receiver", "ai|AI voice split (experiment)"], Tier = SettingTier.More)]
    public string SurroundUpmix { get; init; } = "receiver";

    /// <summary>The front sound device (part of its Windows name), such as the TV's HDMI device a soundbar sits behind.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: front", "The sound device for the front speakers, such as the TV a soundbar is connected to. Part of its name is enough.", EmptyText = "Not set", Tier = SettingTier.More)]
    public string SurroundFront { get; init; } = "";

    /// <summary>The left surround's sound device; empty: the left surround plays from the front.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: left", "The sound device for the left surround speaker. Empty: it plays from the front.", EmptyText = "From the front", Tier = SettingTier.More)]
    public string SurroundLeft { get; init; } = "";

    /// <summary>The right surround's sound device; empty: the right surround plays from the front.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: right", "The sound device for the right surround speaker. Empty: it plays from the front.", EmptyText = "From the front", Tier = SettingTier.More)]
    public string SurroundRight { get; init; } = "";

    /// <summary>
    /// Left and right are the same sound device: one stereo pair, a speaker each side of the couch.
    /// On when the pair's left speaker stands on the right (a desk pair turned to face the couch).
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround: swap the pair",
        "When one pair of speakers plays both surrounds: turn on if its left speaker stands on your right.", Tier = SettingTier.More)]
    public bool SurroundSwapPair { get; init; }

    /// <summary>The virtual device the player plays into and the router listens to (VB-Audio's CABLE Input, set to 5.1 in Windows).</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: virtual device", "The virtual sound device the player plays into and the surround router listens to. Set it to 5.1 in Windows' Sound settings.", Tier = SettingTier.More)]
    public string SurroundVirtualDevice { get; init; } = "CABLE Input";

    /// <summary>How much later each of front, left and right plays, in ms ("0,0,322"), set by ear on the Speaker sync page.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: speaker sync", "Line the speakers up by ear while a voice plays, and set how loud each one is.", IsSurroundSync = true, Tier = SettingTier.More)]
    public string SurroundDelays { get; init; } = "0,0,0";

    /// <summary>Each of front, left and right's volume in dB ("0,-3,2"), -20 to +10, set on the Speaker sync page.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: speaker volumes", "How loud the front, left and right speakers are against each other.", IsSurroundSync = true, Tier = SettingTier.More)]
    public string SurroundLevels { get; init; } = "0,0,0";

    /// <summary>Each channel's volume in dB ("fl,fr,c,lfe,sl,sr", -20 to +10), set with the quick menu's sliders while surround plays.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: channel volumes", "How loud each channel is: front left and right, centre, subwoofer and the two surrounds. Set them from the quick menu while a film plays in surround.", Tier = SettingTier.More)]
    public string SurroundChannelLevels { get; init; } = "0,0,0,0,0,0";

    /// <summary>
    /// The surround speakers follow the TV remote's volume (LG over the network: with a soundbar on
    /// ARC the TV reports the soundbar's volume). Off until tried at the TV.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround: follow the TV's volume",
        "The surround speakers get louder and quieter with the TV remote, and mute with it. Needs an LG TV set up on the network.", Tier = SettingTier.More)]
    public bool SurroundFollowTv { get; init; }

    /// <summary>The TV volume the speaker volumes were matched at; 0: taken from the TV at the next film.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: matched at TV volume",
        "The TV volume your speaker volumes sound right at. Louder or quieter than this, the surround speakers follow.", Min = 0, Max = 100, Step = 1, Tier = SettingTier.More)]
    public int SurroundTvVolumeAt { get; init; }

    /// <summary>How far the surround speakers move for each step of the TV's volume.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: change per remote step",
        "How much the surround speakers change for each press of the TV remote's volume.",
        Choices = ["0.5|0.5 dB", "1|1 dB", "1.5|1.5 dB", "2|2 dB"], Tier = SettingTier.More)]
    public string SurroundDbPerTvStep { get; init; } = "1";

    /// <summary>The front gets Dolby Digital 5.1 (ffmpeg encodes it) so a soundbar has its own centre and subwoofer; off: stereo.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: Dolby Digital front", "The front gets real 5.1 as Dolby Digital, so a soundbar plays its own centre and subwoofer. Off: stereo.", Tier = SettingTier.More)]
    public bool SurroundDolbyDigital { get; init; } = true;

    /// <summary>ffmpeg.exe for the Dolby Digital front; empty: looked for on the PATH and where winget puts it.</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: ffmpeg", "The ffmpeg program that encodes Dolby Digital for the front. Empty: found by itself.", IsPath = true, IsProgram = true, EmptyText = "Automatic", Tier = SettingTier.Tester)]
    public string SurroundFfmpeg { get; init; } = "";

    /// <summary>The router's own delay, taken off the sound so it stays with the picture (mpv's audio-delay goes this much earlier).</summary>
    [SettingInfo(SettingGroup.Sound, "Surround: lip sync", "How much earlier the sound is sent while surround plays, so voices stay with lips.", Min = 0, Max = 1000, Step = 10, Unit = "ms", Tier = SettingTier.More)]
    public int SurroundLipSyncMs { get; init; } = 150;

    /// <summary>
    /// Workaround: the Dolby Digital front's delay lands anywhere in a 32 ms range on each start
    /// (where its bitstream stands against a burst); this evens it out so the delays hold.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Surround: steady Dolby Digital delay",
        "Workaround: the Dolby Digital front's delay changes a little on every start; this keeps it the same, so the delays stay lined up.", Workaround = true, Tier = SettingTier.Tester)]
    public bool SurroundSteadyDolbyDigital { get; init; } = true;

    /// <summary>
    /// In couch mode, when Windows plays to the TV itself over HDMI (the CouchAudioDevice, no
    /// receiver set for it), the quick menu's volume and LB/RB held in the player press the TV's
    /// own volume keys over the network (adb). Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Control the TV's volume",
        "In couch mode, when the sound goes straight to the TV, the volume buttons change the TV's own volume. In a film, hold LB or RB.", Tier = SettingTier.More)]
    public bool ControlTvVolume { get; init; }

    /// <summary>
    /// RTX Video Super Resolution in the player (mpv's d3d11vpp scaling-mode=nvidia): only on an
    /// NVIDIA RTX card and only for a film smaller than the screen. NVIDIA's driver must have it
    /// allowed too (NVIDIA Control Panel or App, "RTX Video Enhancement"). Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Sharpen low-resolution video (RTX)",
        "On an NVIDIA RTX graphics card, films smaller than the screen are sharpened as they are scaled up.", Tier = SettingTier.More)]
    public bool RtxVideoSuperResolution { get; init; }

    /// <summary>
    /// RTX Video HDR in the player (mpv's d3d11vpp nvidia-true-hdr): only on an NVIDIA RTX card,
    /// only for an SDR film, and only while the screen is in HDR. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "HDR from SDR video (RTX)",
        "On an NVIDIA RTX graphics card, with the TV in HDR, films made in SDR are shown in HDR.", Tier = SettingTier.More)]
    public bool RtxVideoHdr { get; init; }


    // ---- Interface sound and look (the shell) ----

    /// <summary>The shell's interface sounds (move, select, back): on unless their volume is 0.</summary>
    public bool UiSounds => UiSoundVolume > 0;

    /// <summary>
    /// How loud the interface sounds are, 0-100 (gain = volume / 100, like the tone); 0 is off. One
    /// setting since 2026-12-20, in place of the UiSounds switch (SettingsLoader: UiSounds false in
    /// an older settings.json reads as 0).
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Interface sounds", "Soft clicks when you move, choose and go back. 0 turns them off.", Min = 0, Max = 100, Step = 5, Unit = "%")]
    public int UiSoundVolume { get; init; } = 60;

    /// <summary>The shell's colour theme (DesignTokens.Themes).</summary>
    [SettingInfo(SettingGroup.Look, "Theme", "The colours of every screen. Midnight is pure black, for OLED TVs.", Choices = ["dark|Ink", "midnight|Midnight", "graphite|Graphite", "hanji|Hanji"])]
    public string Theme { get; init; } = "dark";

    /// <summary>The one accent colour (DesignTokens.Accents).</summary>
    [SettingInfo(SettingGroup.Look, "Accent colour", "The colour of the main button, selection and progress.", Choices = ["maru|Wood", "blue|Blue", "teal|Celadon", "rose|Vermilion"])]
    public string AccentColor { get; init; } = "maru";

    /// <summary>The focused tile leans a little towards the left stick.</summary>
    [SettingInfo(SettingGroup.Look, "Tilt with the stick", "The focused tile leans a little as you start to push the left stick.", Tier = SettingTier.More)]
    public bool FocusTilt { get; init; } = true;

    /// <summary>A short, light rumble on select and at an edge (XInput vibration). Off by default.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Rumble", "A short, light rumble when you select something or reach the end of a list.", Tier = SettingTier.More)]
    public bool ControllerRumble { get; init; }

    /// <summary>
    /// PlayStation and Switch pads, which XInput cannot see: they start couch mode, open the quick
    /// menu over a game (the agent, RawInputPads) and move around Maru (the shell, Windows.Gaming.Input
    /// and RawPadMapping: the bottom face button confirms on every pad). Off: only XInput pads do;
    /// the others' status and button icons still show.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "PlayStation and Switch controllers", $"Start and use {Couch.Core.Brand.AppName} with a PlayStation or Switch controller too. Off: only Xbox controllers do; the others still show their battery.", Tier = SettingTier.More)]
    public bool PadNavigationBeyondXbox { get; init; } = true;

    /// <summary>
    /// How much picture memory the shell's renderer keeps on the graphics card (Skia's GPU
    /// resource cache), in MB. Avalonia's default of 28 MB cannot hold one 4K picture
    /// (3840 x 2160 is 33 MB), so every frame of a glide uploaded the shelf's art again: the
    /// Watch space held at 4K took 21 ms a frame (p95) to draw, 4.7 ms with 512 MB. 0 = Avalonia's
    /// own default. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Picture memory on the graphics card", "Workaround: keep the TV's large pictures on the graphics card, so moving about does not send them again every frame. 0: the default, 28 MB.", Min = 0, Max = 2048, Step = 64, Unit = "MB", Workaround = true, RequiresRestart = true, Tier = SettingTier.Tester)]
    public int ShellGpuPictureMemoryMb { get; init; } = 512;

    /// <summary>
    /// The shell wakes the graphics card's driver on a worker the moment it starts (a Direct3D
    /// device made and let go at once), while it reads its settings and sets Avalonia up, instead
    /// of on the interface thread when the renderer first asks for it. The driver's first device
    /// took about 300 ms on the desk PC, every start; done alongside, Home's first frame came
    /// 120 to 170 ms sooner. Off: the renderer makes the
    /// first device itself, as before. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Wake the graphics card early", "Start the graphics card's driver alongside the rest of the start, so Maru opens sooner. Off: it starts when the first picture is drawn.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool ShellWarmGpuAtStart { get; init; } = true;

    /// <summary>
    /// A row page built as it opens (the Games space on a tab switch, Watch the first time) lays
    /// out only the tiles that fit across the screen for its first frame; the rest of each row,
    /// past the right edge, comes one row a frame after it (Shell Host/StagedTiles). Avalonia sets
    /// a tile up the first time it is measured, and that was most of the 80 to 180 ms the Games
    /// space held the interface thread on a switch.
    /// New pictures also reach the screen a few a frame (Shell Host/PictureSteps): a dozen covers sent
    /// to the graphics card in one frame held it 40 ms the first time a tab opened.
    /// Nothing shown changes. Off: every tile is laid out before the first frame, as before. Read
    /// when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Open rows in steps", "Lay out the tiles you can see first and the rest of each row just after, with new pictures a few at a time, so the Games and Watch tabs open without a stutter. Off: every tile before the tab shows.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool ShellStageRowTiles { get; init; } = true;

    /// <summary>
    /// Whenever nobody has pressed anything for a moment, the other tabs' pages are made where nobody
    /// sees them (Shell Host/ReadyTabs), so LB and RB only have to show them: making a page as it opened
    /// held the interface thread 50 to 150 ms. Let go while a game runs. Off: each is made as it opens.
    /// Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Get tabs ready early", "Make the other tabs ready while you are not pressing anything, so they open at once. Off: each is made when you open it.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool ShellWarmTabs { get; init; } = true;

    /// <summary>
    /// When the cursor rests on a game, film or show for a moment, its page is made where nobody sees it
    /// (Shell Host/ReadyPage), so A only has to show it. One at a time; nothing is made while moving along
    /// the covers or while a game runs. Off: the page is made as it opens. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Get the next page ready", "Make the page of the game, film or show you rest on ready before you press A, so it opens at once. Off: it is made when you open it.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool ShellWarmPage { get; init; } = true;

    /// <summary>
    /// The posters of Films and Shows that come from a server (Plex, TMDB) are fetched onto this PC
    /// before anyone scrolls to them, a few at a time while Maru is in front and still, never during a
    /// film or a game (Shell Pages/Media/CoverKeeper). Off: each is fetched when it comes near the
    /// screen. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Keep posters ready", "Fetch the posters of your films and shows while nothing else happens, so they are there when you scroll. Off: each is fetched as you come to it.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool KeepPostersReady { get; init; } = true;

    /// <summary>
    /// The shell reads the controller on a thread of its own, every 4 ms, while it is in front
    /// (Shell Input/PadReader), and acts on a press at once. On the interface thread's timer a
    /// press waited for Windows' clock, up to two frames, and a held direction repeated unevenly.
    /// Off: the timer reads it, as before. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Quick controller response", "Read the controller on its own, so a press is acted on at once. Off: it is read with the screen's timer, a little later.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool FastControllerReading { get; init; } = true;

    /// <summary>
    /// An Xbox pad's battery over Bluetooth comes from the figure Windows' Bluetooth settings show
    /// (Core Input/BluetoothBatteries). Windows.Gaming.Input says 10 % for these pads whatever
    /// their charge. Off: its figure is shown, as before. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Xbox battery from Bluetooth", "Show the battery level an Xbox controller gives Windows over Bluetooth. Off: the figure Windows gives games, which can stay at 10%.", RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool PadBluetoothBattery { get; init; } = true;

    /// <summary>
    /// How much decoded artwork the shell keeps in memory, in MB, for each of its picture caches
    /// (games; films and shows), so moving back to a game or film does not decode its pictures
    /// again. The least recently shown go first; one on screen stays. At the TV's size the
    /// shelf's art is 33 MB and a cover 2 MB, so 512 MB holds a screen either way and nine more
    /// shelf pictures (Core PictureMemory). The games cache had no bound before. 0 = no
    /// bound. Read when the shell starts.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Pictures kept in memory", "How much artwork the games and Watch screens keep ready, so going back does not load it again. 0: no limit.", Min = 0, Max = 4096, Step = 128, Unit = "MB", RequiresRestart = true, Tier = SettingTier.Tester)]
    public int ShellArtworkMemoryMb { get; init; } = Couch.Core.Design.PictureMemory.DefaultMb;

    /// ones when it starts, logged. They were never removed before. 0 = keep them all.
    /// How many crash reports (crash-*.txt in the logs folder) are kept: the agent removes older
    ///  ones when it starts, logged. They were never removed before. 0 = keep them all.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Crash reports kept", "How many crash reports are kept in the logs folder. Older ones are removed when Maru starts. 0: keep them all.", Min = 0, Max = 1000, Step = 10, RequiresRestart = true, Tier = SettingTier.Tester)]
    public int CrashReportsKept { get; init; } = Couch.Core.Support.CrashReport.DefaultKept;

    // ---- Updates ----

    /// <summary>
    /// Where an installed Couch looks for updates: https://github.com/owner/repo, an https web
    /// folder, or a full folder path ('' = never look; nothing contacts the internet). Only
    /// `maru-agent update check` reads it. See docs/PACKAGING.md.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Update source", $"Where {Couch.Core.Brand.AppName} looks for updates: a GitHub project, a web folder or a folder. Empty: never look.", HiddenUntilSet = true, IsUpdateSource = true, Tier = SettingTier.More)]
    public string UpdateSource { get; init; } = "https://github.com/Koreyun/Maru";

    /// <summary>
    /// Offer the versions GitHub marks Pre-release too (1.0.5-beta.1), not only the regular ones
    /// (UpdateRules.Offers). Off again: a test version already installed stays until a regular one
    /// is newer. Only a GitHub update source marks them, so the row shows only with one.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Get test versions early", $"Try new versions of {Couch.Core.Brand.AppName} before everyone else. They are less tested, so something may not work. Off: you keep the version you have until the next regular one.")]
    public bool GetTestVersions { get; init; }
}
