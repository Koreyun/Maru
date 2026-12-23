namespace Couch.Core.Settings;

/// <summary>
/// The pages of the settings screen, in the order they are shown. Six pages people look
/// through, and Profiles, whose two settings sit with the profiles themselves.
/// </summary>
public enum SettingGroup
{
    PictureAndTv,
    Sound,
    Watching,
    GamesAndApps,
    ControllersAndRemote,
    Look,
    Profiles,
}

/// <summary>
/// Who a setting is for. Everyday settings are a page's own rows; More settings sit behind the
/// page's closed "More options" row; Tester settings (engine tuning, timing and workarounds) are
/// only on the Tester page, and that page is only in a tester build (BuildFlavor.Tester).
/// </summary>
public enum SettingTier
{
    Everyday,
    More,
    Tester,
}

/// <summary>How a setting is edited on the settings screen (worked out from its type and choices).</summary>
public enum SettingKind
{
    /// <summary>bool: on or off.</summary>
    Toggle,
    /// <summary>int: a stepper between Min and Max.</summary>
    Number,
    /// <summary>string with a fixed list of values.</summary>
    Choice,
    /// <summary>Free text (the on-screen keyboard).</summary>
    Text,
    /// <summary>string[]: a list with add and remove.</summary>
    List,
}

/// <summary>
/// What the settings screen needs to show one setting of CouchSettings: its group, a short
/// label, one line of help, and for numbers the limits. Every property of CouchSettings must
/// carry one (a test fails otherwise), so the screen covers every setting without anyone
/// keeping a second list up to date.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class SettingInfoAttribute(SettingGroup group, string label, string help) : Attribute
{
    public SettingGroup Group { get; } = group;
    public string Label { get; } = label;
    public string Help { get; } = help;

    /// <summary>Numbers only: the smallest value the stepper goes to.</summary>
    public int Min { get; set; } = int.MinValue;

    /// <summary>Numbers only: the largest value the stepper goes to.</summary>
    public int Max { get; set; } = int.MaxValue;

    /// <summary>Numbers only: one press of the stepper.</summary>
    public int Step { get; set; } = 1;

    /// <summary>Numbers only: shown after the value ("s", "%").</summary>
    public string Unit { get; set; } = "";

    /// <summary>
    /// Text that must be one of a few values: each entry is "value" or "value|Label", for
    /// example "tv|TV only". Empty for free text.
    /// </summary>
    public string[] Choices { get; set; } = [];

    /// <summary>Everyday (a page's own rows), More (behind "More options") or Tester (the Tester page only).</summary>
    public SettingTier Tier { get; set; } = SettingTier.Everyday;

    /// <summary>
    /// A screen setting: a change made while the TV is the screen waits until the desk is back
    /// (LiveSettings.WaitsForDesk).
    /// </summary>
    public bool WaitsForDesk { get; set; }

    /// <summary>A workaround for a known problem.</summary>
    public bool Workaround { get; set; }

    /// <summary>Text that is a file or folder on this PC.</summary>
    public bool IsPath { get; set; }

    /// <summary>
    /// A change only takes effect once Couch (the agent and the shell) is started again; the
    /// settings screen says "applies after restart" for these. Every other setting is applied
    /// while the agent runs (Couch.Core.Settings.LiveSettings), so it needs no restart.
    /// </summary>
    public bool RequiresRestart { get; set; }

    /// <summary>Text and lists: what the row says when the value is empty ("Automatic", "Off"). Default "Not set".</summary>
    public string EmptyText { get; set; } = "";

    /// <summary>Lists: what one item and several are called, as "app|apps", so a row reads "17 apps".</summary>
    public string ItemNoun { get; set; } = "";

    /// <summary>Text shown in capitals elsewhere (the loading screen's words): the row shows it in sentence case.</summary>
    public bool ShownInCapitals { get; set; }

    /// <summary>A short monitor ID, or a list of them: the row shows the screens' names, never the IDs.</summary>
    public bool IsScreen { get; set; }

    /// <summary>Screen refresh rates in Hz ("23.976", "24", "50"): each item must read as a rate (RefreshRate.Parse).</summary>
    public bool IsRefreshRate { get; set; }

    /// <summary>A controller's hardware ID: shown by name (PlainWords.Controller), the ID only in the log.</summary>
    public bool IsController { get; set; }

    /// <summary>Controller buttons held together ("View+Menu", PadCombo): the TV's settings record them from the pad.</summary>
    public bool IsPadCombo { get; set; }

    /// <summary>What a couch session runs as it starts or ends (SessionActions): only the address's host or the file's name is shown or logged.</summary>
    public bool IsSessionAction { get; set; }

    /// <summary>A command sent to a device: shown as "Set for this TV", the command only in the log and its editor.</summary>
    public bool IsCommand { get; set; }

    /// <summary>A program file (a path to a program): the row says where it is ("On drive D"), never the file's name.</summary>
    public bool IsProgram { get; set; }

    /// <summary>Process names (kodi, steamwebhelper): shown by the program's name (PlainWords.ProgramName).</summary>
    public bool IsProcess { get; set; }

    /// <summary>(Part of) a sound device's name from Windows: shown as people call it, without the driver part or capitals.</summary>
    public bool IsSoundDevice { get; set; }

    /// <summary>
    /// Sound devices and the formats passed through to each ("endpoint-id|ac3,truehd",
    /// Couch.Core.Audio.PassthroughDevices): the row counts the devices set, and its own page lists
    /// Windows' sound devices with a switch per format, never the IDs.
    /// </summary>
    public bool IsPassthroughDevices { get; set; }

    /// <summary>
    /// Surround's delays and volumes ("front,left,right"): the row shows them in words, and opens
    /// the Speaker sync page, where they are set by ear with a voice playing.
    /// </summary>
    public bool IsSurroundSync { get; set; }

    /// <summary>Where updates come from: shown as the kind of place ("Network folder", "GitHub"), never the path.</summary>
    public bool IsUpdateSource { get; set; }

    /// <summary>
    /// Not on the settings screen until it has a real value (set in settings.json): the row would
    /// otherwise show an empty or example value nobody can act on from the couch.
    /// </summary>
    public bool HiddenUntilSet { get; set; }

    /// <summary>Still read from settings.json, but on no settings screen: it has no effect a person would notice.</summary>
    public bool NoLongerShown { get; set; }
}
