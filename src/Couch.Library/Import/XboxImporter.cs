using System.Xml;
using System.Xml.Linq;
using Couch.Library.Games;

namespace Couch.Library.Import;

/// <summary>
/// EXPERIMENTAL. Installed Xbox app / PC Game Pass games: packaged apps whose package folder
/// holds a MicrosoftGame.config (the GDK game config every Xbox PC game ships with). The
/// packages are listed from the per-user package repository in the registry
/// (HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages),
/// which needs no WinRT. DLC packages (no application of their own) are left out. Games start
/// through the shell: shell:AppsFolder\&lt;family name&gt;!&lt;app id&gt;. Read only.
/// </summary>
/// <remarks>
/// Experimental because the test PC has no installed Xbox game to prove it against, only
/// DLC stubs (which it correctly leaves out). Exit tracking for these games watches the
/// package folder; whether every GDK game's processes run from there is unverified.
///
/// How PC Game Pass lays games out (for whoever proves this on a real install): since 2021
/// the Xbox app installs into &lt;drive&gt;:\XboxGames\&lt;title&gt;\Content (the folder is chosen in
/// the app; each drive's hidden .GamingRoot file names it), and PackageRootFolder points
/// there. Older installs live in C:\Program Files\WindowsApps\&lt;full name&gt;, which ordinary
/// users cannot list (reading fails; reported as a problem). The AppxManifest's Executable is
/// usually gamelaunchhelper.exe; the real game is the config's ExecutableList entry. Add-ons,
/// pre-order trackers and "cross-gen packs" are separate packages with their own
/// MicrosoftGame.config: on the test PC all nine are optional packages that declare a
/// MainPackageDependency and TargetDeviceFamilyForDLC and have no ExecutableList.
/// </remarks>
public sealed class XboxImporter : IGameImporter
{
    public const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <summary>
    /// Packages that carry a game config but are part of Windows' gaming plumbing, not games
    /// (matched against the start of the family name).
    /// </summary>
    public static readonly IReadOnlyList<string> SystemPackagePrefixes =
    [
        "Microsoft.GamingServices", "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay", "Microsoft.XboxIdentityProvider",
        "Microsoft.XboxSpeechToTextOverlay", "Microsoft.Xbox.TCUI", "Microsoft.XboxGameCallableUI", "Microsoft.GamingRuntime",
    ];

    private readonly ILibraryFiles _files;
    private readonly IRegistryReader _registry;

    public XboxImporter(ILibraryFiles files, IRegistryReader registry)
    {
        _files = files;
        _registry = registry;
    }

    public GameStore Store => GameStore.Xbox;
    public bool Experimental => true;

    public static string LaunchUri(string aumid) => @"shell:AppsFolder\" + aumid;

    /// <summary>Name_Version_Arch_ResourceId_PublisherId -> Name_PublisherId (package names cannot hold '_').</summary>
    public static string? FamilyName(string packageFullName)
    {
        var parts = packageFullName.Split('_');
        return parts.Length == 5 && parts[0].Length > 0 && parts[4].Length > 0 ? parts[0] + "_" + parts[4] : null;
    }

