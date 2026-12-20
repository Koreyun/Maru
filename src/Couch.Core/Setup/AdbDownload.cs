namespace Couch.Core.Setup;

/// <summary>
/// Setup's offer to fetch Google's SDK Platform-Tools (adb.exe) for an Android TV, so nobody has
/// to find, download and unzip it by hand. Nothing is fetched until the person chooses the
/// download in setup, after reading <see cref="Consent"/>. These are the rules; the download
/// itself is IAdbDownloader (WindowsAdbDownloader).
/// </summary>
public static class AdbDownload
{
    /// <summary>Google's own link to the newest Platform-Tools for Windows.</summary>
    public const string Url = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";

    /// <summary>The terms Google asks people to accept for the Android SDK.</summary>
    public const string TermsUrl = "https://developer.android.com/studio/terms";

    /// <summary>The zip is about 7 MB; anything far bigger is not what was asked for.</summary>
    public const long MaxBytes = 100L * 1024 * 1024;

    /// <summary>The folder in the zip that holds adb.exe and its two DLLs.</summary>
    public const string ZipFolder = "platform-tools";

    /// <summary>What setup says before the download row, so the choice is an informed one.</summary>
    public static IReadOnlyList<string> Consent =>
    [
        $"{Brand.AppName} can download it for you from Google (dl.google.com, about 7 MB).",
        $"It goes in {Brand.AppName}'s own folder, and {Brand.AppName} checks Google's signature before using it.",
        "Google's Android SDK terms apply: developer.android.com/studio/terms.",
    ];

    /// <summary>%LOCALAPPDATA%\Maru\tools.</summary>
    public static string ToolsFolder(string dataDirectory) => Path.Combine(dataDirectory, "tools");

    /// <summary>Where adb.exe is once downloaded: %LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe.</summary>
    public static string AdbPathIn(string toolsFolder) => Path.Combine(toolsFolder, ZipFolder, "adb.exe");

    /// <summary>
    /// Where a zip entry is unpacked under <paramref name="root"/>, or null to skip it: only
    /// entries inside platform-tools/ are taken, and never one whose name would land outside
    /// <paramref name="root"/> (a "..\" or a full path in the name).
    /// </summary>
    public static string? EntryTarget(string root, string entryName)
    {
        string name = entryName.Replace('\\', '/');
        if (!name.StartsWith(ZipFolder + "/", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.Split('/').Any(part => part == "..") || name.Contains(':')) return null;
        string full = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        string inside = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(inside, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>
    /// Is this the certificate subject of Google's code signing? adb.exe is signed by
    /// "CN=Google LLC, O=Google LLC, …"; anything else is refused.
    /// </summary>
    public static bool SignedByGoogle(string? subject) =>
        subject is not null
        && subject.Split(',').Select(p => p.Trim()).Any(p => p.Equals("O=Google LLC", StringComparison.OrdinalIgnoreCase));

    /// <summary>The path written to the AdbPath setting: %LOCALAPPDATA% kept as a variable, like the default.</summary>
    public static string ForSetting(string path, string localAppData)
    {
        string root = localAppData.TrimEnd('\\', '/');
        return root.Length > 0 && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? "%LOCALAPPDATA%" + path[root.Length..]
            : path;
    }
}

/// <summary>How a download went. <paramref name="AdbPath"/> is set only when adb.exe is in place and signed by Google.</summary>
public sealed record AdbDownloadResult(bool Ok, string Message, string? AdbPath = null);

/// <summary>Fetches Platform-Tools. Only ever called after the person chose the download in setup.</summary>
public interface IAdbDownloader
{
    /// <param name="say">Progress in a few plain words, for setup's status line.</param>
    Task<AdbDownloadResult> DownloadAsync(Action<string> say, CancellationToken cancel);
}
