using System.Text.Json;
using System.Text.Json.Serialization;
using Couch.Core.IO;

namespace Couch.Core.WebApps;

/// <summary>
/// The web apps, kept in %LOCALAPPDATA%\Maru\webapps.json: Maru's own (<see cref="WebAppCatalog"/>),
/// of which only whether each is on Home and its icon are saved (the name, address and colour come
/// from this version of Maru), then the person's own in the order they were added. No file: the
/// built-in apps, all on Home. A file that cannot be read is left alone and the built-in apps are
/// used (<see cref="Problem"/> says why); it is only replaced when the person changes the list.
/// </summary>
public sealed class WebAppList(IFileSystem files, string path)
{
    public const string FileName = "webapps.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static WebAppList For(IFileSystem files, IAppPaths paths) => new(files, Path.Combine(paths.DataDirectory, FileName));

    public string FilePath => path;

    /// <summary>Why the file could not be read the last time (it is then not used), or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Every app, built-in ones first in the catalog's order, then the person's own.</summary>
    public IReadOnlyList<WebApp> Load()
    {
        Problem = null;
        _heldAtLoad = false;
        Stored? stored = null;
        try
        {
            if (files.FileExists(path)) stored = JsonSerializer.Deserialize<Stored>(files.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Problem = ex.Message;
            _heldAtLoad = Couch.Core.Profiles.ProfileStore.IsHeld(ex);
        }
        return Merge(stored);
    }

    // The last Load could not open the file, so a list built from it has the built-in apps alone.
    private volatile bool _heldAtLoad;

    /// <summary>
    /// The last <see cref="Load"/> could not open the file (another program held it): a list built
    /// from that load is the built-in apps alone, and <see cref="Save"/> refuses it until a load succeeds.
    /// </summary>
    public bool LastLoadHeld => _heldAtLoad;

    /// <summary>Throws when the last load could not open the file (see <see cref="LastLoadHeld"/>).</summary>
    public void ThrowIfLastLoadHeld()
    {
        // A list read while a scan held the file, saved once the
        // scan let go, passed the check at the save and wrote the person's own apps away.
        if (_heldAtLoad) throw new IOException($"{FileName} could not be read when the list was; nothing saved, so nothing in it is lost");
    }

    /// <summary>The apps on Home's Apps row, in the list's order.</summary>
    public IReadOnlyList<WebApp> OnHome() => [.. Load().Where(a => a.OnHome)];

    public WebApp? Find(string id) => Load().FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the whole list (built-in apps keep only their own settings).</summary>
    public void Save(IEnumerable<WebApp> apps)
    {
        var list = apps.ToList();
        ThrowIfLastLoadHeld();
        var stored = new Stored
        {
            BuiltIn = [.. list.Where(a => a.BuiltIn).Select(a => new StoredBuiltIn { Id = a.Id, OnHome = a.OnHome, IconFile = a.IconFile, UseLetter = a.UseLetter })],
            Custom = [.. list.Where(a => !a.BuiltIn).Select(a => new StoredApp { Id = a.Id, Name = a.Name, Url = a.Url, Tint = a.Tint.Length > 0 ? a.Tint : null, IconFile = a.IconFile, UseLetter = a.UseLetter, OnHome = a.OnHome })],
        };
        Couch.Core.Profiles.ProfileStore.StillReadable(files, path, FileName); // a held file is never written over with a list read as empty
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) files.CreateDirectory(dir);
        files.WriteAllText(path, JsonSerializer.Serialize(stored, Json));
        Problem = null;
    }

    private static IReadOnlyList<WebApp> Merge(Stored? stored)
    {
        var apps = new List<WebApp>();
        foreach (var b in WebAppCatalog.BuiltIns)
        {
            var mine = stored?.BuiltIn?.FirstOrDefault(s => string.Equals(s.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            apps.Add(mine is null ? b : b with { OnHome = mine.OnHome, IconFile = string.IsNullOrWhiteSpace(mine.IconFile) ? null : mine.IconFile, UseLetter = mine.UseLetter });
        }
        foreach (var c in stored?.Custom ?? [])
        {
            // A hand edit that would not pass Add is left out rather than opened (never http, never an unsafe folder name).
            if (!WebAppRules.IsSafeId(c.Id) || c.Name is null || c.Url is null || apps.Any(a => string.Equals(a.Id, c.Id, StringComparison.OrdinalIgnoreCase))) continue;
            if (WebAppRules.ValidateUrl(c.Url) is not null) continue;
            apps.Add(new WebApp
            {
                Id = c.Id!,
                Name = c.Name.Trim(),
                Url = c.Url.Trim(),
                Tint = IsColour(c.Tint) ? c.Tint! : "",
                IconFile = string.IsNullOrWhiteSpace(c.IconFile) ? null : c.IconFile,
                UseLetter = c.UseLetter,
                OnHome = c.OnHome,
            });
        }
        return apps;
    }

    private static bool IsColour(string? s) =>
        s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);

    private sealed class Stored
    {
        public List<StoredBuiltIn>? BuiltIn { get; set; }
        public List<StoredApp>? Custom { get; set; }
    }

    private sealed class StoredBuiltIn
    {
        public string? Id { get; set; }
        public bool OnHome { get; set; } = true;
        public string? IconFile { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool UseLetter { get; set; }
    }

    private sealed class StoredApp
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Url { get; set; }
        public string? Tint { get; set; }
        public string? IconFile { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool UseLetter { get; set; }

        public bool OnHome { get; set; } = true;
    }
}
