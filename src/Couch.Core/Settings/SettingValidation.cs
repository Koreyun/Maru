using System.Globalization;
using Couch.Core.Input;
using Couch.Core.Install;

namespace Couch.Core.Settings;

/// <summary>
/// Whether a value can be saved for a setting, and if not, why, in a sentence for the screen.
/// The TV's settings screen and the desk's settings window both save through
/// Couch.Shell's SettingsViewModel, which asks here first, so the two can never disagree about
/// what is allowed. A value that is refused is not written to settings.json.
/// </summary>
public static class SettingValidation
{
    /// <summary>Null when the value can be saved; otherwise what is wrong with it.</summary>
    public static string? Problem(SettingDescriptor d, object? value)
    {
        switch (d.Kind)
        {
            case SettingKind.Toggle:
                return value is bool ? null : "Choose on or off.";
            case SettingKind.Number:
            {
                if (!TryNumber(value, out int n)) return "Type a whole number.";
                if (n < d.Info.Min || n > d.Info.Max) return RangeText(d);
                return null;
            }
            case SettingKind.Choice:
            {
                string s = value as string ?? "";
                return d.Choices.Any(c => string.Equals(c.Value, s, StringComparison.OrdinalIgnoreCase)) ? null : "Pick one of the choices.";
            }
            case SettingKind.List:
            {
                if (value is not IEnumerable<string> items) return "This needs a list.";
                var list = items.Select(i => (i ?? "").Trim()).ToArray();
                if (list.Any(i => i.Length == 0)) return "An item of the list is empty.";
                var twice = list.GroupBy(i => i, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                if (twice is not null) return $"\"{twice.Key}\" is in the list twice.";
                if (d.Info.IsPath && list.FirstOrDefault(i => !IsFullPath(i)) is { } partial)
                    return $"\"{partial}\" is not a full folder path. Choose Add folder to pick one.";
                if (d.Info.IsScreen && list.FirstOrDefault(i => !IsMonitorId(i)) is { } screen)
                    return $"\"{screen}\" is not a screen's ID. Setup finds the screens for you.";
                if (d.Info.IsProcess && list.FirstOrDefault(i => i.IndexOfAny(['\\', '/', ':']) >= 0 || i.Length > ProcessNameMax) is { } process)
                    return $"\"{process}\" is not a program's name. Use the name only, like steam, without the folder.";
                if (d.Info.IsPassthroughDevices && list.Select(Couch.Core.Audio.PassthroughDevices.Problem).FirstOrDefault(p => p is not null) is { } device)
                    return device;
                if (d.Info.IsRefreshRate && list.FirstOrDefault(i => Couch.Core.Displays.RefreshRate.Parse(i) is null) is { } rate)
                    return $"\"{rate}\" is not a refresh rate. Use numbers like 23.976, 24 or 50.";
                if (list.FirstOrDefault(i => i.Any(char.IsControl)) is { } broken)
                    return $"\"{broken.ReplaceLineEndings(" ")}\" has a line break or a control character.";
                return null;
            }
            default:
            {
                string s = ((value as string) ?? "").Trim();
                if (d.Name == nameof(CouchSettings.Hotkey))
                {
                    var (ok, _, problem) = Hotkey.Parse(s);
                    return ok ? null : problem;
                }
                if (d.Info.IsUpdateSource)
                {
                    var feed = UpdateFeed.From(s);
                    if (feed.Kind != UpdateFeedKind.Invalid) return null;
                    if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                        return "Use an https:// address: updates are programs, and plain http could be changed on the way.";
                    if (feed.Location.Contains("github.com", StringComparison.OrdinalIgnoreCase))
                        return "Name the GitHub project in full, like https://github.com/name/project.";
                    return "Use an https:// address, a GitHub project or a full folder path.";
                }
                if (s.Any(char.IsControl)) return "Use one line, without line breaks.";
                int max = MaxLength(d);
                if (s.Length > max) return $"Use at most {max} characters.";
                if (d.Info.IsPadCombo && Couch.Core.Input.PadCombo.Parse(s).Problem is { } combo) return combo;
                if (d.Info.IsSessionAction && Couch.Core.Links.SessionActions.Problem(s) is { } action) return action;
                if (d.Info.IsPath && s.Length > 0 && !IsFullPath(s))
                    return d.Info.IsProgram ? "Use the program's full path. Choose Browse to pick it." : "Use a full folder path. Choose Browse to pick it.";
                if (d.Info.IsScreen && s.Length > 0 && !IsMonitorId(s))
                    return "That is not a screen's ID. Setup finds the screens for you.";
                if (d.Info.IsController && s.Length > 0 && !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '&'))
                    return "Use a controller's hardware ID, like VID_045E&PID_0B13, or leave it empty for any controller.";
                if (d.Name == nameof(CouchSettings.TvWebOsHomeAppId) && (s.Length == 0 || !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
                    return "Use a webOS app ID, like com.webos.app.home.";
                if (d.Name == nameof(CouchSettings.SurroundVirtualDevice) && s.Trim().Length == 0)
                    return "Type part of the virtual sound device's name, like CABLE Input.";
                if (d.Name == nameof(CouchSettings.SurroundLevels) && !ThreeNumbers(s, Couch.Core.Audio.Surround.SurroundAuto.MinLevelDb, Couch.Core.Audio.Surround.SurroundAuto.MaxLevelDb))
                    return "Use three volumes in decibels, front, left and right, like 0,-3,2 (each -20 to 10).";
                if (d.Name == nameof(CouchSettings.SurroundChannelLevels) && !Numbers(s, 6, Couch.Core.Audio.Surround.SurroundAuto.MinLevelDb, Couch.Core.Audio.Surround.SurroundAuto.MaxLevelDb))
                    return "Use six volumes in decibels, like 0,0,3,0,-2,-2 (each -20 to 10).";
                if (d.Name == nameof(CouchSettings.SurroundDelays) && !DelaysValid(s))
                    return "Use three numbers of milliseconds, front, left and right, like 0,0,320 (each 0 to 1000).";
                return null;
            }
        }
    }

    private static bool DelaysValid(string s) => ThreeNumbers(s, 0, 1000);

    private static bool ThreeNumbers(string s, int min, int max) => Numbers(s, 3, min, max);

    private static bool Numbers(string s, int count, int min, int max)
    {
        var parts = s.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == count && parts.All(p => int.TryParse(p, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) && v >= min && v <= max);
    }

    /// <summary>The longest a text setting may be: words shown in capitals are short; paths and commands long.</summary>
    public static int MaxLength(SettingDescriptor d) =>
        d.Info.ShownInCapitals ? 40 : d.Info.IsCommand ? 500 : d.Info.IsPath || d.Info.IsUpdateSource || d.Info.IsSessionAction ? 400 : 200;

    private const int ProcessNameMax = 100;

    /// <summary>A short monitor ID as Windows builds it from the screen's EDID: three letters and four hex digits (GSM5CE9).</summary>
    public static bool IsMonitorId(string id) =>
        id.Length == 7 && id[..3].All(char.IsAsciiLetter) && id[3..].All(char.IsAsciiHexDigit);

    /// <summary>
    /// What is allowed for a setting, in a few words ("a whole number from 1 to 4"), or null when
    /// it has no rule yet. A test fails on null, so a new setting cannot arrive without a rule:
    /// give it a flag in its SettingInfo (IsPath, IsScreen...) or a line in <see cref="TextRules"/>.
    /// </summary>
    public static string? Rule(SettingDescriptor d) => d.Kind switch
    {
        SettingKind.Toggle => "on or off",
        SettingKind.Number when d.Info.Min != int.MinValue && d.Info.Max != int.MaxValue => $"a whole number from {d.Info.Min} to {d.Info.Max}",
        SettingKind.Number => null,
        SettingKind.Choice => "one of " + string.Join(", ", d.Choices.Select(c => c.Value)),
        SettingKind.List when d.Info.IsPath => "full folder paths",
        SettingKind.List when d.Info.IsScreen => "screen IDs (three letters, four hex digits)",
        SettingKind.List when d.Info.IsProcess => "program names without a folder",
        SettingKind.List when d.Info.IsRefreshRate => "refresh rates in Hz, like 23.976, 24 or 50",
        SettingKind.List when d.Info.IsPassthroughDevices => "sound devices with their formats (id|ac3,eac3,truehd,dts,dts-hd), set on their own page",
        SettingKind.List => null,
        _ when d.Name == nameof(CouchSettings.Hotkey) => "a keyboard shortcut like Win+Alt+C",
        _ when d.Info.IsUpdateSource => "an https:// address, a GitHub project or a full folder path",
        _ when d.Info.IsPath => "a full path, one line",
        _ when d.Info.IsScreen => "a screen ID (three letters, four hex digits), or empty",
        _ when d.Info.IsController => "a controller's hardware ID, or empty",
        _ when d.Info.IsPadCombo => "up to four controller buttons, like View+Menu, or empty",
        _ when d.Info.IsSessionAction => "a web address or the full path of a program or script, or empty",
        _ when d.Info.IsCommand => "one line, at most 500 characters",
        _ when d.Info.IsSoundDevice => "part of a sound device's name, one line",
        _ when d.Info.ShownInCapitals => "a few words, at most 40 characters",
        _ => TextRules.GetValueOrDefault(d.Name),
    };

    /// <summary>Text settings with no flag that says what they hold: their rule, checked in Problem.</summary>
    public static readonly IReadOnlyDictionary<string, string> TextRules = new Dictionary<string, string>
    {
        [nameof(CouchSettings.TvWebOsHomeAppId)] = "a webOS app ID like com.webos.app.home, not empty",
        [nameof(CouchSettings.SurroundFront)] = "part of a sound device's name, one line",
        [nameof(CouchSettings.SurroundLeft)] = "part of a sound device's name, one line, or empty",
        [nameof(CouchSettings.SurroundRight)] = "part of a sound device's name, one line, or empty",
        [nameof(CouchSettings.SurroundVirtualDevice)] = "part of a sound device's name, not empty",
        [nameof(CouchSettings.SurroundDelays)] = "three numbers of milliseconds, front,left,right, each 0 to 1000",
        [nameof(CouchSettings.SurroundLevels)] = "three numbers of decibels, front,left,right, each -20 to 10",
        [nameof(CouchSettings.SurroundChannelLevels)] = "six numbers of decibels, front left, front right, centre, subwoofer, left and right surround, each -20 to 10",
    };

    /// <summary>"2 settings in settings.json were not valid and use their defaults." (empty for none).</summary>
    public static string NoticeText(int count) => count switch
    {
        <= 0 => "",
        1 => "1 setting in settings.json was not valid and uses its default.",
        _ => $"{count} settings in settings.json were not valid and use their defaults.",
    };

    /// <summary>"Use a number from 0 to 100." (with the unit when the setting has one).</summary>
    public static string RangeText(SettingDescriptor d)
    {
        string unit = d.Info.Unit.Length == 0 ? "" : d.Info.Unit == "%" ? "%" : " " + d.Info.Unit;
        bool low = d.Info.Min != int.MinValue, high = d.Info.Max != int.MaxValue;
        string min = d.Info.Min.ToString(CultureInfo.InvariantCulture) + unit, max = d.Info.Max.ToString(CultureInfo.InvariantCulture) + unit;
        return low && high ? $"Use a number from {min} to {max}."
            : low ? $"Use a number of at least {min}."
            : high ? $"Use a number of at most {max}."
            : "Type a whole number.";
    }

    private static bool TryNumber(object? value, out int n)
    {
        switch (value)
        {
            case int i: n = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: n = (int)l; return true;
            case decimal m when m == decimal.Truncate(m) && m is >= int.MinValue and <= int.MaxValue: n = (int)m; return true;
            case double x when x == Math.Truncate(x) && x is >= int.MinValue and <= int.MaxValue: n = (int)x; return true;
            case string s: return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            default: n = 0; return false;
        }
    }

    /// <summary>A drive path (C:\...), a network path (\\server\share), or one that starts with a folder variable (%LOCALAPPDATA%\...).</summary>
    public static bool IsFullPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || (path.StartsWith('%') && path.IndexOf('%', 1) > 1)
        || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/');
}
