using System.Globalization;

namespace Couch.Core.Displays;

/// <summary>
/// A screen refresh rate as a fraction, so the NTSC rates are exact: 23.976 Hz is 24000/1001,
/// 59.94 Hz is 60000/1001. A whole rate (24, 50, 60) has denominator 1.
/// </summary>
public readonly record struct RefreshRate(int Numerator, int Denominator)
{
    /// <summary>How close two rates (or a rate and a frame rate) must be to count as the same: 0.04 %.
    /// 23.976 and 24 differ by 0.1 %, so they never count as the same; a film's 23.976 written
    /// with three decimals does.</summary>
    public const double Tolerance = 0.0004;

    public double Hz => Denominator == 0 ? 0 : (double)Numerator / Denominator;

    /// <summary>One of the NTSC rates, a whole rate slowed by 1000/1001.</summary>
    public bool IsNtsc => Denominator == 1001;

    public static RefreshRate Whole(int hz) => new(hz, 1);

    /// <summary>The NTSC rate below a whole one: Ntsc(24) is 23.976 Hz.</summary>
    public static RefreshRate Ntsc(int nominal) => new(nominal * 1000, 1001);

    /// <summary>
    /// The whole number Windows reports for a rate (DEVMODE's dmDisplayFrequency): 23 for 23.976,
    /// 59 for 59.94, 60 for 60.
    /// </summary>
    public int WindowsHz => IsNtsc ? Numerator / 1000 - 1 : (int)Math.Round(Hz);

    // The whole numbers Windows uses for the NTSC rates: one below a multiple of 24 or 30.
    private static readonly HashSet<int> NtscWholes = [23, 29, 47, 59, 71, 95, 119, 143, 239];

    /// <summary>
    /// A rate from Windows' whole number. Windows lists 23.976 Hz as 23 and 24 Hz as 24, so 23,
    /// 29, 47, 59, 119 and their kin are the 1000/1001 rates (Kodi's rule for Windows, in
    /// xbmc/windowing/windows/WinSystemWin32.cpp, UpdateResolutions).
    /// </summary>
    public static RefreshRate FromWindows(int hz) => NtscWholes.Contains(hz) ? Ntsc(hz + 1) : Whole(hz);

    /// <summary>A rate written by a person or a file ("23.976", "24", "59.94"), snapped to the exact rate it means. Null when it is not a rate.</summary>
    public static RefreshRate? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        if (t.EndsWith("hz", StringComparison.OrdinalIgnoreCase)) t = t[..^2].Trim();
        if (t.EndsWith('p')) t = t[..^1];
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz) || hz <= 0 || hz > 1000) return null;
        return FromHz(hz);
    }

    /// <summary>The exact rate a measured or rounded one means: 23.976 -> 24000/1001, 25.0 -> 25.</summary>
    public static RefreshRate FromHz(double hz)
    {
        int whole = (int)Math.Round(hz);
        if (whole > 0 && Near(hz, whole)) return Whole(whole);
        int nominal = (int)Math.Round(hz * 1.001);
        if (nominal > 0 && Near(hz, nominal * 1000.0 / 1001)) return Ntsc(nominal);
        return new((int)Math.Round(hz * 1000), 1000);
    }

    /// <summary>Is this rate the same as <paramref name="hz"/> (within <see cref="Tolerance"/>)?</summary>
    public bool Matches(double hz) => Near(Hz, hz);

    public bool SameAs(RefreshRate other) => Near(Hz, other.Hz);

    internal static bool Near(double a, double b) => a > 0 && b > 0 && Math.Abs(a - b) <= Tolerance * Math.Max(a, b);

    /// <summary>"23.976", "24", "59.94", "119.88": as TVs and Kodi write them.</summary>
    public string Label => IsNtsc || Denominator != 1
        ? Hz.ToString("0.###", CultureInfo.InvariantCulture)
        : Numerator.ToString(CultureInfo.InvariantCulture);

    public override string ToString() => Label + " Hz";
}

/// <summary>One mode a screen can show: its size and refresh rate. Matching the film only ever changes the rate.</summary>
public sealed record DisplayMode(int Width, int Height, RefreshRate Rate)
{
    public bool SameSize(DisplayMode other) => Width == other.Width && Height == other.Height;

    public override string ToString() => $"{Width}x{Height} @ {Rate}";
}
