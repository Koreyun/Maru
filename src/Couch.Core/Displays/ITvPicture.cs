namespace Couch.Core.Displays;

/// <summary>A screen's HDR as Windows reports it: whether it can, and whether it is on now.</summary>
public sealed record HdrState(bool Supported, bool On)
{
    public override string ToString() => !Supported ? "no HDR" : On ? "HDR on" : "HDR off";
}

/// <summary>
/// The TV's picture for a title's own profile: its mode, size
/// included (unlike <see cref="IDisplayModes"/>, which only ever changes the rate), and its HDR.
/// Every call names the screen by its short monitor ID (HEC002F). Only <see cref="SetMode"/> and
/// <see cref="SetHdr"/> change anything, and they are wrapped by DryRun.TvPicture unless the
/// agent runs with --live. A mode change is never saved as the screen's setting, so a restart
/// brings the TV's own mode back by itself.
/// </summary>
public interface ITvPicture
{
    /// <summary>Every mode the screen offers (interlaced left out). Empty when it is not in use. Read only.</summary>
    IReadOnlyList<DisplayMode> Modes(string monitorId);

    /// <summary>The mode it shows now, or null when it is not in use. Read only.</summary>
    DisplayMode? Mode(string monitorId);

    /// <summary>Would the graphics driver accept this mode (CDS_TEST)? 0 = yes. Changes nothing.</summary>
    int TestMode(string monitorId, DisplayMode mode);

    /// <summary>Shows this mode (size and rate) until it is put back. 0 = done, else the Windows code.</summary>
    int SetMode(string monitorId, DisplayMode mode);

    /// <summary>The screen's HDR now, or null when it is not in use or cannot be read. Read only.</summary>
    HdrState? Hdr(string monitorId);

    /// <summary>Switches the screen's HDR on or off. 0 = done, else the Windows code.</summary>
    int SetHdr(string monitorId, bool on);
}

/// <summary>No TV picture at all (tests, places that never apply a profile): nothing is listed, nothing changes.</summary>
public sealed class NoTvPicture : ITvPicture
{
    public static readonly NoTvPicture Instance = new();

    public IReadOnlyList<DisplayMode> Modes(string monitorId) => [];
    public DisplayMode? Mode(string monitorId) => null;
    public int TestMode(string monitorId, DisplayMode mode) => -1;
    public int SetMode(string monitorId, DisplayMode mode) => -1;
    public HdrState? Hdr(string monitorId) => null;
    public int SetHdr(string monitorId, bool on) => -1;
}
