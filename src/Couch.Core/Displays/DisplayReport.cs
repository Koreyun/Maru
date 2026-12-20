namespace Couch.Core.Displays;

/// <summary>
/// One monitor Windows lists on one output. An output lists every monitor it has ever driven
/// ("ghost monitors"), so the monitor's own active flag decides whether it is in use, never
/// the output's, and entries are never simply counted.
/// </summary>
/// <param name="DeviceId">e.g. MONITOR\GSM5CE9\{4d36e96e-e325-11ce-bfc1-08002be10318}\0006</param>
/// <param name="Active">The output is attached to the desktop and the monitor's own active flag is set.</param>
/// <param name="Primary">Active, and on the output that is the main display.</param>
/// <param name="OutputName">e.g. \\.\DISPLAY1</param>
/// <param name="RawFlags">The monitor's StateFlags as Windows reported them, for the log.</param>
public sealed record MonitorEntry(string DeviceId, bool Active, bool Primary, string OutputName, int RawFlags)
{
    /// <summary>The short monitor ID (GSM5CE9), the second part of the device ID; '' if there is none.</summary>
    public string ShortId
    {
        get
        {
            var parts = DeviceId.Split('\\');
            return parts.Length > 1 ? parts[1] : "";
        }
    }

    /// <summary>Same test as the prototype: the device ID contains \ID\ (case-insensitive, like -like).</summary>
    public bool Is(string shortId) =>
        shortId.Length > 0 && DeviceId.Contains('\\' + shortId + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>The prototype's report line: id|1 if in use|1 if main|output|raw flags.</summary>
    public override string ToString() =>
        $"{DeviceId}|{(Active ? 1 : 0)}|{(Primary ? 1 : 0)}|{OutputName}|{RawFlags}";
}

/// <summary>
/// What Windows reports about the screens at one moment: every monitor entry on every output,
/// plus Windows' own count of screens that are part of the desktop.
/// </summary>
public sealed record DisplayReport(IReadOnlyList<MonitorEntry> Monitors, int ScreenCount)
{
    public IEnumerable<MonitorEntry> InUse => Monitors.Where(m => m.Active);

    public int ActiveCount => Monitors.Count(m => m.Active);

    /// <summary>
    /// Can the per-monitor report be relied on? Only if it agrees with Windows' screen count
    /// (and something is active at all). See Test-DisplayInfoTrusted.
    /// </summary>
    public bool Trusted => ActiveCount > 0 && ActiveCount == ScreenCount;

    public bool IsActive(string shortId) => Monitors.Any(m => m.Is(shortId) && m.Active);

    public bool IsPrimary(string shortId) => Monitors.Any(m => m.Is(shortId) && m.Primary);

    /// <summary>The output (\\.\DISPLAYn) the monitor is on now, or '' if it is not in use.</summary>
    public string OutputFor(string shortId) =>
        Monitors.FirstOrDefault(m => m.Is(shortId) && m.Active)?.OutputName ?? "";

    /// <summary>All desk monitors on (all = true), or at least one (all = false). See Test-DeskActive.</summary>
    public bool DeskActive(IReadOnlyCollection<string> deskIds, bool all)
    {
        int on = deskIds.Count(IsActive);
        return all ? on == deskIds.Count : on > 0;
    }

    /// <summary>The prototype's log line, so old and new logs can be compared. See Write-DisplayState.</summary>
    public string StateLine(string label) =>
        $"display state ({label}): screens={ScreenCount} trusted={(Trusted ? "True" : "False")} in use: " +
        string.Join("  ;  ", InUse);
}

/// <summary>Reads the current screens. Only reads: never changes any display setting.</summary>
public interface IDisplayReader
{
    DisplayReport Read();
}
