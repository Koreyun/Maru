using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Shell.Pages.Settings;

/// <summary>Where the settings screen reads and saves settings.json.</summary>
public interface ISettingsStore
{
    CouchSettings Load();
    SettingsWriteResult Save(CouchSettings settings);

    /// <summary>After Load: the settings settings.json set to values that are not allowed (they use their defaults).</summary>
    IReadOnlyList<string> NotValid => [];

    /// <summary>After Load: what the loader warned about, for the log.</summary>
    IReadOnlyList<string> LoadWarnings => [];

    /// <summary>
    /// After Load: settings.json is there but could not be opened just now (held, access refused;
    /// all defaults were used), so a change is not saved over it. A damaged file is not this: a
    /// save replaces it and SettingsWriter keeps it as settings.json.unreadable.
    /// </summary>
    bool LoadUnreadable => false;
}

/// <summary>
/// The real settings.json (SettingsLoader and SettingsWriter over a file system). Read and parsed
/// again only when the file changed (its write time and size): the clock's corner, a game's page and
/// the quick menu each ask as they open, on the interface thread.
/// </summary>
public sealed class FileSettingsStore(IFileSystem files, IAppPaths paths) : ISettingsStore
{
    private readonly object _gate = new();
    private (DateTime, long)? _seen;
    private SettingsLoadResult? _read;

    /// <summary>How many times the file was read (tests).</summary>
    public int Reads { get; private set; }

    public CouchSettings Load()
    {
        lock (_gate)
        {
            // Asked before the read: a save that lands during it makes the next Load read again.
            var now = StampedSettings.FileStamp(paths.SettingsFile);
            if (_read is null || now is null || _seen != now)
            {
                Reads++;
                _read = new SettingsLoader(files, paths).Load();
                _seen = _read.ReadFailed ? null : now;
                NotValid = _read.NotValid;
                LoadWarnings = _read.Warnings;
                LoadUnreadable = _read.ReadFailed;
            }
            return SettingsCatalog.Clone(_read.Settings); // the caller's own: nobody else's change shows in it
        }
    }

    public bool LoadUnreadable { get; private set; }

    public IReadOnlyList<string> NotValid { get; private set; } = [];
    public IReadOnlyList<string> LoadWarnings { get; private set; } = [];

    public SettingsWriteResult Save(CouchSettings settings) => new SettingsWriter(files, paths).Save(settings);
}

/// <summary>Settings kept in memory only: screenshots, and tests.</summary>
public sealed class MemorySettingsStore(CouchSettings? start = null) : ISettingsStore
{
    public CouchSettings Current { get; private set; } = start ?? new CouchSettings();
    public int Saves { get; private set; }
    public bool Fail { get; set; }

    /// <summary>Tests and screenshots: settings a hand-edited file would have had wrong.</summary>
    public IReadOnlyList<string> NotValid { get; set; } = [];

    public CouchSettings Load() => SettingsCatalog.Clone(Current);

    public SettingsWriteResult Save(CouchSettings settings)
    {
        if (Fail) return new SettingsWriteResult(false, false, 0, null, "could not write settings.json: the disk is read only");
        Current = SettingsCatalog.Clone(settings);
        Saves++;
        return new SettingsWriteResult(true, true, 0, null, "saved");
    }
}

/// <summary>One row on the settings screen: a setting and its current value.</summary>
public sealed record SettingItem(SettingDescriptor Setting, object? Value, IReadOnlyDictionary<string, string>? Screens = null)
{
    public string Name => Setting.Name;
    public string Label => Setting.Label;
    public string Help => Setting.Help;
    public SettingKind Kind => Setting.Kind;
    public string ValueText => Setting.Format(Value, Screens);
    public bool IsDefault => SettingsCatalog.ValuesEqual(Value, Setting.DefaultValue);

    /// <summary>Only for settings marked RequiresRestart; every other setting applies while Couch runs.</summary>
    public bool AppliesAfterRestart => Setting.Info.RequiresRestart;

    /// <summary>The help line under the rows: the setting's help, plus a note for workarounds and for settings that need a restart.</summary>
    public string FullHelp => Help
        + (Setting.Info.Workaround ? " Switch it off if it causes trouble." : "")
        + (AppliesAfterRestart ? " Applies after restart." : "");
}

