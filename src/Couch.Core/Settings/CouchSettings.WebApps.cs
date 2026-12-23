namespace Couch.Core.Settings;

// The apps themselves (names, addresses, icons) are kept in webapps.json (Core WebAppList) and
// edited in the desk's settings window; these are the named settings around them.
public sealed partial class CouchSettings
{
    /// <summary>Home shows the Apps row (the web apps on Home, Core WebAppList).</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Apps on Home", "Show the Apps row on Home: Netflix, YouTube and the other sites, each opening full screen in Microsoft Edge.")]
    public bool WebAppsOnHome { get; init; } = true;

    /// <summary>app (Edge app window, full screen, keeps the sign-in) or kiosk (Edge kiosk mode,
    /// which Microsoft runs InPrivate).</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Apps open as", "An app window keeps you signed in. Kiosk is locked down further, but signs you out every time it closes.", Choices = ["app|App window", "kiosk|Kiosk"], Tier = SettingTier.More)]
    public string WebAppWindow { get; init; } = "app";

    /// <summary>What Back to Maru in the quick menu does to the app: close
    /// it, or minimise it.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "When you leave an app", "What happens to the app when you choose Back to Maru in the quick menu.", Choices = ["close|Close the app", "minimise|Keep it open in the background"], Tier = SettingTier.More)]
    public string WebAppReturn { get; init; } = "close";

    /// <summary>
    /// An app on Home with no picture gets its service's own icon by itself, once (Couch.Library
    /// SiteIcons, WebApp.IconUrl): only the icon's address is asked for, nothing about the person.
    /// Off: icons come only when asked for in the desk's settings window, as before.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Get app icons", "Apps on Home get their own icons from Netflix, YouTube and the other sites by themselves. Off: only when you ask for one in the settings window.", Tier = SettingTier.More)]
    public bool WebAppIconsAuto { get; init; } = true;

    /// <summary>
    /// While an app that listens only to the keyboard (YouTube's TV screens, WebApp.ControllerKeys)
    /// has the front, the agent turns the controller into keys (Core AppKeys): the stick and D-pad
    /// are the arrows, A is Enter, B is Escape (back), X is Space (play and pause).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Controller in YouTube", "Use the controller in YouTube: the stick and D-pad move, A selects, B goes back and X plays or pauses.", Tier = SettingTier.More)]
    public bool WebAppControllerKeys { get; init; } = true;

    /// <summary>msedge.exe; empty: found in its usual places.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Microsoft Edge", "The browser the apps open in. Empty: found by itself.", IsPath = true, IsProgram = true, EmptyText = "Found by itself", Tier = SettingTier.More)]
    public string EdgePath { get; init; } = "";

    /// <summary>
    /// Workaround: YouTube shows its TV interface (youtube.com/tv) only to TVs, so the YouTube app
    /// tells it Edge is one (Core EdgeLaunch.TvUserAgent, TvPage).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "YouTube's TV screens", "Workaround: YouTube shows its TV screens only to TVs, so its app says it is one.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppTvUserAgent { get; init; } = true;

    /// <summary>
    /// Workaround: YouTube's TV screens play 720p in a desktop browser, because the browser says
    /// yes to every question about its picture, even impossible ones. On: those questions are
    /// answered truthfully (Core TvPage.PictureScript), so YouTube offers up to 4K, and HDR while
    /// the screen is in HDR. Needs WebAppTvUserAgent.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "YouTube in 4K", "Workaround: YouTube's TV screens stop at 720p on a PC, so its app tells YouTube what this PC can really play: up to 4K, and HDR when the screen is in HDR.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppTvFullPicture { get; init; } = true;

    /// <summary>
    /// Workaround: YouTube tells a signed-in person that the device is no longer fully supported, on
    /// top of the home screen. On: Maru takes that message out of the page (Core
    /// TvPage.DeviceNoticeScript); how YouTube treats the PC stays the same. Needs WebAppTvUserAgent.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Hide YouTube's device message", "Workaround: YouTube says this device is no longer fully supported, at the top of its home screen. On: the message is left out. It changes nothing else about YouTube.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppHideDeviceNotice { get; init; } = true;

