using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.IO;

namespace Couch.Core.Settings;

public enum SettingSource
{
    /// <summary>Not set anywhere; the built-in default.</summary>
    Default,
    /// <summary>Read from %LOCALAPPDATA%\Maru\settings.json.</summary>
    SettingsJson,
}

public sealed record SettingsLoadResult(
    CouchSettings Settings,
    IReadOnlyDictionary<string, SettingSource> Sources,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// settings.json exists but could not be read or is not a JSON object, so every setting is
    /// a default. Live settings ignore such a load (the file may be half written) rather than
    /// putting every default in place.
    /// </summary>
    public bool FileUnreadable { get; init; }

    /// <summary>
    /// Part of <see cref="FileUnreadable"/>: the file could not be opened just now (another
    /// program holds it, access refused), as against a file that was read and is damaged. A save
    /// built on this load would write defaults over settings that are fine, so the settings
    /// screens refuse it; over a damaged file a save is allowed (SettingsWriter keeps the
    /// damaged file as settings.json.unreadable), or the screens could never save again.
    /// </summary>
    public bool ReadFailed { get; init; }

    /// <summary>
    /// Settings that settings.json sets to a value of the wrong kind or one
    /// SettingValidation refuses: each uses its default instead, with a warning. The file is
    /// left as it is. The settings screens show a calm notice (SettingValidation.NoticeText).
    /// </summary>
    public IReadOnlyList<string> NotValid { get; init; } = [];
}

/// <summary>
/// Loads settings.json over the defaults. A missing file or missing keys mean defaults;
/// unknown keys and wrong value types are ignored with a warning; a file that is not valid
/// JSON means all defaults (and the file is left as it is so nothing the user wrote is lost).
/// The caller logs Notes and Warnings.
/// </summary>
public sealed class SettingsLoader(IFileSystem files, IAppPaths paths)
{
    public static readonly IReadOnlyList<PropertyInfo> Properties =
        typeof(CouchSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .ToArray();

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // Keep "VID_045E&PID_0B13" readable in a file people edit by hand.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public SettingsLoadResult Load()
    {
        var settings = new CouchSettings();
        var sources = Properties.ToDictionary(p => p.Name, _ => SettingSource.Default);
        var notes = new List<string>();
        var warnings = new List<string>();

        var notValid = new List<string>();
        bool unreadable = false, readFailed = false;
        if (files.FileExists(paths.SettingsFile))
        {
            unreadable = !ApplyJsonFile(settings, sources, notes, warnings, notValid, out readFailed);
        }
        else
        {
            notes.Add($"no settings file at {paths.SettingsFile}; using defaults");
        }

        return new SettingsLoadResult(settings, sources, notes, warnings) { FileUnreadable = unreadable, ReadFailed = readFailed, NotValid = notValid };
    }

    /// <summary>False when the file could not be used at all (every setting stays a default).</summary>
    private bool ApplyJsonFile(CouchSettings settings, Dictionary<string, SettingSource> sources, List<string> notes, List<string> warnings, List<string> notValid, out bool readFailed)
    {
        readFailed = false;
        string text;
        try
        {
            text = files.ReadAllText(paths.SettingsFile);
        }
        catch (Exception ex)
        {
            readFailed = true;
            warnings.Add($"could not read {paths.SettingsFile} ({ex.Message}); using defaults for everything");
            return false;
        }

        List<KeyValuePair<string, JsonNode?>>? root;
        try
        {
            root = TopLevel(text);
        }
        catch (JsonException ex)
        {
            warnings.Add($"{paths.SettingsFile} is not valid JSON ({ex.Message}); using defaults for everything. The file was left unchanged.");
            return false;
        }

        if (root is null)
        {
            warnings.Add($"{paths.SettingsFile} does not hold a JSON object {{ ... }}; using defaults for everything. The file was left unchanged.");
            return false;
        }

        int applied = Apply(settings, sources, root, SettingSource.SettingsJson, "settings.json", warnings, notValid);
        foreach (var line in Migrate(settings, sources, root)) notes.Add(line);
        foreach (var line in KeepAsItWas(settings, sources, root)) notes.Add(line);
        notes.Add($"loaded {paths.SettingsFile}: {applied} setting(s) set, the rest are defaults");
        return true;
    }

    /// <summary>
    /// The top-level names and values of settings.json in file order, null when it is not an object.
    /// A name written twice stays twice (a later good value wins, as in SettingsPeek):
    /// a JsonObject refuses a repeated name with an ArgumentException on its first read, which took
    /// every program that loads settings down over one pasted line.
    /// </summary>
    private static List<KeyValuePair<string, JsonNode?>>? TopLevel(string text)
    {
        using var document = JsonDocument.Parse(text, DocumentOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        var values = new List<KeyValuePair<string, JsonNode?>>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var element = property.Value.Clone(); // the document is let go below
            JsonNode? node = element.ValueKind switch
            {
                JsonValueKind.Object => JsonObject.Create(element),
                JsonValueKind.Array => JsonArray.Create(element),
                _ => JsonValue.Create(element),
            };
            values.Add(new(property.Name, node));
        }
        return values;
    }

    /// <summary>
    /// Settings that were dropped. MultiMonitorTool: the screens now move with Windows' own
    /// display settings (WindowsDisplaySteps), so the path to NirSoft's tool is not needed.
    /// RestoreFrontendEarly, PlayniteFullscreenExe and BigPictureWindowTitle: Maru no longer
    /// opens Playnite or Steam Big Picture as its library app (2026-12-14).
    /// </summary>
    public static readonly IReadOnlySet<string> Retired = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "MultiMonitorTool", "RestoreFrontendEarly", "PlayniteFullscreenExe", "BigPictureWindowTitle",
    };