/// <summary>
/// The settings screen's logic, without any Avalonia: groups, rows and every change. Each
/// change is saved at once (as a TV's settings are), through the store; a failed save keeps
/// the change on screen and says so.
/// </summary>
public sealed class SettingsViewModel
{
    private readonly ISettingsStore _store;

    public SettingsViewModel(ISettingsStore store, IReadOnlyDictionary<string, string>? screenNames = null)
    {
        _store = store;
        Settings = store.Load();
        _notValid = store.NotValid;
        ScreenNames = screenNames;
    }

    private IReadOnlyList<string> _notValid;

    /// <summary>
    /// A calm line when settings.json held values that are not allowed: "2 settings in
    /// settings.json were not valid and use their defaults." Empty otherwise. The details are in
    /// the log (<see cref="NoticeDetails"/>). Gone after the next save, which writes them out.
    /// </summary>
    public string Notice => SettingValidation.NoticeText(_notValid.Count);

    /// <summary>The loader's warnings behind the notice, for the log.</summary>
    public IReadOnlyList<string> NoticeDetails => _notValid.Count == 0 ? [] : _store.LoadWarnings;

    /// <summary>The screens' names by short ID (Couch.Core.Displays.ScreenNames), so rows never show an ID.</summary>
    public IReadOnlyDictionary<string, string>? ScreenNames { get; }

    public CouchSettings Settings { get; private set; }

    public IReadOnlyList<SettingGroup> Groups => SettingsCatalog.Groups;

    public SettingGroup SelectedGroup { get; set; } = SettingGroup.PictureAndTv;

    /// <summary>This build and PC (the Tester page, the graphics card), for which settings show.</summary>
    public SettingsEnvironment Env { get; init; } = SettingsEnvironment.Current;

    /// <summary>What the last save did, in words for the screen.</summary>
    public string Status { get; private set; } = "";

    public bool LastSaveFailed { get; private set; }

    /// <summary>A setting changed (and was saved, or failed to save).</summary>
    public event Action<string>? Changed;

    /// <summary>The message shown after a successful save.</summary>
    /// <summary>Saved, and the agent applies it while it runs (live settings).</summary>
    public const string SavedText = $"Saved. {Couch.Core.Brand.AppName} uses the new setting right away.";

    /// <summary>Saved; the setting is marked RequiresRestart.</summary>
    public const string SavedAfterRestartText = $"Saved. The new setting applies after {Couch.Core.Brand.AppName} restarts.";

    /// <summary>A page's rows now: its Everyday settings and its sections (SettingSections).</summary>
    public IReadOnlyList<SettingPageRow> PageRows(SettingGroup group) => SettingSections.Rows(group, more: false, d => d.Shown(Settings, Env));

    /// <summary>The rows behind a page's "More options" row now.</summary>
    public IReadOnlyList<SettingPageRow> MoreRows(SettingGroup group) => SettingSections.Rows(group, more: true, d => d.Shown(Settings, Env));

    /// <summary>The settings that are rows of a page themselves, not in one of its sections.</summary>
    public IReadOnlyList<SettingItem> Items(SettingGroup group) => Own(PageRows(group));

    /// <summary>The settings that are rows of a page's More options themselves.</summary>
    public IReadOnlyList<SettingItem> MoreItems(SettingGroup group) => Own(MoreRows(group));

    /// <summary>A section's settings that apply now.</summary>
    public IReadOnlyList<SettingItem> SectionItems(SettingSection section) => section.Shown(d => d.Shown(Settings, Env)).Select(ItemOf).ToArray();

    private IReadOnlyList<SettingItem> Own(IReadOnlyList<SettingPageRow> rows) => rows.Where(r => r.Setting is not null).Select(r => ItemOf(r.Setting!)).ToArray();

    /// <summary>The Tester page: every Tester setting that applies now, in page order. Empty outside a tester build.</summary>
    public IReadOnlyList<SettingItem> TesterItems() => !Env.Tester ? [] :
        SettingsCatalog.All.Where(d => d.Tier == SettingTier.Tester && d.Shown(Settings, Env))
            .OrderBy(d => (int)d.Group).Select(ItemOf).ToArray();

    /// <summary>Whether this build has the Tester page.</summary>
    public bool HasTesterPage => Env.Tester;

    /// <summary>
    /// Shown on its group's page now. Surround's settings are on surround's own page, and the
    /// updates settings with Updates, not in a group's list.
    /// </summary>
    private bool OnGroupPage(SettingDescriptor d) => d.Shown(Settings, Env) && !d.OnSurroundPage && !d.OnUpdatesPage;

