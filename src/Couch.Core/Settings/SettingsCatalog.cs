using System.Globalization;
using System.Reflection;
using Couch.Core.Displays;
using Couch.Core.Support;

namespace Couch.Core.Settings;

/// <summary>One allowed value of a choice setting, with the words shown for it.</summary>
public sealed record SettingChoice(string Value, string Label);

/// <summary>One setting of CouchSettings as the settings screen sees it.</summary>
public sealed class SettingDescriptor
{
    internal SettingDescriptor(PropertyInfo property, SettingInfoAttribute info, object? defaultValue)
    {
        Property = property;
        Info = info;
        DefaultValue = defaultValue;
        Choices = info.Choices.Select(c =>
        {
            int bar = c.IndexOf('|');
            return bar < 0 ? new SettingChoice(c, c) : new SettingChoice(c[..bar], c[(bar + 1)..]);
        }).ToArray();
        Kind = property.PropertyType == typeof(bool) ? SettingKind.Toggle
            : property.PropertyType == typeof(int) ? SettingKind.Number
            : property.PropertyType == typeof(string[]) ? SettingKind.List
            : Choices.Count > 0 ? SettingKind.Choice
            : SettingKind.Text;
    }

    public PropertyInfo Property { get; }
    public SettingInfoAttribute Info { get; }
    public string Name => Property.Name;
    public string Label => Info.Label;
    public string Help => Info.Help;
    public SettingGroup Group => Info.Group;
    public SettingTier Tier => Info.Tier;
    public SettingKind Kind { get; }
    public IReadOnlyList<SettingChoice> Choices { get; }

    /// <summary>The prototype's default (from a new CouchSettings).</summary>
    public object? DefaultValue { get; }

    public object? Get(CouchSettings settings) => (_get ??= Getter(Property))(settings);

    /// <summary>
    /// The value as a settings row shows it. Only TV type differs from <see cref="Get"/>: with TV
    /// control off (TvControl false, an older choice now made as TV type None) it reads None.
    /// </summary>
    public object? Shows(CouchSettings settings) =>
        Name == nameof(CouchSettings.TvBrand) && !settings.TvControl ? "none" : Get(settings);

    private Func<CouchSettings, object?>? _get;

    /// <summary>
    /// The property's getter as a delegate, made at the first read. PropertyInfo.GetValue builds
    /// a little program per property on its second call (the catalog makes the first): about
    /// 11 ms for every setting at once, when Settings first opens and counts the changed ones per
    /// group; these take about 2 ms. The four types settings have; anything else reads as before.
    /// </summary>
    private static Func<CouchSettings, object?> Getter(PropertyInfo property)
    {
        if (property.GetMethod is not { IsStatic: false } get) return s => property.GetValue(s);
        var type = property.PropertyType;
        if (type == typeof(bool)) { var f = get.CreateDelegate<Func<CouchSettings, bool>>(); return s => f(s); }
        if (type == typeof(int)) { var f = get.CreateDelegate<Func<CouchSettings, int>>(); return s => f(s); }
        if (type == typeof(string)) { var f = get.CreateDelegate<Func<CouchSettings, string>>(); return s => f(s); }
        if (type == typeof(string[])) { var f = get.CreateDelegate<Func<CouchSettings, string[]>>(); return s => f(s); }
        return s => property.GetValue(s);
    }

    public bool IsDefault(CouchSettings settings) => SettingsCatalog.ValuesEqual(Get(settings), DefaultValue);

    /// <summary>A number kept inside the setting's limits.</summary>
    public int Clamp(int value) => Math.Clamp(value, Info.Min, Info.Max);

