namespace Couch.Core.Support;

/// <summary>
/// Words for things a program knows in a technical form (paths, counts, words in capitals), so
/// screens say them the way people do: "Installed on drive G", "Films on drive D", "17 apps",
/// "Returning to desktop". The technical form stays in settings and logs.
/// </summary>
public static class PlainWords
{
    /// <summary>
    /// What leaving couch mode is called on the TV: the TV goes back to its home
    /// screen, so the menu row, the question, its button, the hint on Home and every toast say it.
    /// Never "Desk" or "Back to the desk" in couch-facing text (ReturnHomeWordingTests).
    /// Renamed from "Return home" to "Exit to desktop".
    /// </summary>
    public const string ReturnHome = "Exit to desktop";

    /// <summary>The question before leaving, the same on Home's B and in the quick
    /// menu.</summary>
    public const string ExitQuestion = ReturnHome + "?";

    /// <summary>What leaving does, under <see cref="ExitQuestion"/>.</summary>
    public const string ExitQuestionBody = "The TV goes back to its home screen and your desk comes back exactly as it was.";

    /// <summary>The safe answer to <see cref="ExitQuestion"/>, focused first.</summary>
    public const string Stay = "Stay";

    /// <summary>The drive letter of a path ("G" for G:\Games), or null for any other kind of path.</summary>
    public static string? Drive(string? path)
    {
        if (path is null || path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
        return char.ToUpperInvariant(path[0]).ToString();
    }

    /// <summary>Where a game is installed: "Installed on drive G", or just "Installed".</summary>
    public static string InstalledOn(string folder) =>
        Drive(folder) is { } d ? $"Installed on drive {d}" : "Installed";

    /// <summary>
    /// A file or folder by its own name and drive: "Films on drive D" for D:\Films,
    /// "adb.exe" for %LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe, "Drive D" for D:\.
    /// </summary>
    public static string Place(string path)
    {
        string p = path.Trim().TrimEnd('\\', '/');
        int cut = p.LastIndexOfAny(['\\', '/']);
        string name = cut >= 0 ? p[(cut + 1)..] : p;
        string? drive = Drive(p);
        if (drive is not null && (p.Length <= 2 || name.EndsWith(':'))) return "Drive " + drive;
        if (name.StartsWith('%') && name.EndsWith('%')) name = "";
        if (name.Length == 0) return drive is null ? "A folder" : "Drive " + drive;
        return drive is null ? name : $"{name} on drive {drive}";
    }

    /// <summary>
    /// A folder as a question names it: "the Films folder on drive D" for D:\Films, "drive D" for
    /// D:\, "the Films folder" for a network share. Never the path itself.
    /// </summary>
    public static string FolderPhrase(string path)
    {
        string p = path.Trim().TrimEnd('\\', '/');
        int cut = p.LastIndexOfAny(['\\', '/']);
        string name = cut >= 0 ? p[(cut + 1)..] : p;
        string? drive = Drive(p);
        if (drive is not null && (p.Length <= 2 || name.EndsWith(':'))) return "drive " + drive;
        if (name.Length == 0 || (name.StartsWith('%') && name.EndsWith('%'))) return drive is null ? "this folder" : "a folder on drive " + drive;
        return drive is null ? $"the {name} folder" : $"the {name} folder on drive {drive}";
    }

    /// <summary>"A, B and C".</summary>
    public static string List(IReadOnlyList<string> items) =>
        items.Count < 2 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    /// <summary>"1 app", "17 apps", "No apps".</summary>
    public static string Count(int n, string one, string many) => n switch
    {
        0 => "No " + many,
        1 => "1 " + one,
        _ => $"{n} {many}",
    };

    /// <summary>
    /// A controller by name, from (part of) its hardware ID: Microsoft's vendor ID is an Xbox
    /// controller ("Xbox Wireless Controller" for the Bluetooth ones), Sony's a PlayStation one.
    /// The ID itself is for the log only.
    /// </summary>
    public static string Controller(string hardwareId)
    {
        string id = hardwareId.ToUpperInvariant();
        if (id.Contains("VID_045E", StringComparison.Ordinal))
            return id.Contains("PID_0B13", StringComparison.Ordinal) || id.Contains("PID_0B12", StringComparison.Ordinal) || id.Contains("PID_0B20", StringComparison.Ordinal)
                ? "Xbox Wireless Controller" : "Xbox controller";
        if (id.Contains("VID_054C", StringComparison.Ordinal)) return "PlayStation controller";
        return "Another controller";
    }

    /// <summary>
    /// Text typed in capitals ("RETURNING TO DESKTOP") in sentence case ("Returning to desktop").
    /// Text that already mixes cases is left as it was written.
    /// </summary>
    public static string SentenceCase(string text)
    {
        if (text.Length == 0 || text.Any(char.IsLower) || !text.Any(char.IsLetter)) return text;
        string lower = text.ToLowerInvariant();
        int first = lower.IndexOf(lower.First(char.IsLetter));
        return lower[..first] + char.ToUpperInvariant(lower[first]) + lower[(first + 1)..];
    }

    /// <summary>
    /// Where a program file is, never its file name: "On drive D" for D:\Games\Tool.exe,
    /// "Usual place" for one in a known folder (%LOCALAPPDATA%\...) or found by name.
    /// </summary>
    public static string ProgramPlace(string path)
    {
        string p = path.Trim();
        if (p.Length == 0) return "";
        return Drive(p) is { } d ? $"On drive {d}" : "Usual place";
    }

    // Process names people would not recognise, by the program's own name.
    private static readonly Dictionary<string, string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam (web helper)",
        ["EpicGamesLauncher"] = "Epic Games Launcher",
        ["EADesktop"] = "EA app",
        ["EALauncher"] = "EA launcher",
        ["upc"] = "Ubisoft Connect (service)",
        ["UbisoftConnect"] = "Ubisoft Connect",
        ["GalaxyClient"] = "GOG Galaxy",
        ["Battle.net"] = "Battle.net",
        ["RockstarService"] = "Rockstar Games service",
        ["GameBar"] = "Game Bar",
        ["GameBarFTServer"] = "Game Bar (helper)",
        ["TextInputHost"] = "Windows text input",
        ["adb"] = "Google's Android tool",
    };

