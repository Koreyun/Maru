using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Settings;
using Couch.Shell.Pages.Settings;

namespace Couch.Shell.Desk;

/// <summary>How the desk window edits a setting: the desktop control for its kind.</summary>
public enum DeskEditorKind
{
    /// <summary>A switch (bool).</summary>
    Toggle,
    /// <summary>A number box with up and down (int, inside Min and Max).</summary>
    Number,
    /// <summary>A dropdown of the setting's choices.</summary>
    Choice,
    /// <summary>A text box.</summary>
    Text,
    /// <summary>A text box with Browse… for a program file.</summary>
    ProgramFile,
    /// <summary>A text box with Browse… for a folder.</summary>
    Folder,
    /// <summary>A list with Add and Remove.</summary>
    List,
    /// <summary>A list of folders: Add folder… opens the folder picker.</summary>
    FolderList,
}

/// <summary>Settings that stand together in a section, under a title ("Subtitles"); "" for the page's own.</summary>
public sealed record DeskPart(string Title, IReadOnlyList<DeskSetting> Settings);

/// <summary>One part of the window, a row on the left: a settings group, Updates, or About.</summary>
public sealed record DeskSection(string Key, string Title, string Help, SettingGroup? Group)
{
    public const string UpdatesKey = "updates", AboutKey = "about", SetupKey = "setup", TesterKey = "tester";
}

/// <summary>
/// The desk's settings window without Avalonia: the sections on the left and, for each, one
/// editor per setting, all from SettingsCatalog (a new setting with its SettingInfo appears here
/// by itself). Every change is saved through the same SettingsViewModel as the TV's settings
/// screen, so the same validation (SettingValidation) and the same settings.json writer apply,
/// and the agent's live settings watcher picks it up. The same pages, tiers and rules as the TV
/// (a page's Everyday settings, then its More options; Tester settings on the Tester page of a
/// tester build; rows only when they apply), except that the update source can be set here before
/// it has a value.
/// </summary>
public sealed class DeskSettingsModel
{
    private readonly SettingsViewModel _vm;
    private readonly Dictionary<string, DeskSetting> _settings = new(StringComparer.OrdinalIgnoreCase);

    public const string RestartHintText = "Restart needed";
    public const string RestartHelpText = $"Applies after {Couch.Core.Brand.AppName} restarts.";
    public const string Title = $"{Couch.Core.Brand.AppName} settings";
    public const string Subtitle = "Changes are saved as you make them.";

    public const string SetupTitle = $"Set up {Couch.Core.Brand.AppName}";
    public const string SetupHelp = "Which screen is the TV and which are the desk, the TV's input, the sound and the controller, in nine steps. Nothing switches while setup runs.";
    public const string NotSetUpText = $"Not set up yet. Couch mode starts only after setup, so {Couch.Core.Brand.AppName} never uses another PC's screens.";
    public const string StartSetupLabel = "Start setup", SetUpAgainLabel = "Set up again";

