namespace Couch.Core.Settings;

// Other programs and Maru: links that switch to the TV and back, and something of the person's own
// as a couch session starts and ends (Couch.Core.Links).
public sealed partial class CouchSettings
{
    /// <summary>
    /// maru://start, maru://desk and maru://toggle work on this PC (MaruLink): Windows is told to open
    /// them with the agent only while this is on.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Open links", "Let shortcuts and other programs, like a Stream Deck, switch to the TV and back with maru://start, maru://desk and maru://toggle. Your browser asks before a web page can use one.", Tier = SettingTier.More)]
    public bool OpenLinks { get; init; }

    /// <summary>Called or started once couch mode is on (SessionActions): a web address or a program or script.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "When the TV starts", "A web address to call, like a Home Assistant webhook, or a script or program on this PC to run. The address is sent {\"event\":\"start\"}.", IsSessionAction = true, EmptyText = "Nothing", Tier = SettingTier.More)]
    public string SessionStartAction { get; init; } = "";

    /// <summary>The same once the desk is back.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "When you exit to the desktop", "The same as the desktop comes back. The address is sent {\"event\":\"stop\"}.", IsSessionAction = true, EmptyText = "Nothing", Tier = SettingTier.More)]
    public string SessionEndAction { get; init; } = "";
}
