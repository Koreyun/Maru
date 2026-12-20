using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Settings;

/// <summary>What happened to one changed setting when settings.json was read again.</summary>
public enum LiveOutcome
{
    /// <summary>Put in place now; the next use reads the new value.</summary>
    Applied,
    /// <summary>A display setting changed during couch mode: put in place once the desk is back.</summary>
    WaitsForDesk,
    /// <summary>SettingInfo.RequiresRestart: takes effect the next time Couch starts.</summary>
    NeedsRestart,
}

public sealed record LiveChange(SettingDescriptor Setting, object? Before, object? After, LiveOutcome Outcome)
{
    public override string ToString() =>
        $"{Setting.Name} {Setting.LogText(Before)} -> {Setting.LogText(After)}: " + Outcome switch
        {
            LiveOutcome.Applied => "applied now",
            LiveOutcome.WaitsForDesk => "applies when couch mode ends (display settings never change mid-session)",
            _ => $"applies after {Couch.Core.Brand.AppName} restarts",
        };
}

/// <summary>
/// Settings that change while the agent runs (the settings screen or first-run setup saved
/// settings.json). Every part of the agent holds the same CouchSettings and reads it when it
/// acts, so a changed value is copied into that one object and the next use picks it up.
/// Settings marked RequiresRestart are only logged: they are read once at start (the TV
/// driver, the frontend, the quick menu watcher, the shell's library) and need a new run.
/// Display settings changed during couch mode wait until the desk is back, so a session
/// always leaves with the arrangement it entered with.
/// </summary>
public sealed class LiveSettings
{
    private readonly CouchSettings _current;
    private readonly CouchSettings _startedWith;
    private readonly Func<bool> _inCouch;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, object?> _waiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object?> _announced = new(StringComparer.Ordinal);

    /// <param name="current">The settings object the running agent reads; changed in place.</param>
    /// <param name="startedWith">The settings as loaded at start, before any run-only change (the frontend fallback).</param>
    /// <param name="inCouch">Whether couch mode is on now (state.json).</param>
    public LiveSettings(CouchSettings current, CouchSettings startedWith, Func<bool> inCouch, ILogger log)
    {
        _current = current;
        _startedWith = SettingsCatalog.Clone(startedWith);
        _inCouch = inCouch;
        _log = log;
    }

    /// <summary>Raised (outside the lock) with the settings just put in place, for example to register the hotkey again.</summary>
    public event Action<IReadOnlyList<SettingDescriptor>>? Applied;

    /// <summary>Settings put in place while the agent runs.</summary>
    public static IReadOnlyList<SettingDescriptor> LiveOnes { get; } = SettingsCatalog.All.Where(d => !d.Info.RequiresRestart).ToArray();

    /// <summary>Settings that need Couch started again.</summary>
    public static IReadOnlyList<SettingDescriptor> RestartOnes { get; } = SettingsCatalog.All.Where(d => d.Info.RequiresRestart).ToArray();

    /// <summary>Display settings: never changed while the TV is the screen.</summary>
    public static bool WaitsForDesk(SettingDescriptor d) =>
        d.Info.WaitsForDesk;

    /// <summary>
    /// Read once more in a moment: the file was held by another program, and its letting go raises no
    /// file event, so a setting just saved was not applied until the next save. Bounded, and never for
    /// a damaged file (that one waits for the next save).
    /// </summary>
    public static bool ReadAgain(SettingsLoadResult load, int triesSoFar) => load.ReadFailed && triesSoFar < MostTries;

    public const int MostTries = 30;

    /// <summary>Changes still waiting for the desk.</summary>
    public int Waiting { get { lock (_gate) return _waiting.Count; } }

    /// <summary>settings.json was read again: applies, holds or logs each changed setting.</summary>
    public IReadOnlyList<LiveChange> Reload(SettingsLoadResult load)
    {
        foreach (var w in load.Warnings) _log.Warn("settings: " + w);
        if (load.FileUnreadable)
        {
            _log.Warn("settings: settings.json changed but could not be used; nothing changed (the next save is read again)");
            return [];
        }
        var changes = new List<LiveChange>();
        var applied = new List<SettingDescriptor>();
        lock (_gate)
        {
            bool couch = _inCouch();
            foreach (var d in SettingsCatalog.All)
            {
                object? fresh = d.Get(load.Settings);
                if (d.Info.RequiresRestart)
                {
                    object? start = d.Get(_startedWith);
                    if (SettingsCatalog.ValuesEqual(fresh, start)) { _announced.Remove(d.Name); continue; }
                    if (_announced.TryGetValue(d.Name, out var said) && SettingsCatalog.ValuesEqual(said, fresh)) continue;
                    _announced[d.Name] = fresh;
                    changes.Add(new(d, start, fresh, LiveOutcome.NeedsRestart));
                    continue;
                }
                object? now = d.Get(_current);
                if (SettingsCatalog.ValuesEqual(fresh, now)) { _waiting.Remove(d.Name); continue; }
                if (couch && WaitsForDesk(d))
                {
                    if (_waiting.TryGetValue(d.Name, out var held) && SettingsCatalog.ValuesEqual(held, fresh)) continue;
                    _waiting[d.Name] = fresh;
                    changes.Add(new(d, now, fresh, LiveOutcome.WaitsForDesk));
                    continue;
                }
                _waiting.Remove(d.Name);
                Set(d, fresh);
                applied.Add(d);
                changes.Add(new(d, now, fresh, LiveOutcome.Applied));
            }
        }
        if (changes.Count == 0) _log.Line("settings: settings.json changed; no setting differs from what is running");
        foreach (var c in changes) _log.Line("settings: " + c);
        if (applied.Count > 0) Applied?.Invoke(applied);
        return changes;
    }

    /// <summary>Puts display changes held during couch mode in place, once the desk is back. Call it now and then.</summary>
    public IReadOnlyList<SettingDescriptor> ApplyWaiting()
    {
        var applied = new List<SettingDescriptor>();
        lock (_gate)
        {
            if (_waiting.Count == 0 || _inCouch()) return [];
            foreach (var (name, value) in _waiting)
            {
                var d = SettingsCatalog.Get(name);
                object? before = d.Get(_current);
                Set(d, value);
                applied.Add(d);
                _log.Line($"settings: {name} {d.LogText(before)} -> {d.LogText(value)}: applied now that the desk is back");
            }
            _waiting.Clear();
        }
        if (applied.Count > 0) Applied?.Invoke(applied);
        return applied;
    }

    private void Set(SettingDescriptor d, object? value) =>
        d.Property.SetValue(_current, value is string[] list ? list.ToArray() : value);
}
