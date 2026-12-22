using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couch.Core.Install;

/// <summary>The three things an update can do, in order.</summary>
public enum UpdateStep
{
    /// <summary>Ask the feed whether a newer version exists. Downloads nothing.</summary>
    Check,
    /// <summary>Fetch the newer package into the install folder's packages\ (not applied).</summary>
    Download,
    /// <summary>Close Couch, swap in the new version and start it again.</summary>
    Apply,
}

/// <summary>
/// What is known when an update step is asked for. Gathered by maru-agent (Velopack, state.json),
/// decided here so the rules can be tested without either.
/// </summary>
/// <param name="Feed">UpdateSource, read by UpdateFeed.From.</param>
/// <param name="Installed">Velopack says this copy was installed (or unzipped portable), not run from
/// a build folder.</param>
/// <param name="InCouchSession">state.json says couch mode is on (CouchState.Couch).</param>
/// <param name="Available">The newer version the feed offers, after a check; null when none or not
/// checked.</param>
/// <param name="Downloaded">A newer version is already downloaded and waiting (Velopack's
/// UpdatePendingRestart).</param>
/// <param name="InstallRoot">The Velopack install folder (%LOCALAPPDATA%\MaruApp when installed).</param>
/// <param name="DataDirectory">Couch's data folder (%LOCALAPPDATA%\Maru): settings, logs, library, TV
/// key.</param>
public sealed record UpdateFacts(
    UpdateFeed Feed,
    bool Installed,
    bool InCouchSession,
    string? Available,
    bool Downloaded,
    string InstallRoot,
    string DataDirectory);

/// <summary>Whether a step may go ahead, and why, in words for the screen and the log.</summary>
public sealed record UpdateDecision(bool Allowed, string Reason)
{
    public static UpdateDecision Yes(string reason) => new(true, reason);
    public static UpdateDecision No(string reason) => new(false, reason);
}

/// <summary>
/// The rules for updating an installed Couch:
/// nothing happens unless UpdateSource is set; a build folder is never updated; an update is never
/// applied in the middle of a couch session; and an update must never be able to touch the data
/// folder, so the install folder and the data folder must be separate.
/// </summary>
public static class UpdateRules
{
    public const string SessionWaitText = $"{Couch.Core.Brand.AppName} is in couch mode. The update is applied only at the desk, so it waits until you are back.";
    public const string NotInstalledText = $"This copy of {Couch.Core.Brand.AppName} is not installed (it runs from a build folder), so it cannot be updated.";

    public static UpdateDecision Decide(UpdateStep step, UpdateFacts f)
    {
        if (!f.Feed.CanCheck)
            return UpdateDecision.No(f.Feed.Kind == UpdateFeedKind.Invalid ? $"Update source not usable ({f.Feed.Location}): {f.Feed.Reason}." : "Updates are off: no update source is set.");
        if (!f.Installed) return UpdateDecision.No(NotInstalledText);
        if (step == UpdateStep.Check) return UpdateDecision.Yes("checking " + f.Feed.Location);

        if (Overlaps(f.InstallRoot, f.DataDirectory))
            return UpdateDecision.No($"The install folder ({f.InstallRoot}) and the data folder ({f.DataDirectory}) overlap, so an update could touch settings and the library. Nothing was changed.");

        if (step == UpdateStep.Download)
        {
            if (f.Downloaded) return UpdateDecision.No("The update is already downloaded.");
            return f.Available is null ? UpdateDecision.No($"{Couch.Core.Brand.AppName} is up to date.") : UpdateDecision.Yes($"downloading {Couch.Core.Brand.AppName} {f.Available}");
        }

        // Apply.
        if (f.Available is null && !f.Downloaded) return UpdateDecision.No($"{Couch.Core.Brand.AppName} is up to date.");
        if (f.InCouchSession) return UpdateDecision.No(SessionWaitText);
        return UpdateDecision.Yes($"applying {Couch.Core.Brand.AppName} {f.Available ?? "(downloaded)"} and restarting");
    }

    /// <summary>
    /// What maru-agent is started with after the update, or null when nothing is to be started.
    /// Applying stops every Maru program in the install folder, so the tray (if one was running)
    /// and the window the update was started from are started again: Velopack starts the new
    /// maru-agent with these arguments, and its `relaunch` command (ParseRelaunch) starts the
    /// tray in a console that is never shown, with exactly the arguments it was started with
    /// ("tray --live" stays live, "tray" stays a dry run), then the shell or the settings window.
    /// Only a tray is started again: a watch or couch run belongs to a terminal someone opened.
    /// An agent that did not say how it was started (older than 0.1.1, or found only by its
    /// process) is taken to be the tray as start with Windows and the Start menu start it.
    /// </summary>
    /// <summary>What an update needs free beyond its package's own size, for Windows and Maru's own
    /// files meanwhile.</summary>
    public const long RoomMargin = 200L * 1024 * 1024;

