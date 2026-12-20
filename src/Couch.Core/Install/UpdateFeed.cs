namespace Couch.Core.Install;

public enum UpdateFeedKind
{
    /// <summary>UpdateSource is empty: Couch never looks for updates (the default).</summary>
    Off,
    /// <summary>A GitHub repository whose releases carry the Velopack files.</summary>
    GitHub,
    /// <summary>Any https web folder holding the Velopack files (releases.win.json and the packages).</summary>
    Web,
    /// <summary>A folder on this PC or the network, e.g. artifacts\releases, for testing updates offline.</summary>
    Folder,
    /// <summary>Set, but not something Couch can read; treated as Off and reported.</summary>
    Invalid,
}

/// <summary>What the UpdateSource setting points at. Reason explains the kind in plain words.</summary>
public sealed record UpdateFeed(UpdateFeedKind Kind, string Location, string Reason)
{
    public bool CanCheck => Kind is UpdateFeedKind.GitHub or UpdateFeedKind.Web or UpdateFeedKind.Folder;

    /// <summary>
    /// Reads the UpdateSource setting. Nothing here contacts anything; it only decides what a
    /// later update check would read. Empty means no update checks at all.
    /// </summary>
    public static UpdateFeed From(string? setting)
    {
        string s = (setting ?? "").Trim();
        if (s.Length == 0)
            return new(UpdateFeedKind.Off, "", $"UpdateSource is empty, so {Couch.Core.Brand.AppName} does not look for updates");

        if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            if (uri.Scheme == Uri.UriSchemeHttp)
                return new(UpdateFeedKind.Invalid, s, "UpdateSource must use https:// (updates are programs; plain http could be altered on the way)");
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    return new(UpdateFeedKind.Invalid, s, "a GitHub UpdateSource must name the repository: https://github.com/<owner>/<repo>");
                string repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
                return new(UpdateFeedKind.GitHub, $"https://github.com/{parts[0]}/{repo}", "GitHub releases");
            }
            return new(UpdateFeedKind.Web, s, "web folder");
        }

        if (s.Contains("://", StringComparison.Ordinal))
            return new(UpdateFeedKind.Invalid, s, "UpdateSource must be an https:// address or a folder path");

        if (s.StartsWith(@"\\", StringComparison.Ordinal) || (s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')))
            return new(UpdateFeedKind.Folder, s, "folder");

        return new(UpdateFeedKind.Invalid, s, @"UpdateSource must be an https:// address or a full folder path (like C:\releases)");
    }
}