    /// <param name="setup">Whether this PC is set up (Couch.Core.Setup.FirstRun). Null: set up (screenshots, tests). Not set up: the setup section comes first.</param>
    /// <param name="games">Show the Your games section (P4: the window has the library).</param>
    /// <param name="webApps">Show the Web apps section.</param>
    /// <param name="shares">Show the Network shares section.</param>
    /// <param name="steam">Show the Steam library section.</param>
    public DeskSettingsModel(ISettingsStore store, IReadOnlyDictionary<string, string>? screenNames = null, Couch.Core.Setup.FirstRunCheck? setup = null, bool games = false, bool webApps = false, bool shares = false, bool steam = false, bool profiles = false, SettingsEnvironment? env = null)
    {
        _vm = new SettingsViewModel(store, screenNames) { Env = env ?? SettingsEnvironment.Current };
        _vm.Changed += name => Changed?.Invoke(name);
        foreach (var d in SettingsCatalog.All) _settings[d.Name] = new DeskSetting(this, d);
        Setup = setup ?? new Couch.Core.Setup.FirstRunCheck(true, null, null);
        var setupSection = new DeskSection(DeskSection.SetupKey, SetupTitle, SetupHelp, null);
        Sections =
        [
            .. Setup.IsNeeded ? new[] { setupSection } : [],
            // Profiles' two settings sit in the Profiles section when the window has it.
            .. SettingsCatalog.Groups.Where(g => g != SettingGroup.Profiles || !profiles).Select(g => new DeskSection(g.ToString(), SettingsCatalog.GroupLabel(g), SettingsCatalog.GroupHelp(g), g)),
            .. _vm.Env.Tester ? new[] { new DeskSection(DeskSection.TesterKey, SettingsCatalog.TesterTitle, SettingsCatalog.TesterHelp, null) } : [],
            .. games ? new[] { new DeskSection(DeskGamesModel.SectionKey, DeskGamesModel.SectionTitle, DeskGamesModel.SectionHelp, null) } : [],
            .. webApps ? new[] { new DeskSection(DeskWebAppsModel.SectionKey, DeskWebAppsModel.SectionTitle, DeskWebAppsModel.SectionHelp, null) } : [],
            .. shares ? new[] { new DeskSection(DeskSharesModel.SectionKey, DeskSharesModel.SectionTitle, DeskSharesModel.SectionHelp, null) } : [],
            .. steam ? new[] { new DeskSection(DeskSteamModel.SectionKey, DeskSteamModel.SectionTitle, DeskSteamModel.SectionHelp, null) } : [],
            .. profiles ? new[] { new DeskSection(DeskProfilesModel.SectionKey, DeskProfilesModel.SectionTitle, DeskProfilesModel.SectionHelp, null) } : [],
            .. Setup.IsNeeded ? [] : new[] { setupSection },
            new DeskSection(DeskSection.UpdatesKey, "Updates", $"Which version of {Couch.Core.Brand.AppName} this is, and where newer ones come from.", null),
            new DeskSection(DeskSection.AboutKey, "About", $"{Couch.Core.Brand.AppName}, its licence, and what it is made with.", null),
        ];
    }

    /// <summary>Whether this PC is set up, as the window found it when it opened.</summary>
    public Couch.Core.Setup.FirstRunCheck Setup { get; }

    /// <summary>The setup section's line: not set up yet, or since when (and how) it is set up.</summary>
    public string SetupStatus => Setup switch
    {
        { IsNeeded: true } => NotSetUpText,
        { Mark.How: Couch.Core.Setup.FirstRun.ByMigration } => "Set up: this PC used couch mode before setup was recorded.",
        { Mark: { } m } => "Set up" + When(m) + ".",
        _ => "Set up: this PC used couch mode before setup was recorded.",
    };

    private static string When(Couch.Core.Setup.SetupMark m) =>
        m.CompletedUtc == default ? "" : " on " + m.CompletedUtc.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The setup button's words.</summary>
    public string SetupAction => Setup.IsNeeded ? StartSetupLabel : SetUpAgainLabel;

    internal SettingsViewModel Inner => _vm;

    public CouchSettings Settings => _vm.Settings;

    public IReadOnlyList<DeskSection> Sections { get; }

