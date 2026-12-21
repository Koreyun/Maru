using System.Globalization;

namespace Couch.Core.Support;

/// <summary>
/// "Report a problem": the address of a new issue on Maru's GitHub page, with a few questions and
/// the two versions already written in. The person reads it, adds to it and sends it themselves;
/// Maru sends nothing. Nothing about the person or their PC is in the address but those versions.
/// </summary>
public static class ProblemReport
{
    /// <summary>The menu item, the row and the sheet's title.</summary>
    public const string Title = "Report a problem";

    /// <summary>What the person should know first: it is public, needs an account, and logs are theirs to add.</summary>
    public static readonly IReadOnlyList<string> Facts =
    [
        $"This opens a new report on {Brand.AppName}'s GitHub page. You need a free GitHub account, and anyone can read what you post.",
        $"It starts with only your {Brand.AppName} and Windows versions filled in. Nothing is sent until you submit it.",
    ];

    /// <param name="version">Maru's version as people see it ("1.0.1").</param>
    /// <param name="windows">The Windows version (Environment.OSVersion.Version).</param>
    /// <param name="forQrCode">Only the versions and one question: a longer address makes a code too fine to scan from the couch.</param>
    public static string Url(string version, Version windows, bool forQrCode = false)
    {
        string versions = $"{Brand.AppName} {version}, Windows build {windows.Build.ToString(CultureInfo.InvariantCulture)}\n";
        string body = forQrCode ? versions + "\nWhat happened?\n"
            : "What happened?\n\n\nWhat were you doing just before?\n\n\n" + versions
                + "Logs help: Settings, Send logs makes a zip you can look through and attach.\n";
        return $"{Brand.ProjectPage}/issues/new?body={Uri.EscapeDataString(body)}";
    }
}