    /// <summary>
    /// Workaround: Edge puts a "To exit full screen, press and hold Esc" box over every app that
    /// opens full screen. On: the app window is opened the way Edge opens a kiosk (Core EdgeLaunch,
    /// --kiosk with --app), which has no box and still keeps the sign-in. Off: --start-fullscreen.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Hide Edge's full screen message", "Workaround: Edge shows how to leave full screen with a keyboard each time an app opens. On: the app opens in a way that leaves the message out.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppHideFullScreenBox { get; init; } = true;

    /// <summary>
    /// Workaround: Edge took an app for covered when the quick menu opened over it, and went on telling the
    /// page it was hidden after the menu had closed; YouTube then ignored every press (2026-12-23).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Keep apps awake under the quick menu", "Workaround: Edge tells an app it is hidden when the quick menu opens, and not that it can be seen again, so YouTube stops answering the controller. On: the app is not told.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppAwakeUnderMenu { get; init; } = true;

    /// <summary>
    /// Workaround: Edge signs each app's new profile in to the Windows account by itself, starts syncing it and says so
    /// in a box over the page that a controller cannot answer (seen on a TV, 2026-12-23).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Keep Edge signed out in apps", "Workaround: Edge signs itself in with your Windows account in each app, syncs it, and shows a message a controller cannot close. On: it does not. Your sign-in to the app itself is separate.", Workaround = true, Tier = SettingTier.Tester)]
    public bool WebAppKeepsEdgeSignedOut { get; init; } = true;

    /// <summary>
    /// Workaround: after Guide, the shell is shown again and the app is closed or minimised only
    /// this long after, once the shell covers the screen; at 0 the desk showed in one picture.
    /// 0: at once.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Wait before closing an app", "Workaround: after Back to Maru, the app is closed only once the library covers the screen, so the desk never shows in between.", Min = 0, Max = 2000, Step = 50, Unit = "ms", Workaround = true, Tier = SettingTier.Tester)]
    public int WebAppReturnSettleMs { get; init; } = 400;

    // ---- Mouse mode ----

    /// <summary>Holding View and clicking a stick turns mouse mode on and off (Core
    /// MouseModeToggle).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Mouse mode shortcut", "Hold View and click a stick to turn mouse mode on or off, for launchers and sites that need a mouse. It is also in the quick menu.")]
    public bool MouseModeShortcut { get; init; } = true;

    /// <summary>left or right: the stick that moves the pointer; the other one scrolls.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Mouse mode pointer", "The stick that moves the pointer in mouse mode. The other stick scrolls; A clicks, B is the right button.", Choices = ["left|Left stick", "right|Right stick"], Tier = SettingTier.More)]
    public string MouseModeStick { get; init; } = "left";

    /// <summary>The pointer's speed with the stick pushed all the way, in pixels a second.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Mouse mode speed", "How fast the pointer moves with the stick pushed all the way.", Min = 200, Max = 4000, Step = 100, Unit = "px/s", Tier = SettingTier.More)]
    public int MouseModeSpeed { get; init; } = 1400;

    /// <summary>0: the pointer's speed follows the stick evenly; higher: small pushes are finer and
    /// big ones faster.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Mouse mode acceleration", "Higher makes small pushes finer and full pushes faster. 0 follows the stick evenly.", Min = 0, Max = 100, Step = 10, Unit = "%", Tier = SettingTier.More)]
    public int MouseModeAcceleration { get; init; } = 50;

    /// <summary>How far a stick must be pushed before the pointer moves (XInput's own suggestion for
    /// the left stick is 24 %).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Mouse mode dead zone", "How far a stick must be pushed before the pointer moves, so a stick at rest never drifts.", Min = 5, Max = 50, Unit = "%", Tier = SettingTier.More)]
    public int MouseModeDeadZone { get; init; } = 24;
}