    public DeskSection Section(string key) => Sections.First(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The update source sits with Updates (checking and installing right under it), Tester settings
    /// on the Tester page, Profiles' settings with the profiles; every other setting with its group.
    /// </summary>
    public string SectionKeyFor(SettingDescriptor d) =>
        d.Info.IsUpdateSource ? DeskSection.UpdatesKey
        : d.Tier == SettingTier.Tester ? DeskSection.TesterKey
        : d.Group == SettingGroup.Profiles && Sections.Any(s => s.Key == DeskProfilesModel.SectionKey) ? DeskProfilesModel.SectionKey
        : d.Group.ToString();

    /// <summary>
    /// Shown in the window now: as on the TV (SettingDescriptor.Shown), but the update source also
    /// before it has a value, so it can be set here.
    /// </summary>
    private bool Shown(SettingDescriptor d) =>
        d.Shown(_vm.Settings, _vm.Env) || (d.Info.IsUpdateSource && !d.Info.NoLongerShown);

    /// <summary>Every setting, in the catalog's order.</summary>
    public IReadOnlyList<DeskSetting> All => [.. SettingsCatalog.All.Select(d => _settings[d.Name])];

    /// <summary>A section's settings shown now, part by part (<see cref="Parts"/>); every one on the Tester page and Updates.</summary>
    public IReadOnlyList<DeskSetting> In(DeskSection section) => [.. Parts(section, more: false).SelectMany(p => p.Settings)];

    /// <summary>A page's More settings shown now, under its closed "More options".</summary>
    public IReadOnlyList<DeskSetting> More(DeskSection section) => [.. Parts(section, more: true).SelectMany(p => p.Settings)];

    /// <summary>
    /// What a section shows, laid out as on the TV (SettingSections): the page's own rows first, then
    /// each of the TV's sub pages as a titled part. Surround's page is the last part of Sound's More
    /// options, once surround is on.
    /// </summary>
    public IReadOnlyList<DeskPart> Parts(DeskSection section, bool more)
    {
        if (section.Group is not { } group && section.Key != DeskProfilesModel.SectionKey)
            return more ? [] : [new DeskPart("", [.. SettingsCatalog.All.Where(d => SectionKeyFor(d) == section.Key && Shown(d)).Select(d => _settings[d.Name])])];
        var rows = SettingSections.Rows(section.Group ?? SettingGroup.Profiles, more, Shown);
        var parts = new List<DeskPart> { new("", [.. rows.Where(r => r.Setting is not null).Select(r => _settings[r.Setting!.Name])]) };
        parts.AddRange(rows.Where(r => r.Section is not null).Select(r => new DeskPart(r.Section!.Title, [.. r.Section.Shown(Shown).Select(d => _settings[d.Name])])));
        if (more && section.Group == SettingGroup.Sound)
            parts.Add(new DeskPart(SurroundTitle, [.. SettingsCatalog.All.Where(d => d.OnSurroundPage && d.Tier != SettingTier.Tester && Shown(d)).Select(d => _settings[d.Name])]));
        return [.. parts.Where(p => p.Settings.Count > 0)];
    }

    /// <summary>The title over surround's settings.</summary>
    public const string SurroundTitle = "Surround";

    /// <summary>The names of every row a section shows now, its own then its More options (to see when a change brings rows in or takes them away).</summary>
    public IReadOnlyList<string> RowNames(DeskSection section) => [.. In(section).Select(s => s.Name), .. More(section).Select(s => s.Name)];

    public DeskSetting Get(string name) => _settings[name];

    /// <summary>"2 changed" beside a section (nothing when all are as they come).</summary>
    public string Summary(DeskSection section)
    {
        if (section.Key == DeskSection.SetupKey) return Setup.IsNeeded ? "Not set up yet" : "";
        int changed = In(section).Concat(More(section)).Count(s => !s.IsDefault);
        return changed == 0 ? "" : changed == 1 ? "1 changed" : $"{changed} changed";
    }

    /// <summary>What the last change did ("Saved…", "Not saved: …", or the reason a value was refused).</summary>
    public string Status => _vm.Status;

    public bool LastSaveFailed => _vm.LastSaveFailed;

    /// <summary>"2 settings in settings.json were not valid and use their defaults.", or empty.</summary>
    public string Notice => _vm.Notice;

    /// <summary>The loader's warnings behind the notice, for the log.</summary>
    public IReadOnlyList<string> NoticeDetails => _vm.NoticeDetails;

    /// <summary>A setting changed (saved, refused or failed to save): its name.</summary>
    public event Action<string>? Changed;

    /// <summary>The file was read again (<see cref="Reload"/>): nothing was changed here.</summary>
    public event Action? Reloaded;

    /// <summary>Reads settings.json again (the TV's settings screen may have changed it) and clears refused values.</summary>
    public void Reload()
    {
        _vm.Reload();
        foreach (var s in _settings.Values) s.ClearError();
        Reloaded?.Invoke();
    }

    internal static DeskEditorKind EditorFor(SettingDescriptor d) => d.Kind switch
    {
        SettingKind.Toggle => DeskEditorKind.Toggle,
        SettingKind.Number => DeskEditorKind.Number,
        SettingKind.Choice => DeskEditorKind.Choice,
        SettingKind.List => d.Info.IsPath ? DeskEditorKind.FolderList : DeskEditorKind.List,
        _ when d.Info.IsProgram => DeskEditorKind.ProgramFile,
        _ when d.Info.IsPath => DeskEditorKind.Folder,
        _ => DeskEditorKind.Text,
    };
}

/// <summary>
/// One setting in the desk window: what its editor shows, and its edits. Each edit is saved at
/// once; a value that is refused is not saved, and <see cref="Error"/> says why until the next
/// good edit.
/// </summary>
public sealed class DeskSetting
{
    private readonly DeskSettingsModel _owner;

