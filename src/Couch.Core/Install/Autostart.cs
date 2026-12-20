using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Install;

/// <summary>The person's own programs that Windows starts at sign-in (HKCU's Run key), by name.</summary>
public interface IStartupEntries
{
    string? Get(string name);

    /// <summary>The entry is there, but switched off in Task Manager or Windows' Startup settings: Windows does not start it.</summary>
    bool IsSwitchedOff(string name);

    /// <summary>Writes the entry, switched on.</summary>
    void Set(string name, string command);

    /// <summary>Removes the entry and what Windows noted about it. Nothing happens when it is not there.</summary>
    void Remove(string name);
}

/// <summary>
/// Start with Windows: the tray, live, in a hidden console, at sign-in. Off until the person
/// switches it on (setup, Settings, or maru-agent autostart on). Kept only in Windows' own list,
/// never in settings.json, so what the switch shows is what Windows will do.
/// </summary>
public sealed class Autostart(IStartupEntries entries, string agentExe, Func<string, bool> fileExists, ILogger log)
{
    public const string Title = "Start with Windows";
    public const string Help = $"{Brand.AppName} starts in the background when you sign in, so the controller works right after a restart. No window opens.";

    /// <summary>The command line registered.</summary>
    public static string CommandFor(string exe) => $"conhost.exe --headless \"{exe}\" {string.Join(' ', LaunchRules.TrayArguments)}";

    /// <summary>The registered command: Maru's, else the one from before the rename; null when there is none.</summary>
    public string? Command => entries.Get(Brand.AutostartValue) ?? entries.Get(Brand.FormerAutostartValue);

    /// <summary>Windows will start Maru: an entry is there, not switched off, and its program exists.</summary>
    public bool IsOn
    {
        get
        {
            string name = entries.Get(Brand.AutostartValue) is null ? Brand.FormerAutostartValue : Brand.AutostartValue;
            return entries.Get(name) is { } command && !entries.IsSwitchedOff(name) && (ProgramIn(command) is not { } exe || fileExists(exe));
        }
    }

    /// <summary>Switches it. Returns why it could not be, in words, or null.</summary>
    public string? Switch(bool on)
    {
        string before = Command ?? "none";
        try
        {
            if (on) entries.Set(Brand.AutostartValue, CommandFor(agentExe));
            else entries.Remove(Brand.AutostartValue);
            // One entry only: the old name's would start a second tray.
            entries.Remove(Brand.FormerAutostartValue);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.Warn($"autostart: could not switch {(on ? "on" : "off")}: {ex.GetType().Name}: {ex.Message}; before: {before}; now: {Command ?? "none"}");
            return $"Windows did not let {Brand.AppName} change its list of startup apps.";
        }
        log.Line($"autostart: {(on ? "on" : "off")}; before: {before}; now: {Command ?? "none"}");
        return null;
    }

    /// <summary>
    /// The installed maru-agent.exe: beside this program when this is an installed copy (Velopack's
    /// Update.exe sits in the folder above), else in the usual install folder. Null when Maru is not
    /// installed: a build folder is never registered.
    /// </summary>
    public static string? InstalledAgent(string programFolder, string localAppData, Func<string, bool> fileExists)
    {
        foreach (string current in new[] { programFolder.TrimEnd('\\', '/'), Path.Combine(localAppData, Brand.PackId, "current") })
        {
            string agent = Path.Combine(current, Brand.AgentProcess + ".exe");
            if (Path.GetDirectoryName(current) is { } root && fileExists(Path.Combine(root, "Update.exe")) && fileExists(agent)) return agent;
        }
        return null;
    }

    /// <summary>The program in quotes in a registered command, or null.</summary>
    private static string? ProgramIn(string command) => command.Split('"') is { Length: >= 3 } parts ? parts[1] : null;
}
