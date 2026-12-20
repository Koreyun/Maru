using Couch.Core.Support;
using Couch.Core.Displays;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Core.Setup;

/// <summary>What the PC looks like right now, as far as the preview needs to know. Read only.</summary>
public sealed record PreviewFacts(
    IReadOnlyList<DetectedScreen> Screens,
    IReadOnlyList<AudioDevice> PlaybackDevices,
    string? DefaultPlaybackId,
    string TvAddress,
    string TvWakeCommand,
    IReadOnlyDictionary<string, string>? ScreenNames = null);

/// <summary>
/// First-run setup's "test the switch": the steps couch mode would take with these settings,
/// in the order CouchSession.Enter and Leave take them, written out instead of done. It only
/// describes; nothing here can change a screen, the sound or the TV. The real test is on the
/// TV with `maru-agent couch --live`.
/// </summary>
public static class SwitchPreview
{
    public static IReadOnlyList<string> Enter(CouchSettings s, PreviewFacts f)
    {
        var steps = new List<string> { "Wake the screens (the mouse moves one pixel and back)." };

        if (!s.TvControl || Is(s.TvBrand, "none")) steps.Add("Leave the TV alone (TV control is off). Switch it to this PC's input yourself.");
        else if (f.TvAddress.Length == 0) steps.Add("Wake the TV: not possible yet, because the TV is not paired. Pair it in the step before.");
        else
        {
            steps.Add($"Wake the TV at {SetupRules.ShowAddress(f.TvAddress)} and switch it to HDMI {SetupRules.TvHdmi(s)}.");
            if (s.TvResendInputFromStandby) steps.Add("Ask the TV for HDMI " + SetupRules.TvHdmi(s) + " a second time if it was in standby.");
        }

        if (s.ShowSplash) steps.Add($"Cover the screens with the loading screen: \"{PlainWords.SentenceCase(s.SplashStartText)}\".");

        string current = Name(f, f.DefaultPlaybackId) ?? "the current device";
        if (s.CouchAudioDevice.Length > 0) steps.Add($"Remember the desk's sound device ({current}).");
        if (s.RestoreWindowPositions) steps.Add("Remember where every desk window is.");

        steps.Add(Displays(s, f));

        if (s.DisableWindowAnimationsInCouchMode) steps.Add("Turn off window animations until you are back at the desk.");
        steps.Add(Is(s.Frontend, "none") ? "Open nothing on the TV." : $"Open {FrontendName(s.Frontend)}.");

        if (s.CouchAudioDevice.Length == 0) steps.Add("Leave the sound where it is (no couch sound device is chosen).");
        else
        {
            var match = f.PlaybackDevices.FirstOrDefault(d => d.Name.Contains(s.CouchAudioDevice, StringComparison.OrdinalIgnoreCase));
            steps.Add(match is not null
                ? $"Send the sound to {DeviceName(match.Name)}."
                : $"Send the sound to the device named like \"{DeviceName(s.CouchAudioDevice)}\" once Windows lists it (a TV's sound only appears while the TV is a display).");
        }
        if (s.ShowSplash) steps.Add(Is(s.Frontend, "none") ? "Take the loading screen away." : $"Take the loading screen away once {FrontendName(s.Frontend)} is on screen.");
        return steps;
    }

