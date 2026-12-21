using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Core.Setup;

/// <summary>What setup.json says: when setup was finished, by which version, and how.</summary>
/// <param name="How"><see cref="FirstRun.BySetup"/> (setup was saved) or <see cref="FirstRun.ByMigration"/> (an install that already worked).</param>
/// <param name="Reason">Why it counts as set up, in a sentence for the log.</param>
public sealed record SetupMark(DateTime CompletedUtc, string Version, string How, string Reason);

/// <summary>The answer of <see cref="FirstRun.Check"/>.</summary>
/// <param name="Done">Set up: couch mode may start.</param>
/// <param name="Mark">setup.json as it is now (null when it does not exist yet).</param>
/// <param name="Evidence">When there is no mark: why this install already counts as set up, or null.</param>
public sealed record FirstRunCheck(bool Done, SetupMark? Mark, string? Evidence)
{
    public bool IsNeeded => !Done;
}

/// <summary>
/// Whether this PC has been set up for Maru, kept as an explicit mark: setup.json in the data
/// folder, with the date and the version. settings.json alone does not count, because the
/// built-in defaults come from the PC Maru was first built on (TV HEC002F, desk GSM5CE9 and AOC2590, sound
/// HISENSE) and the desk's settings window writes settings.json the moment anything is changed.
/// Until the mark exists, the agent does not start couch mode (SetupGate) and the shell opens
/// setup.
///
/// The migration rule, for an install from before the mark existed. Without setup.json, the
/// install counts as set up (and the mark is written, "migrated") when any of these is true:
///   1. state.json in the data folder shows a couch session ran here (Couch is true, or
///      CouchSinceTicks is set). Only real runs write that file; dry runs use dry-run\.
///   2. settings.json exists and its TV and at least one of its desk screens are screens
///      Windows has seen on this PC (ghost entries count: the TV is often off at the desk).
/// Neither can be true on a new PC: no session can run before setup, and the default screen
/// IDs are this one PC's monitors.
/// </summary>
public sealed class FirstRun(IFileSystem files, IAppPaths paths, Func<IReadOnlyCollection<string>>? knownScreens = null)
{
    public const string FileName = "setup.json";
    public const string BySetup = "setup";
    public const string ByMigration = "migrated";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public string MarkFile => Path.Combine(paths.DataDirectory, FileName);

    /// <summary>The mark only (cheap: one file read). Null when there is none or it cannot be read.</summary>
    public SetupMark? ReadMark()
    {
        if (!files.FileExists(MarkFile)) return null;
        try
        {
            var root = JsonNode.Parse(files.ReadAllText(MarkFile)) as JsonObject;
            if (root is null) return null;
            string completed = (string?)root["Completed"] ?? "";
            DateTime.TryParse(completed, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when);
            return new SetupMark(when, (string?)root["Version"] ?? "", (string?)root["How"] ?? "", (string?)root["Reason"] ?? "");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException)
        {
            // A damaged mark still says setup was done once: being pushed into setup again would be worse.
            return new SetupMark(default, "", "", "setup.json could not be read");
        }
    }

    /// <summary>The mark, or failing that the migration rule (reads state.json, settings and the screens Windows knows). Writes nothing.</summary>
    public FirstRunCheck Check()
    {
        var mark = ReadMark();
        if (mark is not null) return new FirstRunCheck(true, mark, null);
        string? evidence = Evidence();
        return new FirstRunCheck(evidence is not null, null, evidence);
    }

    /// <summary>Setup is still to do.</summary>
    public bool IsNeeded() => Check().IsNeeded;

    /// <summary>
    /// Check, and when the migration rule says this install already works, writes the mark so the
    /// answer never changes afterwards. Returns the check and one line for the log.
    /// </summary>
    /// <param name="write">False for a dry run: the answer is the same, but the mark is not written.</param>
    public (FirstRunCheck Check, string Line) Settle(string version, DateTime nowUtc, bool write = true)
    {
        var check = Check();
        if (check.Mark is { } m)
            return (check, $"setup: done ({Describe(m)})");
        if (check.Evidence is not { } why)
            return (check, $"setup: not done yet (no {MarkFile}, no earlier couch session, and the settings' screens are not ones Windows has seen); couch mode waits for setup");
        if (!write)
            return (check, $"setup: counts as done, migrated: {why} (dry run: {MarkFile} not written)");
        string line;
        try
        {
            var mark = Write(new SetupMark(nowUtc, version, ByMigration, why));
            line = $"setup: counts as done, migrated: {why}; wrote {MarkFile}";
            check = check with { Mark = mark };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            line = $"setup: counts as done, migrated: {why}; could not write {MarkFile} ({ex.Message}), so this is checked again next start";
        }
        return (check, line);
    }

    /// <summary>Setup's last step: writes the mark. Throws IOException or UnauthorizedAccessException when it cannot.</summary>
    public SetupMark MarkDone(string version, DateTime nowUtc) =>
        Write(new SetupMark(nowUtc, version, BySetup, "setup was finished and saved"));

