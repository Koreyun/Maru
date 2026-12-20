namespace Couch.Core.Settings;

// The paired phones themselves are kept in phone-remote.json
// (Core Remote/PairedPhones) and listed under the controller settings, where they are removed.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The agent serves the phone remote's page on the home network (Core Remote/RemoteApi). Off
    /// by default: nothing listens until this is turned on. Turning it on in Settings asks Windows
    /// once, with an administrator prompt, for the port and a firewall rule for private networks.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Phone remote", "Use a phone on your home Wi-Fi as a remote. Nothing goes online; only phones you pair can press anything.")]
    public bool PhoneRemote { get; init; }

    /// <summary>The port the phone remote's page is on (http://this-pc:PORT/).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Phone remote port", "The port the phone remote's page is on. Change it only if another program uses it.", Min = 1024, Max = 65535, Step = 1, Tier = SettingTier.More)]
    public int PhoneRemotePort { get; init; } = Couch.Core.Remote.RemoteNetwork.DefaultPort;

    /// <summary>
    /// The link with Ondol, the TV's home screen (Core Link/OndolLink): the TV
    /// shows games and films in progress here and opens them on the PC, and its remote steers
    /// Maru. Only the paired TV can use it; the agent pairs it over adb.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "TV home screen link", "Lets Ondol, the TV's home screen, show your games and films in progress and open them here. Only your TV can use it.", Tier = SettingTier.Tester)]
    public bool OndolLink { get; init; }

    /// <summary>The port the Ondol link listens on.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "TV home screen link port", "The port the TV's home screen talks to. Change it only if another program uses it.", Min = 1024, Max = 65535, Step = 1, Tier = SettingTier.Tester)]
    public int OndolLinkPort { get; init; } = Couch.Core.Link.LinkApi.DefaultPort;

    /// <summary>Ambient previews: a game's Steam micro-trailer, or a film's own -trailer file, behind
    /// the shelf once focus rests.</summary>
    [SettingInfo(SettingGroup.Look, "Previews", "When a game or film stays in focus for a few seconds, its trailer plays quietly behind the art. Never with Reduce motion.")]
    public bool Previews { get; init; } = true;

    /// <summary>Previews are muted unless this is on.</summary>
    [SettingInfo(SettingGroup.Look, "Preview sound", "Play the previews' sound too. Off, they are silent.", Tier = SettingTier.More)]
    public bool PreviewSound { get; init; }

    /// <summary>The most disk space the downloaded Steam trailers may take; the least recently shown
    /// go first.</summary>
    [SettingInfo(SettingGroup.Look, "Preview space", "How much disk space the downloaded game trailers may use. The ones shown longest ago are removed first.", Min = 50, Max = 5000, Step = 50, Unit = "MB", Tier = SettingTier.More)]
    public int PreviewCacheMb { get; init; } = 500;
}