    public ImportResult Import()
    {
        var packages = _registry.SubKeys(RegistryHive.CurrentUser, PackagesKey);
        if (packages.Count == 0) return ImportResult.NotInstalled(Store, "xbox: no packaged apps listed in the registry", experimental: true);
        var notes = new List<string>();
        var problems = new List<string>();
        var games = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
        var unread = new List<string>(); // there, but not readable now: not uninstalled
        int withConfig = 0, dlc = 0, system = 0;
        foreach (var fullName in packages)
        {
            string? root = _registry.GetValue(RegistryHive.CurrentUser, PackagesKey + "\\" + fullName, "PackageRootFolder");
            if (string.IsNullOrWhiteSpace(root)) continue;
            root = PathText.Normalize(root);
            string config = PathText.Join(root, "MicrosoftGame.config");
            if (!_files.FileExists(config)) continue;
            withConfig++;
            string? family = FamilyName(fullName);
            if (family is null) { problems.Add($"xbox: cannot read the family name of {fullName}"); continue; }
            if (SystemPackagePrefixes.Any(p => family.StartsWith(p, StringComparison.OrdinalIgnoreCase))) { system++; continue; }
            string manifest = PathText.Join(root, "AppxManifest.xml");
            string? manifestText = null;
            string configText;
            try
            {
                configText = _files.ReadAllText(config);
                if (_files.FileExists(manifest)) manifestText = _files.ReadAllText(manifest);
            }
            catch (Exception ex) { problems.Add($"xbox: could not read {root}: {ex.Message}"); unread.Add(family); continue; }
            var game = Parse(family, root, configText, manifestText, out string? problem, out bool isDlc);
            if (isDlc) { dlc++; continue; }
            if (problem is not null) { problems.Add($"xbox: {fullName}: {problem}"); unread.Add(family); }
            if (game is not null)
            {
                var art = game.Artwork;
                game = game with { Artwork = new GameArtwork(Cover: Existing(art.Cover), Hero: Existing(art.Hero), Icon: Existing(art.Icon)) };
                games.TryAdd(game.StoreId, game);
            }
        }
        notes.Add($"xbox: {packages.Count} packages, {withConfig} with a MicrosoftGame.config, {dlc} of them DLC" + (system > 0 ? $", {system} Windows gaming components" : ""));
        return new(Store, true, [.. games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)], notes, problems, Experimental: true) { UnreadIds = unread };
    }

    /// <summary>
    /// The image file, or its largest scaled variant: packages often ship only
    /// logo.scale-100.png, logo.scale-200.png, ... for a config entry that says logo.png.
    /// </summary>
    private string? Existing(string? path)
    {
        if (path is null) return null;
        if (_files.FileExists(path)) return path;
        string? dir = Path.GetDirectoryName(path);
        if (dir is null) return null;
        string stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        return _files.Files(dir, stem + ".scale-*" + ext)
            .OrderByDescending(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[(stem.Length + ".scale-".Length)..], out int s) ? s : 0)
            .FirstOrDefault();
    }

    /// <summary>One package: its MicrosoftGame.config and AppxManifest.xml.</summary>
    public static Game? Parse(string familyName, string root, string configXml, string? manifestXml, out string? problem, out bool isDlc)
    {
        problem = null;
        isDlc = false;
        XElement config, manifest;
        try
        {
            config = XDocument.Parse(configXml).Root ?? throw new XmlException("empty");
            if (manifestXml is null) { problem = "no AppxManifest.xml"; return null; }
            manifest = XDocument.Parse(manifestXml).Root ?? throw new XmlException("empty");
        }
        catch (XmlException ex) { problem = "unreadable XML: " + ex.Message; return null; }

        // Not games: framework and resource packages, optional packages (add-ons and pre-order
        // stubs declare the game they belong to), DLC configs, and configs with nothing to run.
        bool framework = IsTrue(Descendant(manifest, "Framework")?.Value) || IsTrue(Descendant(manifest, "ResourcePackage")?.Value);
        bool optional = Descendant(manifest, "MainPackageDependency") is not null || Descendant(config, "MainPackageDependency") is not null;
        var executables = Descendants(config, "Executable").Where(e => !string.IsNullOrWhiteSpace((string?)e.Attribute("Name"))).ToList();
        var application = PickApplication(manifest, executables);
        if (framework || optional || Descendant(config, "TargetDeviceFamilyForDLC") is not null || application is null || executables.Count == 0)
        {
            isDlc = true;
            return null;
        }
        string? appId = (string?)application.Attribute("Id");
        if (string.IsNullOrWhiteSpace(appId)) { problem = "the application has no Id"; return null; }

        var visuals = Descendant(config, "ShellVisuals");
        string? name = Readable((string?)visuals?.Attribute("DefaultDisplayName"))
            ?? Readable(Descendant(manifest, "DisplayName")?.Value)
            ?? (string?)Descendant(config, "Identity")?.Attribute("Name")
            ?? familyName;
        // The PC executable the chosen application starts, else the first PC one, else the first.
        var exeEntry = executables.FirstOrDefault(e => string.Equals((string?)e.Attribute("Id"), appId, StringComparison.OrdinalIgnoreCase))
            ?? executables.FirstOrDefault(e => string.Equals((string?)e.Attribute("TargetDeviceFamily"), "PC", StringComparison.OrdinalIgnoreCase))
            ?? executables[0];
        string? exe = (string?)exeEntry.Attribute("Name");
        string? Image(string attribute) => (string?)visuals?.Attribute(attribute) is { Length: > 0 } rel ? PathText.Join(root, rel) : null;

        return new Game
        {
            Id = Game.MakeId(GameStore.Xbox, familyName),
            Store = GameStore.Xbox,
            StoreId = familyName,
            Name = name.Trim(),
            InstallDirectory = root,
            Executable = exe is null ? null : PathText.Join(root, exe),
            Launch = new LaunchTarget(Uri: LaunchUri(familyName + "!" + appId)),
            Experimental = true,
            Artwork = new GameArtwork(
                Cover: Image("Square480x480Logo"),
                Hero: Image("SplashScreenImage"),
                Icon: Image("Square150x150Logo") ?? Image("StoreLogo")),
        };
    }

    /// <summary>
    /// The application to start: the one whose Id matches a config executable, else the first
    /// that shows in the Start menu (helpers say AppListEntry="none"), else the first.
    /// </summary>
    private static XElement? PickApplication(XElement manifest, IReadOnlyList<XElement> executables)
    {
        var apps = Descendants(manifest, "Application").ToList();
        if (apps.Count == 0) return null;
        var ids = executables.Select(e => (string?)e.Attribute("Id")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Listed(XElement app) => !string.Equals((string?)Descendant(app, "VisualElements")?.Attribute("AppListEntry"), "none", StringComparison.OrdinalIgnoreCase);
        return apps.FirstOrDefault(a => ids.Contains((string?)a.Attribute("Id") ?? "") && Listed(a))
            ?? apps.FirstOrDefault(Listed)
            ?? null;
    }

    private static bool IsTrue(string? text) => string.Equals(text?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    // Resource references ("ms-resource:...") cannot be resolved without WinRT.
    private static string? Readable(string? text) =>
        string.IsNullOrWhiteSpace(text) || text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) || text.StartsWith('@') ? null : text;

    private static XElement? Descendant(XElement e, string localName) => Descendants(e, localName).FirstOrDefault();

    private static IEnumerable<XElement> Descendants(XElement e, string localName) =>
        e.DescendantsAndSelf().Where(d => d.Name.LocalName == localName);
}
