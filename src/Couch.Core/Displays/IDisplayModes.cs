namespace Couch.Core.Displays;

/// <summary>
/// One screen's modes, for matching the TV's refresh rate to a film (RefreshRateSwitcher). Every
/// call names the screen by its short monitor ID (HEC002F); a screen that is not in use has no
/// modes and no current mode. Only <see cref="Apply"/> and <see cref="Restore"/> change
/// anything, and they are wrapped by DryRun.DisplayModes unless the agent runs with --live.
/// </summary>
public interface IDisplayModes
{
    /// <summary>Every mode the screen offers, one per size and rate (interlaced modes left out). Empty when it is not in use. Read only.</summary>
    IReadOnlyList<DisplayMode> List(string monitorId);

    /// <summary>The mode it shows now, or null when it is not in use. Read only.</summary>
    DisplayMode? Current(string monitorId);

    /// <summary>
    /// Asks the graphics driver whether it would accept the mode, without changing anything
    /// (Windows' CDS_TEST). 0 = it would, else the Windows code. Read only.
    /// </summary>
    int Test(string monitorId, DisplayMode mode) => 0;

    /// <summary>Shows this mode until it is put back, without saving it as the screen's setting. 0 = done, else the Windows code.</summary>
    int Apply(string monitorId, DisplayMode mode);

    /// <summary>Puts back the mode the screen had before <see cref="Apply"/>. 0 = done, else the Windows code.</summary>
    int Restore(string monitorId, DisplayMode previous);
}

/// <summary>No screen modes at all (tests and places that never match a film): nothing is listed, nothing changes.</summary>
public sealed class NoDisplayModes : IDisplayModes
{
    public static readonly NoDisplayModes Instance = new();

    public IReadOnlyList<DisplayMode> List(string monitorId) => [];
    public DisplayMode? Current(string monitorId) => null;
    public int Apply(string monitorId, DisplayMode mode) => -1;
    public int Restore(string monitorId, DisplayMode previous) => -1;
}