    /// <summary>
    /// Whether the install folder's drive has room for an update: the package three times over
    /// (the download, its unpacked files, and the version running now kept until the swap) plus
    /// <see cref="RoomMargin"/>. Not known (no size, or no drive): it goes ahead as before. The
    /// reason says how much is needed and free, in gigabytes, and on which drive.
    /// </summary>
    public static UpdateDecision Room(long? packageBytes, long? freeBytes, string installRoot)
    {
        if (packageBytes is not { } package || package <= 0 || freeBytes is not { } free) return UpdateDecision.Yes("the room needed is not known; going ahead");
        long needed = package * 3 + RoomMargin;
        if (free >= needed) return UpdateDecision.Yes("there is room");
        string drive = Path.GetPathRoot(installRoot) is { Length: > 0 } root ? root.TrimEnd('\\', '/') : "the drive";
        return UpdateDecision.No($"The update needs about {Gb(needed)} GB free on {drive}, and {Gb(free)} GB is free. Free some space there and try again.");
    }

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString(bytes < 10L * 1073741824 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture);

    public static string[]? RestartArgs(RunningAgent? agent, ReopenAfterUpdate reopen = ReopenAfterUpdate.None)
    {
        var tray = TrayArgs(agent);
        if (tray is null && reopen == ReopenAfterUpdate.None) return null;
        var args = new List<string> { RelaunchCommand };
        if (reopen == ReopenAfterUpdate.Shell) args.Add(ReopenShellFlag);
        if (reopen == ReopenAfterUpdate.SettingsWindow) args.Add(ReopenSettingsFlag);
        if (tray is not null) { args.Add("--"); args.AddRange(tray); }
        return [.. args];
    }

    /// <summary>The arguments the tray is started again with, or null when no tray is to be
    /// started.</summary>
    public static IReadOnlyList<string>? TrayArgs(RunningAgent? agent)
    {
        if (agent is null) return null;
        if (agent.Args is null) return LaunchRules.TrayArguments;
        return agent.Args.Count > 0 && agent.Args[0].Equals("tray", StringComparison.OrdinalIgnoreCase) ? agent.Args : null;
    }

    /// <summary>The command Velopack starts the new maru-agent with after an update.</summary>
    public const string RelaunchCommand = "relaunch";
    public const string ReopenShellFlag = "--shell";
    public const string ReopenSettingsFlag = "--settings-window";

    /// <summary>
    /// Reads `relaunch [--shell | --settings-window] [-- tray args...]` back: what to start.
    /// Null when the arguments are not a relaunch.
    /// </summary>
    public static RelaunchPlan? ParseRelaunch(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !args[0].Equals(RelaunchCommand, StringComparison.OrdinalIgnoreCase)) return null;
        var reopen = ReopenAfterUpdate.None;
        IReadOnlyList<string>? tray = null;
        for (int i = 1; i < args.Count; i++)
        {
            if (args[i] == "--") { tray = args.Skip(i + 1).ToArray(); break; }
            if (args[i].Equals(ReopenShellFlag, StringComparison.OrdinalIgnoreCase)) reopen = ReopenAfterUpdate.Shell;
            else if (args[i].Equals(ReopenSettingsFlag, StringComparison.OrdinalIgnoreCase)) reopen = ReopenAfterUpdate.SettingsWindow;
        }
        return new RelaunchPlan(tray is { Count: > 0 } ? tray : null, reopen);
    }

    /// <summary>`--reopen shell | settings-window` on `update apply`: which window started the
    /// update.</summary>
    public static ReopenAfterUpdate ParseReopen(string? word) => (word ?? "").Trim().ToLowerInvariant() switch
    {
        "shell" => ReopenAfterUpdate.Shell,
        "settings-window" or "settings" => ReopenAfterUpdate.SettingsWindow,
        _ => ReopenAfterUpdate.None,
    };

    /// <summary>A test version: one with a label after a dash ("1.0.5-beta.1"), which GitHub marks Pre-release.</summary>
    public static bool IsTestVersion(string? version) => (version ?? "").Split('+')[0].Contains('-');

    /// <summary>
    /// Whether a version may be offered from GitHub: a regular one always, a test version only with
    /// GetTestVersions on, whatever runs now. This also covers one downloaded before the switch
    /// went off.
    /// </summary>
    public static bool Offers(string? version, bool testVersions) => testVersions || !IsTestVersion(version);

    /// <summary>True when one folder is the other or inside it (case-insensitive, either slash).</summary>
    public static bool Overlaps(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        string x = Norm(a), y = Norm(b);
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }

    private static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
}

