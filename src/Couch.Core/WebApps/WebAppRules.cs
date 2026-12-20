using System.Text;

namespace Couch.Core.WebApps;

/// <summary>
/// What may be a web app, and where its things live. A custom app needs a sane name (1 to
/// <see cref="NameMaxLength"/> characters of letters, digits, spaces and a few marks such as
/// "Disney+") and an https address (never http, a file, a user name or a password); its id is
/// made from the name and names its profile folder, so it is kept to safe characters.
/// </summary>
public static class WebAppRules
{
    public const int NameMaxLength = 40;
    public const int UrlMaxLength = 2048;

    /// <summary>Marks a name may hold beside letters, digits and spaces ("Disney+", "Plex: Live TV", "BBC iPlayer").</summary>
    private const string NameMarks = "+&'.,-!():";

    /// <summary>The folder under Maru's data folder that holds one profile folder per app.</summary>
    public const string FolderName = "webapps";

    public static bool IsSafeId(string? id) =>
        id is { Length: > 0 and <= NameMaxLength } && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
        && id[0] != '-' && id[^1] != '-';

    /// <summary>
    /// An address as typed, made whole: spaces trimmed and "https://" put in front of a bare
    /// address ("www.example.com"). An address with another scheme is left as it is, so
    /// <see cref="Validate"/> can say why it is refused.
    /// </summary>
    public static string NormalizeUrl(string? typed)
    {
        string s = (typed ?? "").Trim();
        if (s.Length == 0) return s;
        return s.Contains("://", StringComparison.Ordinal) ? s : "https://" + s;
    }

    /// <summary>Why this name and address cannot be an app (words for the settings window), or null when they can.</summary>
    public static string? Validate(string? name, string? url, IEnumerable<WebApp> existing, string? exceptId = null)
    {
        string n = (name ?? "").Trim();
        if (n.Length == 0) return "Give the app a name.";
        if (n.Length > NameMaxLength) return $"Keep the name to {NameMaxLength} characters or fewer.";
        if (!n.All(c => char.IsLetterOrDigit(c) || c == ' ' || NameMarks.Contains(c))) return "Use letters, numbers and spaces in the name.";
        if (!n.Any(char.IsLetterOrDigit)) return "Use letters, numbers and spaces in the name.";
        if (existing.Any(a => !string.Equals(a.Id, exceptId, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Name.Trim(), n, StringComparison.OrdinalIgnoreCase)))
            return $"There is already an app called {n}.";
        return ValidateUrl(url);
    }

    /// <summary>Why this address cannot be opened as an app, or null when it can.</summary>
    public static string? ValidateUrl(string? url)
    {
        string u = (url ?? "").Trim();
        if (u.Length == 0) return "Type the app's address.";
        if (u.Length > UrlMaxLength) return "That address is too long.";
        if (u.Any(char.IsWhiteSpace)) return "An address has no spaces.";
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri)) return "That is not a web address.";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return "Use an address that starts with https://.";
        if (uri.UserInfo.Length > 0) return "Leave the user name and password out of the address.";
        string host = uri.IdnHost;
        if (host.Length == 0 || (!host.Contains('.') && !uri.IsLoopback)) return "That is not a web address.";
        return null;
    }

    /// <summary>A new id from the name: lowercase letters and digits joined by dashes, unique among <paramref name="existing"/>.</summary>
    public static string MakeId(string name, IEnumerable<WebApp> existing)
    {
        var sb = new StringBuilder();
        foreach (char c in name.Trim().ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9')) sb.Append(c);
            else if (c == '+') sb.Append("plus");
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        string stem = sb.ToString().Trim('-');
        if (stem.Length == 0) stem = "app";
        if (stem.Length > NameMaxLength - 3) stem = stem[..(NameMaxLength - 3)].TrimEnd('-');
        var taken = existing.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string id = stem;
        for (int i = 2; taken.Contains(id); i++) id = $"{stem}-{i}";
        return id;
    }

    /// <summary>
    /// The app's own Edge profile folder: %LOCALAPPDATA%\Maru\webapps\&lt;id&gt;. Its sign-in, cookies and
    /// settings live there, apart from every other app and the desk's Edge.
    /// </summary>
    public static string ProfileFolder(string dataDirectory, string id)
    {
        if (!IsSafeId(id)) throw new ArgumentException($"'{id}' is not a web app id", nameof(id));
        return Path.Combine(dataDirectory, FolderName, id);
    }

    /// <summary>The folder of the fetched and chosen icons: %LOCALAPPDATA%\Maru\webapps\icons.</summary>
    public static string IconsFolder(string dataDirectory) => Path.Combine(dataDirectory, FolderName, "icons");

    /// <summary>
    /// The file for this very picture: &lt;id&gt;-&lt;part of its hash&gt;&lt;ext&gt;. Screens keep pictures in
    /// memory by file name, so another picture under the old name went on showing the old one.
    /// </summary>
    public static string IconFile(string dataDirectory, string id, string extension, ReadOnlySpan<byte> picture)
    {
        string file = IconFile(dataDirectory, id, extension);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(picture))[..8];
        return Path.Combine(Path.GetDirectoryName(file)!, $"{id}-{hash}{Path.GetExtension(file)}");
    }

    /// <summary>The site's own icon is to be fetched: no picture on this PC, and the person did not choose the letter.</summary>
    public static bool WantsIcon(WebApp app, Func<string, bool> fileExists) =>
        !app.UseLetter && (app.IconFile is null || !fileExists(app.IconFile));

    /// <summary>An icon's plain file name: %LOCALAPPDATA%\Maru\webapps\icons\&lt;id&gt;&lt;ext&gt;.</summary>
    public static string IconFile(string dataDirectory, string id, string extension)
    {
        if (!IsSafeId(id)) throw new ArgumentException($"'{id}' is not a web app id", nameof(id));
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        return Path.Combine(IconsFolder(dataDirectory), id + ext.ToLowerInvariant());
    }

    /// <summary>The tile's letter when there is no icon: the name's first letter or digit, in capitals.</summary>
    public static string Monogram(string? name)
    {
        foreach (var rune in (name ?? "").EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) return rune.ToString().ToUpperInvariant();
        return "?";
    }
}