    /// <summary>
    /// A program by its name from its process name: "Kodi" for kodi, "Epic Games Launcher" for
    /// EpicGamesLauncher; an unknown one with its words split and a capital first
    /// ("RockstarLauncher" is "Rockstar Launcher"). ".exe" is never shown.
    /// </summary>
    public static string ProgramName(string process)
    {
        string p = process.Trim();
        if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = p[..^4];
        if (p.Length == 0) return "";
        if (Programs.TryGetValue(p, out var known)) return known;
        var words = new System.Text.StringBuilder();
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(p[i - 1])) words.Append(' ');
            words.Append(c == '_' || c == '-' ? ' ' : c);
        }
        string w = words.ToString();
        return char.ToUpperInvariant(w[0]) + w[1..];
    }

    /// <summary>
    /// Where updates come from, as the kind of place: "GitHub" for a GitHub project, the site's
    /// name for a web folder ("example.com"), "Network folder" for a share on another PC (two
    /// backslashes, server, share), "Folder on
    /// drive D" for a folder on this PC.
    /// </summary>
    public static string UpdateSource(string source)
    {
        string s = source.Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith(@"\\", StringComparison.Ordinal)) return "Network folder";
        if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "GitHub" : host;
        }
        return Drive(s) is { } d ? $"Folder on drive {d}" : "A folder";
    }

    /// <summary>
    /// Why something failed, as a sentence for the screen: Windows' own text ("The process cannot
    /// access the file 'C:\\…'") goes to the log, where the caller writes it.
    /// </summary>
    public static string Why(Exception ex) => ex switch
    {
        IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "The drive is full. Free some space, then try again.",
        IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => "Another program is using a file it needs. Try again in a moment.",
        UnauthorizedAccessException => "Windows did not allow it. An antivirus or folder protection may be in the way.",
        System.Net.Http.HttpRequestException or TimeoutException or TaskCanceledException => "There was no answer. Check the internet connection, then try again.",
        AggregateException { InnerException: { } inner } => Why(inner),
        _ => "Try again in a moment. What went wrong is in the logs.",
    };
}