/// <summary>
/// The agent running when an update is applied, as it answered over the pipe (IpcQuery): whether
/// a couch session is on, and the command line it was started with (null when it did not say).
/// </summary>
public sealed record RunningAgent(bool InCouch, IReadOnlyList<string>? Args);

/// <summary>The window an update was started from, opened again on the new version.</summary>
public enum ReopenAfterUpdate
{
    None,
    /// <summary>The full-screen shell (its Settings page).</summary>
    Shell,
    /// <summary>The desk's settings window (the tray's Settings).</summary>
    SettingsWindow,
}

/// <summary>What `maru-agent relaunch` starts: the tray with these arguments (null: none), then a
/// window.</summary>
public sealed record RelaunchPlan(IReadOnlyList<string>? TrayArgs, ReopenAfterUpdate Reopen);

/// <summary>Where an update stands, as `maru-agent update ... --json` prints it for the settings
/// screen.</summary>
public enum UpdateState
{
    /// <summary>No usable UpdateSource.</summary>
    Off,
    /// <summary>Run from a build folder; never updated.</summary>
    NotInstalled,
    UpToDate,
    Available,
    /// <summary>Downloaded, waiting to be applied.</summary>
    Downloaded,
    /// <summary>The updater has been started; Couch closes and comes back on the new version.</summary>
    Applying,
    /// <summary>Asked to apply during a couch session; it waits for the desk.</summary>
    WaitingForDesk,
    Failed,
}

/// <summary>
/// One line of JSON between maru-agent and the shell. Current is the running version, Available
/// the newer one (or null). Message is the sentence to show.
/// </summary>
public sealed record UpdateReport(UpdateState State, string Current, string? Available, string Message)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The settings screen offers "Download and restart" only when there is something to
    /// apply.</summary>
    [JsonIgnore]
    public bool CanApply => State is UpdateState.Available or UpdateState.Downloaded;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads the last JSON line of maru-agent's output; anything else is a Failed report.</summary>
    public static UpdateReport Parse(string output)
    {
        string? line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        if (line is null) return new(UpdateState.Failed, "", null, "maru-agent gave no answer" + (output.Trim().Length > 0 ? ": " + output.Trim() : "."));
        try
        {
            return JsonSerializer.Deserialize<UpdateReport>(line, Json) ?? new(UpdateState.Failed, "", null, "maru-agent gave an empty answer.");
        }
        catch (JsonException ex)
        {
            return new(UpdateState.Failed, "", null, "maru-agent's answer could not be read: " + ex.Message);
        }
    }

    /// <summary>
    /// The made-up "an update is ready" answer the screenshots stage (the shell's --capture and
    /// the desk window's --capture-desk), from the build's own version, so a picture of 1.0.0-rc.1
    /// never says it runs 0.1.0 (release candidate check, 6). Never used for a real check.
    /// </summary>
    public static UpdateReport Staged(string current)
    {
        string next = NextVersion(current);
        return new(UpdateState.Available, current, next, $"{Couch.Core.Brand.AppName} {next} is available.");
    }

    /// <summary>
    /// The version after this one, for <see cref="Staged"/>: its last number one higher
    /// ("1.0.0-rc.1" to "1.0.0-rc.2", "1.0.0" to "1.0.1"); build metadata after "+" is dropped.
    /// A version with no number gets ".1" added.
    /// </summary>
    public static string NextVersion(string version)
    {
        string v = (version ?? "").Split('+')[0].Trim();
        int end = v.Length;
        while (end > 0 && !char.IsAsciiDigit(v[end - 1])) end--;
        if (end == 0) return (v.Length == 0 ? "0" : v) + ".1";
        int start = end;
        while (start > 0 && char.IsAsciiDigit(v[start - 1])) start--;
        var number = System.Numerics.BigInteger.Parse(v[start..end], System.Globalization.CultureInfo.InvariantCulture) + 1;
        return v[..start] + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + v[end..];
    }

    /// <summary>"Installed 0.1.0 · Available 0.1.1" for the settings screen.</summary>
    [JsonIgnore]
    public string VersionLine =>
        (Current.Length > 0 ? "Installed " + Current : "Installed version unknown") + (Available is null ? "" : " · Available " + Available);
}