    internal DeskSetting(DeskSettingsModel owner, SettingDescriptor d)
    {
        _owner = owner;
        Setting = d;
        Editor = DeskSettingsModel.EditorFor(d);
    }

    public SettingDescriptor Setting { get; }
    public string Name => Setting.Name;
    public string Label => Setting.Label;
    public DeskEditorKind Editor { get; }

    /// <summary>The setting's help, plus the workaround note (as on the TV).</summary>
    public string Help => Setting.Help + (Setting.Info.Workaround ? " Switch it off if it causes trouble." : "");

    public bool RestartNeeded => Setting.Info.RequiresRestart;

    /// <summary>"Restart needed" beside the label, for settings marked RequiresRestart; empty otherwise.</summary>
    public string RestartHint => RestartNeeded ? DeskSettingsModel.RestartHintText : "";

    public object? Value => Setting.Shows(_owner.Settings);
    public bool IsDefault => Setting.IsDefault(_owner.Settings);

    public bool IsOn => Value is true;
    public int Number => Value is int n ? n : 0;
    public int Minimum => Setting.Info.Min;
    public int Maximum => Setting.Info.Max;
    public int Increment => Setting.Info.Step;
    public string Unit => Setting.Info.Unit;
    public string Text => Value as string ?? "";
    public IReadOnlyList<string> Items => Value as string[] ?? [];
    public IReadOnlyList<SettingChoice> Choices => Setting.Choices;

    /// <summary>The choice that is set now (matched without regard to case), or null.</summary>
    public SettingChoice? Choice => Choices.FirstOrDefault(c => string.Equals(c.Value, Text, StringComparison.OrdinalIgnoreCase));

    /// <summary>What an empty text box stands for ("Off", "Automatic"), as a hint inside it.</summary>
    public string Placeholder => Setting.Info.EmptyText;

    /// <summary>Why the last edit was not saved, or null.</summary>
    public string? Error { get; private set; }

    internal void ClearError() => Error = null;

    public bool SetOn(bool on) => Done(Value is bool b && b == on ? null : Try(() => { _owner.Inner.Toggle(Name); return SaveProblem(); }));

    public bool SetNumber(int value) => Done(_owner.Inner.EnterNumber(Name, value));

    public bool SetChoice(string value) =>
        Done(Choices.Any(c => c.Value == value) ? Try(() => { _owner.Inner.SetChoice(Name, value); return SaveProblem(); }) : "Pick one of the choices.");

    public bool SetText(string text) => Done(_owner.Inner.SetText(Name, text));

    public bool SetItems(IEnumerable<string> items) => Done(_owner.Inner.SetList(Name, items));

    public bool Add(string item) => Done(_owner.Inner.AddToList(Name, item));

    public bool RemoveAt(int index)
    {
        _owner.Inner.RemoveFromList(Name, index);
        return Done(SaveProblem());
    }

    /// <summary>Back to the value Maru comes with.</summary>
    public bool Reset()
    {
        _owner.Inner.Reset(Name);
        return Done(SaveProblem());
    }

    /// <summary>After an edit that does not return a reason: the save's failure, if it failed.</summary>
    private string? SaveProblem() => _owner.LastSaveFailed ? _owner.Status : null;

    private static string? Try(Func<string?> edit)
    {
        try { return edit(); }
        catch (ArgumentException ex) { return ex.Message; }
    }

    private bool Done(string? problem)
    {
        Error = problem;
        return problem is null;
    }
}