    /// <summary>The keys of the rows a page shows now, its More rows after its own.</summary>
    public IReadOnlyList<string> RowNames(SettingGroup group) => [.. PageRows(group).Select(r => r.Key), .. MoreRows(group).Select(r => r.Key)];

    /// <summary>Surround's own settings, for its page (SettingDescriptor.OnSurroundPage), in screen order. Tester ones are on the Tester page.</summary>
    public IReadOnlyList<SettingItem> SurroundItems() =>
        SettingsCatalog.All.Where(d => d.OnSurroundPage && d.Tier != SettingTier.Tester && d.Shown(Settings, Env with { SurroundPage = true })).Select(ItemOf).ToArray();

    /// <summary>The Updates page's settings: where updates come from and, from GitHub, whether test versions count.</summary>
    public IReadOnlyList<SettingItem> UpdateItems() =>
        SettingsCatalog.All.Where(d => d.OnUpdatesPage && (d.Info.IsUpdateSource || d.Shown(Settings, Env))).Select(ItemOf).ToArray();

    private SettingItem ItemOf(SettingDescriptor d) => new(d, d.Shows(Settings), ScreenNames);

    public SettingItem Item(string name) => ItemOf(SettingsCatalog.Get(name));

    public string GroupSummary(SettingGroup group)
    {
        // Only rows the page shows, its own and its More options.
        int changed = SettingsCatalog.InGroup(group).Count(d => d.Tier != SettingTier.Tester && OnGroupPage(d) && !d.IsDefault(Settings));
        return changed == 0 ? "" : changed == 1 ? "1 changed" : $"{changed} changed";
    }

    public void Toggle(string name) => Set(name, !(bool)SettingsCatalog.Get(name).Get(Settings)!);

    /// <summary>One step up (+1) or down (-1). False when the number is already at its limit.</summary>
    public bool Step(string name, int direction)
    {
        var item = Item(name);
        int now = (int)item.Value!;
        int next = item.Setting.Clamp(now + Math.Sign(direction) * item.Setting.Info.Step);
        if (next == now) return false;
        Set(name, next);
        return true;
    }

    /// <summary>The TV's stepper: a number kept inside the setting's limits.</summary>
    public void SetNumber(string name, int value) => Set(name, value);

    /// <summary>A number typed at the desk: refused (with the reason) when it is outside the limits, never changed quietly.</summary>
    public string? EnterNumber(string name, int value) => Set(name, value, clamp: false);

    public void SetChoice(string name, string value)
    {
        var d = SettingsCatalog.Get(name);
        if (!d.Choices.Any(c => c.Value == value)) throw new ArgumentException($"{value} is not a choice of {name}");
        Set(name, value);
    }

    /// <summary>Sets a text setting. Returns why it was not saved (SettingValidation), or null.</summary>
    public string? SetText(string name, string text) => Set(name, text.Trim());

    /// <summary>Replaces a whole list (the desk's list editor). Returns why it was not saved, or null.</summary>
    public string? SetList(string name, IEnumerable<string> items) => Set(name, items.Select(i => i.Trim()).ToArray());

    /// <summary>Changes a list as the file has it now, so what another screen saved in it meanwhile is kept.</summary>
    public string? EditList(string name, Func<string[], string[]> edit) =>
        Set(name, edit((string[])Item(name).Value!), fromFile: now => edit(now as string[] ?? []));

    /// <summary>Adds an item to a list. Returns a reason when it is not added (empty, or already there).</summary>
    public string? AddToList(string name, string item)
    {
        item = item.Trim();
        if (item.Length == 0) return "Type something to add.";
        var list = (string[])Item(name).Value!;
        // After a save that failed the list shows what the file has not: adding it again is a retry.
        bool shown = list.Contains(item, StringComparer.OrdinalIgnoreCase);
        if (shown && !LastSaveFailed) return $"\"{item}\" is already in the list.";
        // Added to the list as the file has it now, not to the screen's copy: an item another page
        // added since the screen opened is kept.
        return Set(name, shown ? list : list.Append(item).ToArray(), fromFile: now =>
        {
            var inFile = now as string[] ?? [];
            return inFile.Contains(item, StringComparer.OrdinalIgnoreCase) ? inFile : inFile.Append(item).ToArray();
        });
    }