    /// <summary>
    /// Switches that became part of another setting (2026-12-20, the settings clean-up): an older
    /// settings.json still has them, and <see cref="Migrate"/> carries their values over, so the
    /// person's choices stay as they were. The next save writes the new setting in their place.
    /// QuickMenuShowsTime now follows HomeShowsClock ("Show the clock") and is only passed over.
    /// </summary>
    public static readonly IReadOnlySet<string> Merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SkipIntro", "SkipIntroAutomatically", "UiSounds", "SurroundMusic", "SurroundAiSplit", "SurroundUpmixStyle", "QuickMenuShowsTime",
    };

    /// <summary>
    /// Carries the merged switches' values (<see cref="Merged"/>) over to the settings that replaced
    /// them, unless the file sets the new one itself. Returns a line for the log per setting carried over.
    /// </summary>
    internal static IReadOnlyList<string> Migrate(CouchSettings settings, Dictionary<string, SettingSource> sources, IEnumerable<KeyValuePair<string, JsonNode?>> values)
    {
        var old = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, node) in values)
        {
            if (Merged.Contains(key)) old[key] = node;
            else given.Add(key);
        }
        var lines = new List<string>();
        if (old.Count == 0) return lines;
        bool? Flag(string name) => old.TryGetValue(name, out var n) && n is JsonValue v && v.TryGetValue(out bool b) ? b : null;
        string? Text(string name) => old.TryGetValue(name, out var n) && n is JsonValue v && v.TryGetValue(out string? t) ? t : null;
        void Set(string name, object value, string why)
        {
            var p = Properties.First(x => x.Name == name);
            p.SetValue(settings, value);
            sources[name] = SettingSource.SettingsJson;
            lines.Add($"settings.json: {why}: {name} = {value}");
        }

        bool? skip = Flag("SkipIntro"), skipAuto = Flag("SkipIntroAutomatically");
        if ((skip is not null || skipAuto is not null) && !given.Contains(nameof(CouchSettings.SkipIntros)))
            Set(nameof(CouchSettings.SkipIntros), skip == false ? "off" : skipAuto == true ? "auto" : "offer", "Skip intro and Skip intros by themselves are one setting now");

        if (Flag("UiSounds") == false && settings.UiSoundVolume > 0)
            Set(nameof(CouchSettings.UiSoundVolume), 0, "Interface sounds were off; their volume is the switch now");

        bool? split = Flag("SurroundAiSplit");
        string? style = Text("SurroundUpmixStyle");
        if ((split is not null || style is not null || Flag("SurroundMusic") is not null) && !given.Contains(nameof(CouchSettings.SurroundUpmix)))
            Set(nameof(CouchSettings.SurroundUpmix), split == false ? "off" : string.Equals(style?.Trim(), "ai", StringComparison.OrdinalIgnoreCase) ? "ai" : "receiver",
                "the surround music and upmix switches are one setting now");
        return lines;
    }

    /// <summary>
    /// Settings whose default went from on to off after people were using them (1.0.5). SettingsWriter
    /// always writes these, so a settings.json without one is from before, and
    /// <see cref="KeepAsItWas"/> leaves it the way that person had it.
    /// </summary>
    public static readonly IReadOnlySet<string> AlwaysWritten = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(CouchSettings.AutoHdrInCouchMode), nameof(CouchSettings.MusicTab),
    };

    /// <summary>What Music keeps of Spotify's shelves, made once someone is signed in (Pages/Music).</summary>
    private string MusicShelves => Path.Combine(paths.DataDirectory, "spotify", "shelves.json");

    /// <summary>An older settings.json: Auto HDR in couch mode stays on, and the Music tab stays for whoever signed in to Spotify.</summary>
    private IReadOnlyList<string> KeepAsItWas(CouchSettings settings, Dictionary<string, SettingSource> sources, List<KeyValuePair<string, JsonNode?>> values)
    {
        var lines = new List<string>();
        void On(string name, string why)
        {
            if (values.Any(v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase))) return;
            Properties.First(p => p.Name == name).SetValue(settings, true);
            sources[name] = SettingSource.SettingsJson;
            lines.Add($"settings.json: from before {name} was off by default; {why}: {name} = True");
        }
        On(nameof(CouchSettings.AutoHdrInCouchMode), "it stays on");
        if (files.FileExists(MusicShelves)) On(nameof(CouchSettings.MusicTab), "Spotify was used, so the tab stays");
        return lines;
    }

    /// <summary>
    /// Frontend values older versions allowed. A file that still says one of them gets Maru's
    /// own library (couch), logged but with no notice on the settings screens: it was a choice
    /// the person made, not a mistake in the file.
    /// </summary>
    public static readonly IReadOnlySet<string> RetiredFrontends = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "playnite", "steam" };

    /// <summary>Applies the keys of <paramref name="values"/>; returns how many were accepted.</summary>
    private static int Apply(
        CouchSettings settings,
        Dictionary<string, SettingSource> sources,
        IEnumerable<KeyValuePair<string, JsonNode?>> values,
        SettingSource source,
        string where,
        List<string> warnings,
        List<string> notValid,
        JsonObject? accepted = null)
    {
        int count = 0;
        foreach (var (key, node) in values)
        {
            var prop = Properties.FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
            if (prop is null)
            {
                // A setting Maru no longer needs is passed over quietly: nothing is wrong with the file.
                if (!Retired.Contains(key) && !Merged.Contains(key)) warnings.Add($"{where}: unknown setting '{key}' ignored");
                continue;
            }

            if (prop.Name == nameof(CouchSettings.Frontend) && node is JsonValue fv && fv.TryGetValue(out string? old) && RetiredFrontends.Contains(old))
            {
                warnings.Add($"{where}: Frontend = {old} is no longer offered; {Brand.AppName}'s own library opens instead");
                continue;
            }

            if (!TryConvert(node, prop.PropertyType, out object? value))
            {
                warnings.Add($"{where}: {prop.Name} should be {Describe(prop.PropertyType)} but is {node?.ToJsonString() ?? "null"}; using the default");
                if (!notValid.Contains(prop.Name)) notValid.Add(prop.Name);
                continue;
            }

            // The same rules as the settings screens (SettingValidation): a hand edit, an import
            // or an older version cannot put a value into the session rules that they refuse.
            var descriptor = SettingsCatalog.Get(prop.Name);
            if (SettingValidation.Problem(descriptor, value) is { } problem)
            {
                string fallback = descriptor.LogText(descriptor.DefaultValue);
                warnings.Add($"{where}: {prop.Name} = {node!.ToJsonString(WriteOptions).ReplaceLineEndings(" ")} is not allowed ({SettingValidation.Rule(descriptor)}: {problem.TrimEnd('.')}); using {(fallback.Length == 0 ? "the default (empty)" : fallback)}");
                if (!notValid.Contains(prop.Name)) notValid.Add(prop.Name);
                continue;
            }
            notValid.Remove(prop.Name); // a later good value for the same key wins

            prop.SetValue(settings, value);
            sources[prop.Name] = source;
            if (accepted is not null) accepted[prop.Name] = node!.DeepClone();
            count++;
        }
        return count;
    }

    private static bool TryConvert(JsonNode? node, Type type, out object? value)
    {
        value = null;
        if (node is null) return false;
        try
        {
            // Be strict: no "3" for a number, no 1 for true. A wrong type is a mistake worth a warning.
            var kind = node.GetValueKind();
            bool kindOk = type == typeof(string) ? kind == JsonValueKind.String
                : type == typeof(int) ? kind == JsonValueKind.Number
                : type == typeof(bool) ? kind is JsonValueKind.True or JsonValueKind.False
                : type == typeof(string[]) ? kind == JsonValueKind.Array && node.AsArray().All(i => i?.GetValueKind() == JsonValueKind.String)
                : false;
            if (!kindOk) return false;
            // Read straight from the node: JsonSerializer built its reflection metadata for each
            // type on the first read, about 20 ms of every program's start (the shell reads settings
            // before its first frame). The same values and the same refusals (a 3.5 or a number past
            // int's range throws FormatException, caught below).
            if (type == typeof(int))
            {
                // A number may come as long; settings.json's are JSON numbers.
                var number = node.AsValue();
                if (number.TryGetValue(out int i)) value = i;
                else if (number.TryGetValue(out long l) && l is >= int.MinValue and <= int.MaxValue) value = (int)l;
                else return false;
                return true;
            }
            value = type == typeof(string) ? node.GetValue<string>()
                : type == typeof(bool) ? node.GetValue<bool>()
                : node.AsArray().Select(i => i!.GetValue<string>()).ToArray();
            return value is not null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Describe(Type t) =>
        t == typeof(string) ? "text" :
        t == typeof(int) ? "a whole number" :
        t == typeof(bool) ? "true or false" :
        t == typeof(string[]) ? "a list of text" : t.Name;

    /// <summary>One line per setting: name = value (where it came from). For `maru-agent check settings`.</summary>
    public static IEnumerable<string> Describe(SettingsLoadResult result)
    {
        int width = Properties.Max(p => p.Name.Length);
        foreach (var prop in Properties)
        {
            var d = SettingsCatalog.Get(prop.Name);
            // What a session runs is shown as in the log: its address often holds its own password.
            object? held = d.Info.IsSessionAction ? d.LogText(prop.GetValue(result.Settings)) : prop.GetValue(result.Settings);
            string value = JsonSerializer.Serialize(held, prop.PropertyType, WriteOptions)
                .ReplaceLineEndings(" ");
            value = System.Text.RegularExpressions.Regex.Replace(value, @"\s+", " ");
            string source = result.Sources[prop.Name] switch
            {
                SettingSource.SettingsJson => "settings.json",
                _ => "default",
            };
            yield return $"{prop.Name.PadRight(width)} = {value}  ({source})";
        }
    }
}
