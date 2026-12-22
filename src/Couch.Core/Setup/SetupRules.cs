using System.Net;
using System.Text.RegularExpressions;
using Couch.Core.Displays;

namespace Couch.Core.Setup;

/// <summary>One screen Windows knows about, as first-run setup lists it.</summary>
/// <param name="ShortId">The short monitor ID (GSM5CE9) that the settings use.</param>
/// <param name="InUse">Part of the desktop right now.</param>
/// <param name="Main">The main display right now.</param>
/// <param name="Output">\\.\DISPLAYn while in use, else "".</param>
public sealed record DetectedScreen(string ShortId, bool InUse, bool Main, string Output);

/// <summary>The rules behind the first-run setup's choices. Pure: they read a report and settings, nothing else.</summary>
public static partial class SetupRules
{
    /// <summary>
    /// The screens in a display report, one per monitor ID. Windows lists ghost entries for
    /// monitors an output once drove, so a screen counts as in use only when its
    /// own entry is active, never because it is listed.
    /// </summary>
    public static IReadOnlyList<DetectedScreen> Screens(DisplayReport report) =>
        report.Monitors
            .Where(m => m.ShortId.Length > 0)
            .GroupBy(m => m.ShortId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DetectedScreen(
                g.First().ShortId,
                g.Any(m => m.Active),
                g.Any(m => m.Primary),
                g.FirstOrDefault(m => m.Active)?.OutputName ?? ""))
            .OrderByDescending(s => s.InUse)
            .ThenByDescending(s => s.Main)
            .ThenBy(s => s.Output, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.ShortId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// The TV to suggest: the one in the settings if Windows knows it, else a screen that is
    /// known but not in use (at the desk the TV is usually off as a display), else none.
    /// </summary>
    public static string SuggestTv(IReadOnlyList<DetectedScreen> screens, string currentTv, IReadOnlyCollection<string> deskIds)
    {
        if (screens.Any(s => Same(s.ShortId, currentTv))) return screens.First(s => Same(s.ShortId, currentTv)).ShortId;
        var notDesk = screens.Where(s => !deskIds.Any(d => Same(d, s.ShortId))).ToArray();
        return notDesk.FirstOrDefault(s => !s.InUse)?.ShortId ?? notDesk.FirstOrDefault(s => !s.Main)?.ShortId ?? "";
    }

    /// <summary>
    /// The kind of TV to suggest on a new PC, by who made it: "lg", "androidtv" for the makers
    /// whose TVs mostly run Android TV or Google TV, else "none" (switched with its own remote),
    /// so nobody is asked for the address of a TV that cannot be controlled. A guess: setup shows
    /// it ticked and the person can choose another.
    /// </summary>
    public static string SuggestTvBrand(string tvId, string? edidName)
    {
        string maker = ScreenNames.Maker(tvId) ?? (edidName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (Same(maker, "LG")) return "lg";
        return Same(maker, "Hisense") || Same(maker, "Sony") || Same(maker, "TCL") ? "androidtv" : "none";
    }

    /// <summary>
    /// The TV's own sound on a new PC: Windows names a screen's sound after the screen, and lists
    /// it only while that screen is in use, so it is known from the TV's name before it appears.
    /// "" when the TV gives no usable name or a desk screen's sound would be taken for it.
    /// </summary>
    public static string SuggestTvSound(string? tvName, IEnumerable<string> deskNames)
    {
        string name = (tvName ?? "").Trim();
        return name.Length < 3 || deskNames.Any(d => d.Contains(name, StringComparison.OrdinalIgnoreCase)) ? "" : name;
    }

    /// <summary>The desk screens to suggest: the ones in the settings that Windows knows, else every screen in use but the TV.</summary>
    public static IReadOnlyList<string> SuggestDesk(IReadOnlyList<DetectedScreen> screens, string tv, IReadOnlyList<string> currentDesk)
    {
        var known = currentDesk.Where(d => !Same(d, tv) && screens.Any(s => Same(s.ShortId, d))).ToArray();
        if (known.Length > 0) return known;
        return screens.Where(s => s.InUse && !Same(s.ShortId, tv)).Select(s => s.ShortId).ToArray();
    }

    /// <summary>The main desk screen: the chosen desk screen that is Windows' main display now, else the first chosen.</summary>
    public static string DetectMainDesk(IReadOnlyList<DetectedScreen> screens, IReadOnlyList<string> desk) =>
        desk.FirstOrDefault(d => screens.Any(s => Same(s.ShortId, d) && s.Main)) ?? desk.FirstOrDefault() ?? "";

    /// <summary>DeskMonitorIds lists the main desk screen first (the display switcher relies on it).</summary>
    public static string[] MainFirst(IReadOnlyList<string> desk, string main) =>
        desk.Where(d => Same(d, main)).Concat(desk.Where(d => !Same(d, main))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>The default port of Android's network debugging.</summary>
    public const int AdbPort = 5555;

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,62})(\.[A-Za-z0-9]([A-Za-z0-9-]{0,62}))*$")]
    private static partial Regex HostName();

    /// <summary>
    /// Checks a TV address typed in setup: an IPv4 address or a host name, with an optional
    /// port (5555 is added when there is none, as "tv setup" does).
    /// </summary>
    public static (bool Ok, string Address, string Problem) ParseTvAddress(string text)
    {
        string a = (text ?? "").Trim();
        if (a.Length == 0) return (false, "", "Enter the TV's network address, for example 192.168.1.50.");
        string host = a;
        int port = AdbPort;
        int colon = a.LastIndexOf(':');
        if (colon >= 0)
        {
            host = a[..colon];
            if (!int.TryParse(a[(colon + 1)..], out port) || port is < 1 or > 65535)
                return (false, "", "The part after the colon must be a port number, such as 5555.");
        }
        bool looksNumeric = host.All(c => char.IsDigit(c) || c == '.');
        if (looksNumeric)
        {
            var parts = host.Split('.');
            if (parts.Length != 4 || !IPAddress.TryParse(host, out _) || parts.Any(p => p.Length == 0 || p.Length > 3 || int.Parse(p) > 255))
                return (false, "", "That is not a complete address. It has four numbers from 0 to 255, such as 192.168.1.50.");
        }
        else if (!HostName().IsMatch(host))
        {
            return (false, "", "That is not an address. Use numbers and dots (192.168.1.50) or the TV's network name.");
        }
        return (true, $"{host}:{port}", "");
    }

    /// <summary>
    /// A TV address as people read it: the port only when it is not network debugging's usual
    /// 5555 ("192.168.1.50", "192.168.1.50:5556"); "" stays "".
    /// </summary>
    public static string ShowAddress(string address)
    {
        string a = (address ?? "").Trim();
        string suffix = ":" + AdbPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return a.EndsWith(suffix, StringComparison.Ordinal) ? a[..^suffix.Length] : a;
    }

    /// <summary>
    /// The HDMI input couch mode switches the TV to: TvHdmiPort for an Android TV, the number in
    /// TvWebOsInputId ("HDMI_2") for an LG.
    /// </summary>
    public static int TvHdmi(Couch.Core.Settings.CouchSettings s) =>
        Same(s.TvBrand, "lg") ? LgHdmi(s.TvWebOsInputId) : s.TvHdmiPort;

    /// <summary>
    /// The built-in TvInputShellCommand switches one TV (the built-in TvMonitorId) to the input it
    /// names, whatever TvHdmiPort says. For any other TV, or once another HDMI input is chosen, the
    /// standard HDMI key is used instead, so the input chosen is the one the TV goes to; back on that
    /// TV's own input the command comes back. A command the person wrote stays.
    /// </summary>
    /// <param name="changed">Another TV or input than the settings had: left alone otherwise.</param>
    public static Couch.Core.Settings.CouchSettings WithInputCommandFor(Couch.Core.Settings.CouchSettings s, bool changed)
    {
        var builtIn = new Couch.Core.Settings.CouchSettings();
        bool itsTv = Same(s.TvMonitorId, builtIn.TvMonitorId);
        if (s.TvInputShellCommand.Length > 0 && s.TvInputShellCommand != builtIn.TvInputShellCommand) return s;
        if (itsTv && !changed) return s;
        return Couch.Core.Settings.SettingsCatalog.With(s, nameof(Couch.Core.Settings.CouchSettings.TvInputShellCommand),
            itsTv && s.TvHdmiPort == builtIn.TvHdmiPort ? builtIn.TvInputShellCommand : "");
    }

    /// <summary>The number in an LG input id: "HDMI_2" is 2; anything else is 1.</summary>
    public static int LgHdmi(string inputId) =>
        inputId is { Length: > 5 } && inputId.StartsWith("HDMI_", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(inputId.AsSpan(5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 4
            ? n : 1;

    /// <summary>The LG input id for an HDMI number: 2 is "HDMI_2".</summary>
    public static string LgInputId(int hdmi) => "HDMI_" + Math.Clamp(hdmi, 1, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The helper programs these settings need that are not on this PC, in plain words with what
    /// to do (read only: <paramref name="fileExists"/> expands %LOCALAPPDATA% and only looks).
    /// Google's adb.exe is needed to talk to an Android TV when the connection is "Google's
    /// Android tool"; the installer does not ship it, but setup can download it (AdbDownload).
    /// Screens move with Windows' own display settings, so no tool is needed for that.
    /// </summary>
    /// <param name="adbFound">Whether adb.exe is found for this setting: like the TV's own connection, at the path or else on PATH. Default: <paramref name="fileExists"/>.</param>
    public static IReadOnlyList<MissingTool> MissingTools(Couch.Core.Settings.CouchSettings s, Func<string, bool> fileExists, Func<string, bool>? adbFound = null)
    {
        var list = new List<MissingTool>();
        bool usesAdb = s.TvControl && Same(s.TvBrand, "androidtv") && !Same(s.TvAdbClient, "builtin");
        if (usesAdb && !Exists(s.AdbPath, adbFound ?? fileExists))
            list.Add(new MissingTool("adb",
                "Google's Android tool is missing",
                $"{Brand.AppName} uses Google's Android tool to wake the TV and switch it to this PC. Without it the TV is not switched.",
                [
                    "Choose Download Google's Android tool above.",
                    "Or download SDK Platform Tools for Windows from Google and unzip it.",
                    "Then set where it is: " + Couch.Core.Settings.SettingsCatalog.WayTo(nameof(s.AdbPath)) + ".",
                ],
                s.AdbPath));
        return list;
    }

    private static bool Exists(string path, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return fileExists(path); }
        catch (Exception) { return false; }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A helper program the settings need that is not on this PC (SetupRules.MissingTools).</summary>
/// <param name="Tool">"adb", for the log and tests.</param>
/// <param name="Path">The setting's path, for the log.</param>
/// <param name="WhatToDo">Short steps, each a sentence that fits three lines on the TV.</param>
public sealed record MissingTool(string Tool, string Title, string Why, IReadOnlyList<string> WhatToDo, string Path);