    /// <summary>
    /// The value as the settings screen shows it on the right of the row, in words people use:
    /// screens by name (<paramref name="screens"/>, by short ID), files and folders by name and
    /// drive, lists as a count of what they hold, words in capitals in sentence case.
    /// </summary>
    public string Format(object? value, IReadOnlyDictionary<string, string>? screens = null) => value switch
    {
        bool b => b ? "On" : "Off",
        0 when Name == nameof(CouchSettings.SurroundTvVolumeAt) => "Taken from the TV at the next film",
        // A number whose 0 means off says so: "Off", not "0 min".
        0 when Info.EmptyText.Length > 0 => Info.EmptyText,
        int i => Info.Unit.Length == 0 ? i.ToString(CultureInfo.InvariantCulture)
            : Info.Unit == "%" ? i.ToString(CultureInfo.InvariantCulture) + "%" // "35%", as English writes it
            : $"{i.ToString(CultureInfo.InvariantCulture)} {Info.Unit}",
        string[] { Length: 0 } => Info.EmptyText.Length > 0 ? Info.EmptyText : "None",
        string[] list when Info.IsScreen => list.Length <= 2
            ? string.Join(" and ", list.Select(id => ScreenNames.For(id, screens)))
            : PlainWords.Count(list.Length, "screen", "screens"),
        // Sound devices by count, never their Windows IDs: "1 device".
        string[] list when Info.IsPassthroughDevices => PlainWords.Count(list.Length, Noun(0), Noun(1)),
        string[] list when list.Length == 1 => Item(list[0]),
        string[] list => PlainWords.Count(list.Length, Noun(0), Noun(1)),
        string s when Kind == SettingKind.Choice =>
            Choices.FirstOrDefault(c => string.Equals(c.Value, s, StringComparison.OrdinalIgnoreCase))?.Label ?? s,
        string { Length: 0 } => Info.EmptyText.Length > 0 ? Info.EmptyText : "Not set",
        string s when Info.IsScreen => ScreenNames.For(s, screens),
        string s when Info.IsPadCombo => Couch.Core.Input.PadCombo.Parse(s) is { Combo: { } combo } ? Couch.Core.Input.PadCombo.Show(combo.Buttons) : s,
        string s when Info.IsSessionAction => Couch.Core.Links.SessionActions.Describe(s),
        string s when Info.IsController => PlainWords.Controller(s),
        string s when Info.IsProgram => PlainWords.ProgramPlace(s),
        string s when Info.IsSoundDevice => Couch.Core.Setup.SwitchPreview.DeviceName(s),
        string s when Info.IsUpdateSource => PlainWords.UpdateSource(s),
        // Surround's three numbers, front, left and right: "0, 0, 322 ms", "All at 0 dB".
        string s when Info.IsSurroundSync && Name == nameof(CouchSettings.SurroundLevels) =>
            Couch.Core.Audio.Surround.SurroundAuto.ParseLevels(s) is var l && l.All(v => v == 0) ? "All at 0 dB" : string.Join(", ", l) + " dB",
        string s when Name == nameof(CouchSettings.SurroundChannelLevels) =>
            Couch.Core.Audio.Surround.SurroundAuto.ParseChannelLevels(s) is var ch && ch.All(v => v == 0) ? "All at 0 dB" : string.Join(", ", ch) + " dB",
        string s when Info.IsSurroundSync => string.Join(", ", Couch.Core.Audio.Surround.SurroundAuto.ParseDelays(s)) + " ms",
        string when Info.IsCommand => "Set for this TV",
        string s => Item(s),
        null => "",
        _ => value.ToString() ?? "",
    };

    /// <summary>The value as it is stored, for the log: IDs, paths and lists in full.</summary>
    public string LogText(object? value) => value switch
    {
        string[] list => "[" + string.Join(", ", list) + "]",
        bool or int => Format(value),
        // An address often holds its own password.
        string s when Info.IsSessionAction => Couch.Core.Links.SessionActions.Describe(s),
        string when Kind == SettingKind.Choice => Format(value),
        null => "",
        _ => value.ToString() ?? "",
    };

    /// <summary>One item of a text or list setting as a row shows it.</summary>
    public string Item(string item) =>
        Info.IsProgram ? PlainWords.ProgramPlace(item)
        : Info.IsPath ? PlainWords.Place(item)
        : Info.IsProcess ? PlainWords.ProgramName(item)
        : Info.ShownInCapitals ? PlainWords.SentenceCase(item)
        : item;

    private string Noun(int which)
    {
        var parts = (Info.ItemNoun.Length > 0 ? Info.ItemNoun : "item|items").Split('|');
        return parts[Math.Min(which, parts.Length - 1)];
    }

    /// <summary>On a settings screen now, in this build and on this PC (<see cref="SettingsEnvironment.Current"/>).</summary>
    public bool Shown(CouchSettings settings) => Shown(settings, SettingsEnvironment.Current);