    private SetupMark Write(SetupMark mark)
    {
        var root = new JsonObject
        {
            ["Completed"] = mark.CompletedUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["Version"] = mark.Version,
            ["How"] = mark.How,
            ["Reason"] = mark.Reason,
        };
        files.CreateDirectory(paths.DataDirectory);
        files.WriteAllText(MarkFile, root.ToJsonString(WriteOptions));
        return mark;
    }

    public static string Describe(SetupMark m) =>
        (m.How.Length == 0 ? "setup.json" : m.How)
        + (m.CompletedUtc == default ? "" : " on " + m.CompletedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        + (m.Version.Length == 0 ? "" : $" by version {m.Version}")
        + (m.Reason.Length == 0 ? "" : $": {m.Reason}");

    /// <summary>Why an install without the mark already counts as set up (the rule above), or null.</summary>
    public string? Evidence() => AllEvidence(firstOnly: true).FirstOrDefault();

    /// <summary>Every part of the migration rule that holds here (`maru-agent check setup` lists them). Read only.</summary>
    public IReadOnlyList<string> AllEvidence() => AllEvidence(firstOnly: false);

    private List<string> AllEvidence(bool firstOnly)
    {
        var found = new List<string>();
        string state = Path.Combine(paths.DataDirectory, "state.json");
        if (files.FileExists(state) && CouchSessionRan(state))
        {
            found.Add("a couch session ran on this PC before (state.json)");
            if (firstOnly) return found;
        }
        if (files.FileExists(paths.SettingsFile) && knownScreens is not null)
        {
            var load = new SettingsLoader(files, paths).Load();
            if (load.FileUnreadable) return found;
            IReadOnlyCollection<string> seen;
            try { seen = knownScreens(); }
            catch (Exception) { return found; }
            var s = load.Settings;
            bool tv = s.TvMonitorId.Length > 0 && seen.Contains(s.TvMonitorId, StringComparer.OrdinalIgnoreCase);
            var desk = s.DeskMonitorIds.Where(d => seen.Contains(d, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (tv && desk.Length > 0)
                found.Add($"settings.json names screens Windows has seen on this PC (TV {s.TvMonitorId}, desk {string.Join(", ", desk)})");
        }
        return found;
    }

    private bool CouchSessionRan(string state)
    {
        try
        {
            if (JsonNode.Parse(files.ReadAllText(state)) is not JsonObject root) return false;
            bool couch = root["Couch"] is JsonValue c && c.TryGetValue(out bool b) && b;
            long since = root["CouchSinceTicks"] is JsonValue t && t.TryGetValue(out long l) ? l : 0;
            return couch || since > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException)
        {
            return false;
        }
    }
}

/// <summary>
/// The agent's gate in front of couch mode (A-13): until setup is done, the controller watcher,
/// the keyboard shortcut, the tray's TV mode and resume do not enter couch mode; each says so
/// in the log, and the tray offers "Set up Maru…" instead. Once done it stays done for the run.
/// </summary>
public sealed class SetupGate
{
    private readonly FirstRun? _firstRun;
    private bool _done;

    /// <summary>Maru.exe's switch for setup in a window on the desk (the tray's Set up Maru…, the desk window's Set up again).</summary>
    public const string ShellSwitch = "--setup";

    public const string TrayItem = $"Set up {Brand.AppName}…";
    public const string BalloonTitle = $"Set up {Brand.AppName}";
    public const string BalloonText = $"Set up {Brand.AppName} to use it on your TV. Click here to start.";

    /// <summary>
    /// A tray started before setup opens setup by itself: right after the install there was only a
    /// notification, which Windows may not show, and an icon most people never find. Not in a dry
    /// run, and not over a warning (<paramref name="notice"/>: the shell that would show setup was
    /// not found).
    /// </summary>
    public static bool OpensSetupAtStart(bool setUp, bool live, bool notice) => !setUp && live && !notice;

    /// <param name="settled">The answer FirstRun.Settle gave at start.</param>
    public SetupGate(FirstRun firstRun, FirstRunCheck settled)
    {
        _firstRun = firstRun;
        _done = settled.Done;
    }

    private SetupGate() => _done = true;

    /// <summary>A gate that is always open (tests, and code from before the gate).</summary>
    public static SetupGate Open { get; } = new();

    /// <summary>Done now? Before setup this reads only whether setup.json has appeared (setup in the shell writes it).</summary>
    public bool IsSetUp
    {
        get
        {
            if (_done) return true;
            if (_firstRun?.ReadMark() is not null) _done = true;
            return _done;
        }
    }

    /// <summary>May <paramref name="who"/> start couch mode? When not, logs "who: not set up yet; …" and says no.</summary>
    public bool Allows(string who, Serilog.ILogger log, string ignoring = "not starting couch mode")
    {
        if (IsSetUp) return true;
        Couch.Core.Logging.LogExtensions.Line(log, $"{who}: not set up yet; {ignoring} (Set up {Brand.AppName} from the tray first)");
        return false;
    }
}