    /// <summary>Removes the item the screen shows at <paramref name="index"/> (from the list as the file has it now).</summary>
    public void RemoveFromList(string name, int index)
    {
        var list = ((string[])Item(name).Value!).ToList();
        if (index < 0 || index >= list.Count) return;
        string gone = list[index];
        list.RemoveAt(index);
        Set(name, list.ToArray(), fromFile: now =>
        {
            var inFile = (now as string[] ?? []).ToList();
            // The same place when it still holds the item (two items with the same text: the one
            // shown goes), else the item by its text, matched as AddToList matches (any case).
            int at = index < inFile.Count && string.Equals(inFile[index], gone, StringComparison.OrdinalIgnoreCase)
                ? index
                : inFile.FindIndex(i => string.Equals(i, gone, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) inFile.RemoveAt(at);
            return inFile.ToArray();
        });
    }

    /// <summary>Puts one setting back to its default.</summary>
    public void Reset(string name) => Set(name, SettingsCatalog.Get(name).DefaultValue);

    /// <summary>Reads settings.json again (it may have been changed by the other settings screen).</summary>
    public void Reload()
    {
        var read = _store.Load();
        if (_store.LoadUnreadable) return; // held just now: what is shown stays, not the defaults
        Settings = read;
        _notValid = _store.NotValid;
        Status = "";
        LastSaveFailed = false;
    }

    /// <summary>
    /// Every change goes through here: SettingValidation first (a refused value is not saved and
    /// the reason is returned), then the store. Numbers from the TV's stepper are kept inside
    /// their limits; a number typed at the desk outside them is refused instead.
    /// </summary>
    /// <param name="fromFile">
    /// When given, the value to save is made from the setting's value in settings.json as read
    /// just before the save (a list's add or remove), not taken as is.
    /// </param>
    private string? Set(string name, object? value, bool clamp = true, Func<object?, object?>? fromFile = null)
    {
        var d = SettingsCatalog.Get(name);
        if (d.Kind == SettingKind.Number && clamp && value is int n) value = d.Clamp(n);
        if (SettingValidation.Problem(d, value) is { } problem)
        {
            Status = problem;
            Changed?.Invoke(name);
            return problem;
        }
        // settings.json read again first: what setup, the desk window or the
        // player saved since this screen opened is kept, not put back by this one change; and a
        // file that cannot be read now is not written over with defaults.
        var fresh = _store.Load();
        if (_store.LoadUnreadable)
        {
            LastSaveFailed = true;
            Status = "Not saved: settings.json could not be read just now. Try again in a moment.";
            Changed?.Invoke(name);
            return Status;
        }
        if (fromFile is not null)
        {
            value = fromFile(d.Get(fresh));
            if (SettingValidation.Problem(d, value) is { } again)
            {
                Status = again;
                Changed?.Invoke(name);
                return again;
            }
        }
        var next = SettingsCatalog.With(fresh, name, value);
        // The built-in switch command names one input: another one chosen here is the one the TV goes to.
        if (name == nameof(CouchSettings.TvHdmiPort)) next = Couch.Core.Setup.SetupRules.WithInputCommandFor(next, changed: !SettingsCatalog.ValuesEqual(d.Get(next), d.Get(fresh)));
        // TV type None is TV control off, and any other type on again, as in setup (the Control the TV switch is not shown).
        if (name == nameof(CouchSettings.TvBrand)) next = SettingsCatalog.With(next, nameof(CouchSettings.TvControl), !string.Equals((string?)value, "none", StringComparison.OrdinalIgnoreCase));
        if (SettingsCatalog.Differences(next, fresh).Count == 0)
        {
            // The file already has it (another page saved it since): nothing to write, but a row
            // still showing the old value is redrawn, or the press looked as if it did nothing.
            bool shownWasStale = !SettingsCatalog.ValuesEqual(d.Shows(Settings), d.Shows(fresh));
            Settings = fresh;
            LastSaveFailed = false;
            if (shownWasStale) Changed?.Invoke(name);
            return null;
        }
        Settings = next;
        var result = _store.Save(next);
        LastSaveFailed = !result.Saved;
        if (result.Saved) _notValid = []; // the file now holds only allowed values (the old one is settings.json.bak)
        Status = !result.Saved ? "Not saved: " + result.Message
            : d.Info.RequiresRestart ? SavedAfterRestartText : SavedText;
        Changed?.Invoke(name);
        return result.Saved ? null : Status;
    }
}