    /// <summary>
    /// On a settings screen now: not retired (NoLongerShown), not waiting for a real value
    /// (HiddenUntilSet), not a Tester setting outside a tester build, and applying now
    /// (<see cref="SettingVisibility"/>: a TV's own rows for that TV, a switch's tuning while it is on).
    /// </summary>
    public bool Shown(CouchSettings settings, SettingsEnvironment env) =>
        !Info.NoLongerShown
        && (!Info.HiddenUntilSet || HasRealValue(Get(settings)))
        && (Tier != SettingTier.Tester || env.Tester)
        && SettingVisibility.Applies(this, settings, env);

    /// <summary>
    /// Surround's own settings live on the "Surround from several speakers" page, behind its one
    /// row in Sound (More options), not as a dozen rows on the Sound page.
    /// </summary>
    public bool OnSurroundPage => Name.StartsWith("Surround", StringComparison.Ordinal) && Name != nameof(CouchSettings.SurroundAuto);

    /// <summary>On the Updates page, with checking and installing, not on its group's page.</summary>
    public bool OnUpdatesPage => Info.IsUpdateSource || Name == nameof(CouchSettings.GetTestVersions);

    /// <summary>A value someone set on purpose: not empty, and not an example address.</summary>
    public static bool HasRealValue(object? value) => value switch
    {
        string s => s.Trim().Length > 0 && !s.Contains("/owner/", StringComparison.OrdinalIgnoreCase),
        string[] list => list.Length > 0,
        _ => value is not null,
    };
}

/// <summary>
/// Every setting of CouchSettings with its SettingInfo, in the order the properties are
/// declared. The settings screen is built from this, so it always covers every setting.
/// </summary>
public static class SettingsCatalog
{
    private static readonly CouchSettings Defaults = new();

    /// <summary>Settings that have no SettingInfo (must be empty; a test checks).</summary>
    public static IReadOnlyList<string> Missing { get; }

    public static IReadOnlyList<SettingDescriptor> All { get; }

    static SettingsCatalog()
    {
        var all = new List<SettingDescriptor>();
        var missing = new List<string>();
        foreach (var p in SettingsLoader.Properties)
        {
            var info = p.GetCustomAttribute<SettingInfoAttribute>();
            if (info is null) { missing.Add(p.Name); continue; }
            all.Add(new SettingDescriptor(p, info, p.GetValue(Defaults)));
        }
        All = all;
        Missing = missing;
    }

    public static IReadOnlyList<SettingGroup> Groups { get; } = Enum.GetValues<SettingGroup>();