    public static IReadOnlyList<string> Leave(CouchSettings s, PreviewFacts f)
    {
        var steps = new List<string>();
        if (s.TvControl && !Is(s.TvBrand, "none") && f.TvAddress.Length > 0)
        {
            if (Is(s.TvOnExit, "home")) steps.Add("Send the TV to its home screen.");
            else if (Is(s.TvOnExit, "sleep")) steps.Add("Put the TV to sleep.");
        }
        if (s.ShowSplash) steps.Add($"Cover the screens: \"{PlainWords.SentenceCase(s.SplashLeaveText)}\".");
        if (!Is(s.Frontend, "none")) steps.Add($"Close {FrontendName(s.Frontend)}.");
        steps.Add(Is(s.CouchDisplay, "none") ? "Leave the screens alone." : "Put the desk's screen arrangement back exactly as it was.");
        if (s.RefreshHdrOnReturn) steps.Add("Switch HDR off and on again on the desk screens that use it (workaround Refresh HDR on return).");
        if (s.RestoreWindowPositions) steps.Add("Put every desk window back where it was.");
        if (s.CouchAudioDevice.Length > 0) steps.Add($"Give the sound back to {Name(f, f.DefaultPlaybackId) ?? "the desk's device"}.");
        if (s.DisableWindowAnimationsInCouchMode) steps.Add("Turn window animations back to how you had them.");
        return steps;
    }

    /// <summary>
    /// What pairing the TV would do (`maru-agent tv setup --address ... --live`), written out.
    /// Setup never contacts the TV; pairing for real happens at the TV with that command.
    /// </summary>
    public static IReadOnlyList<string> Pairing(CouchSettings s, string address, string wakeCommand)
    {
        if (!s.TvControl || Is(s.TvBrand, "none")) return ["TV control is off, so there is nothing to pair. Switch the TV to this PC's input yourself."];
        if (address.Length == 0) return ["Enter the TV's address first. On the TV it is under Settings, Network, or About."];
        if (Is(s.TvBrand, "lg"))
            return
            [
                $"Connect to the LG TV at {address} over the network.",
                $"The TV asks whether to accept {Couch.Core.Brand.AppName}. Choose Accept. It asks only once.",
                $"Save the TV's address, its network card's MAC (to wake it) and the pairing in {Couch.Core.Brand.AppName}'s folder (lg-tv.json).",
                $"Wake the TV and switch it to HDMI {SetupRules.TvHdmi(s)}.",
            ];
        bool builtin = Is(s.TvAdbClient, "builtin");
        return
        [
            $"Connect to the TV at {address} over the network ({(builtin ? "Maru's built-in connection" : "Google's adb.exe")}).",
            "The TV asks “Allow USB debugging?”. Tick “Always allow from this computer” and choose Allow. It asks only once.",
            $"Save the address in {Couch.Core.Brand.AppName}'s folder (tv-address.txt).",
            $"Wake the TV and switch it to HDMI {s.TvHdmiPort}, by sending: {wakeCommand}",
            $"Setup does not contact the TV. To pair for real, at the TV run: maru-agent tv setup --address {address} --live",
        ];
    }

    private static string Displays(CouchSettings s, PreviewFacts f)
    {
        string mode = s.CouchDisplay.ToLowerInvariant();
        var tv = f.Screens.FirstOrDefault(x => string.Equals(x.ShortId, s.TvMonitorId, StringComparison.OrdinalIgnoreCase));
        string desk = DeskNames(s, f);
        string tvName = ScreenNames.For(s.TvMonitorId, f.ScreenNames);
        return mode switch
        {
            "tv" when s.TvMonitorId.Length == 0 => "Switch the screens: not possible, because no screen is chosen as the TV.",
            "tv" when tv is null => $"Save the desk arrangement, then turn on the TV ({tvName}) as the only screen. Windows does not list it right now, so {Couch.Core.Brand.AppName} would wait for it and leave the desk as it is if it never appears.",
            "tv" => $"Save the desk arrangement, then show the picture only on the TV ({tvName}) and turn off {desk}.",
            "layout" => "Save the desk arrangement and load the saved couch layout with the screen switching tool.",
            "none" => "Leave the screens as they are.",
            "internal" or "external" or "clone" or "extend" => $"Switch Windows to the Win+P mode \"{mode}\".",
            _ => $"Leave the screens as they are (\"{s.CouchDisplay}\" is not a mode {Couch.Core.Brand.AppName} knows).",
        };
    }

    /// <summary>
    /// The test step's calm version: one line per thing a person would notice, each a plain
    /// sentence, in the order they happen. The full list (Enter and Leave) stays behind "Show the
    /// details".
    /// </summary>
    public static IReadOnlyList<string> Checklist(CouchSettings s, PreviewFacts f)
    {
        var lines = new List<string>();
        if (!s.TvControl || Is(s.TvBrand, "none")) lines.Add("The TV is left alone: switch it to this PC yourself");
        else if (f.TvAddress.Length == 0) lines.Add("The TV is not paired yet: switch it to this PC yourself");
        else lines.Add($"The TV wakes and switches to HDMI {SetupRules.TvHdmi(s)}");

        string mode = s.CouchDisplay.ToLowerInvariant();
        lines.Add(mode switch
        {
            "tv" when s.TvMonitorId.Length == 0 => "The screens stay as they are: no screen is chosen as the TV",
            "tv" => s.DeskMonitorIds.Length == 0 ? "The picture moves to the TV" : $"The picture moves to the TV, and {DeskNames(s, f)} {(s.DeskMonitorIds.Length == 1 ? "turns" : "turn")} off",
            "none" => "The screens stay as they are",
            _ => "The picture moves to the TV",
        });

        if (s.CouchAudioDevice.Length == 0) lines.Add("The sound stays where it is");
        else
        {
            var match = f.PlaybackDevices.FirstOrDefault(d => d.Name.Contains(s.CouchAudioDevice, StringComparison.OrdinalIgnoreCase));
            lines.Add($"The sound goes to {DeviceName(match is null ? s.CouchAudioDevice : match.Name)}");
        }
        if (!Is(s.Frontend, "none")) lines.Add($"{FrontendName(s.Frontend)} opens on the TV");
        lines.Add("Putting the controller down puts the desk back exactly as it was");
        return lines;
    }

    /// <summary>
    /// A sound device as people call it: without Windows' driver part, and not in capitals
    /// ("Speakers (Realtek(R) Audio)" is "Speakers", "HISENSE (NVIDIA ...)" is "Hisense").
    /// </summary>
    public static string DeviceName(string name)
    {
        int bracket = name.IndexOf(" (", StringComparison.Ordinal);
        return ScreenNames.Tidy(bracket > 0 ? name[..bracket] : name);
    }

    private static string DeskNames(CouchSettings s, PreviewFacts f) =>
        s.DeskMonitorIds.Length == 0 ? "the desk screens"
        : string.Join(" and ", s.DeskMonitorIds.Select(id => ScreenNames.For(id, f.ScreenNames)));

    private static string FrontendName(string frontend) => frontend.ToLowerInvariant() switch
    {
        "couch" => Couch.Core.Brand.AppName,
        _ => frontend,
    };

    private static string? Name(PreviewFacts f, string? id) =>
        id is null ? null : f.PlaybackDevices.FirstOrDefault(d => d.Id == id)?.Name is { } name ? DeviceName(name) : null;

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