    public static SettingDescriptor Get(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException("no setting called " + name);

    public static IReadOnlyList<SettingDescriptor> InGroup(SettingGroup group) => All.Where(d => d.Group == group).ToArray();

    /// <summary>The words on the row that opens a page's More settings.</summary>
    public const string MoreTitle = "More options";

    /// <summary>The Tester page's title: every Tester setting, in tester builds only.</summary>
    public const string TesterTitle = "Tester";

    /// <summary>The Updates page's title.</summary>
    public const string UpdatesTitle = "Updates";

    public const string TesterHelp = "Engine tuning, timing and workarounds, for testing. Only in tester builds.";

    /// <summary>Where a setting is found, for Find a setting: "Sound", "Watching › Subtitles", "Sound › More options", "Tester".</summary>
    public static string Place(SettingDescriptor d)
    {
        if (d.Tier == SettingTier.Tester) return TesterTitle;
        if (d.OnUpdatesPage) return UpdatesTitle;
        string page = GroupLabel(d.Group);
        if (SettingSections.Of(d) is { } section) return section.InMore ? $"{page} › {MoreTitle} › {section.Title}" : $"{page} › {section.Title}";
        return d.Tier == SettingTier.More ? $"{page} › {MoreTitle}" : page;
    }

    /// <summary>
    /// Find a setting: the settings whose label, help, page or sub page name hold every
    /// word of <paramref name="query"/> (case and accents ignored; a word matches the start of a
    /// word, so "anim" finds "window animations"). Label matches come first, then the rest, each
    /// in the screen's order. Settings hidden until set (<see cref="SettingDescriptor.Shown"/>) are
    /// left out when <paramref name="settings"/> is given. An empty query finds nothing.
    /// </summary>
    public static IReadOnlyList<SettingDescriptor> Find(string query, CouchSettings? settings = null)
    {
        var words = Words(query);
        if (words.Count == 0) return [];
        var found = All.Where(d => settings is null || d.Shown(settings))
            .Select((d, i) => (d, i, label: Holds(Words(d.Label), words), any: Holds(Words(d.Label + " " + d.Help + " " + GroupLabel(d.Group) + " " + SettingSections.Of(d)?.Title), words)))
            .Where(x => x.any)
            .OrderBy(x => x.label ? 0 : 1).ThenBy(x => (int)x.d.Group).ThenBy(x => x.i);
        return found.Select(x => x.d).ToArray();
    }

    /// <summary>Whether Find a setting finds a row with these words that is not a setting in the file (start with Windows).</summary>
    public static bool Finds(string query, string text) => Words(query) is { Count: > 0 } words && Holds(Words(text), words);

    private static bool Holds(IReadOnlyList<string> text, IReadOnlyList<string> words) => words.All(w => text.Any(t => t.StartsWith(w, StringComparison.Ordinal)));

    private static List<string> Words(string text)
    {
        string plain = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.Split(plain, @"[^\p{L}\p{Nd}]+").Where(w => w.Length > 0).ToList();
    }

    /// <summary>
    /// The whole way to a setting, for a text that sends someone there: "Settings › Picture and TV ›
    /// More options › TV connection tool". Read from the catalog, so it never names a page that has moved.
    /// </summary>
    public static string WayTo(string name) => Get(name) is var d ? $"Settings › {Place(d)} › {d.Label}" : "";

    public static string GroupLabel(SettingGroup group) => group switch
    {
        SettingGroup.PictureAndTv => "Picture and TV",
        SettingGroup.Sound => "Sound",
        SettingGroup.Watching => "Watching",
        SettingGroup.GamesAndApps => "Games and apps",
        SettingGroup.ControllersAndRemote => "Controllers and remote",
        SettingGroup.Look => "Look",
        SettingGroup.Profiles => "Profiles",
        _ => group.ToString(),
    };

    public static string GroupHelp(SettingGroup group) => group switch
    {
        SettingGroup.PictureAndTv => "Your TV and how the picture gets to it.",
        SettingGroup.Sound => "Where the sound plays, and the interface clicks.",
        SettingGroup.Watching => "Your films and shows, languages and subtitles.",
        SettingGroup.GamesAndApps => "Your games, and the apps on Home.",
        SettingGroup.ControllersAndRemote => "Controllers, the phone remote, the screensaver and the sleep timer.",
        SettingGroup.Look => "Colours, text size, motion and the clock.",
        SettingGroup.Profiles => "Who's watching, and what a Kids profile sees.",
        _ => "",
    };

    /// <summary>A copy of the settings (lists copied too), so a change never alters the original.</summary>
    public static CouchSettings Clone(CouchSettings settings)
    {
        var copy = new CouchSettings();
        foreach (var p in SettingsLoader.Properties)
        {
            object? v = p.GetValue(settings);
            p.SetValue(copy, v is string[] list ? list.ToArray() : v);
        }
        return copy;
    }

    /// <summary>
    /// A copy with one setting changed. Numbers are kept inside their limits; a value of the
    /// wrong type throws (the screen never offers one).
    /// </summary>
    public static CouchSettings With(CouchSettings settings, string name, object? value)
    {
        var d = Get(name);
        value = d.Kind switch
        {
            SettingKind.Number => d.Clamp(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            SettingKind.List => ((IEnumerable<string>?)value ?? []).ToArray(),
            SettingKind.Text or SettingKind.Choice => (string?)value ?? "",
            _ => value,
        };
        if (value is null || !d.Property.PropertyType.IsInstanceOfType(value))
            throw new ArgumentException($"{name} needs a {d.Property.PropertyType.Name}");
        var copy = Clone(settings);
        d.Property.SetValue(copy, value);
        return copy;
    }

    /// <summary>The settings that differ between two sets of settings, in declaration order.</summary>
    public static IReadOnlyList<SettingDescriptor> Differences(CouchSettings a, CouchSettings b) =>
        All.Where(d => !ValuesEqual(d.Get(a), d.Get(b))).ToArray();

    public static bool ValuesEqual(object? a, object? b) => (a, b) switch
    {
        (string[] x, string[] y) => x.SequenceEqual(y, StringComparer.Ordinal),
        _ => Equals(a, b),
    };
}
