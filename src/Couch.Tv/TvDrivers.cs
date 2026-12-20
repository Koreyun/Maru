using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Tv;

/// <summary>What a driver can tell without sending anything to the TV.</summary>
public sealed record TvProbe(bool Ready, string Summary);

/// <summary>
/// One TV brand. The session only sees ITv; the agent picks the driver by the TvBrand
/// setting. How to add a brand: docs/TV-DRIVERS.md.
/// </summary>
public interface ITvDriver : ITv
{
    /// <summary>The TvBrand value that selects this driver.</summary>
    string Name { get; }

    /// <summary>Read only: is it set up and able to send? Must never contact the TV.</summary>
    TvProbe Probe();

    /// <summary>
    /// Before the program exits: waits up to <paramref name="limit"/> for commands this driver
    /// still has on their way, so leaving couch mode and quitting at once still sends the TV home.
    /// True when nothing is left.
    /// </summary>
    bool WaitIdle(TimeSpan limit) => true;
}

/// <summary>TvBrand = none: Couch leaves the TV alone (switch it on and pick the input by hand).</summary>
public sealed class NoTv(ILogger log) : ITvDriver, Couch.Core.Audio.ITvVolume
{
    public string Name => TvDrivers.None;
    public void WakeAndShowPc() => log.Line("tv: no TV driver (TvBrand none); not waking the TV");
    public void GoHome() => log.Line("tv: no TV driver (TvBrand none); leaving the TV as it is");
    public void Sleep() => log.Line("tv: no TV driver (TvBrand none); leaving the TV as it is");
    public void Press(Couch.Core.Audio.TvVolumeKey key, int times) => log.Line($"tv: no TV driver (TvBrand none); the TV's volume is not changed ({Couch.Core.Audio.TvVolumeKeys.Name(key)} x{times})");
    public TvProbe Probe() => new(false, "TvBrand is none: Maru does not control the TV");
}

/// <summary>
/// The driver the TvBrand setting names now. Setup picks the TV while the agent already runs, so
/// the brand is read each time the TV is asked for something; each driver is made once.
/// </summary>
/// <param name="brand">TvBrand as it is now.</param>
/// <param name="make">Makes the driver for a brand (<see cref="TvDrivers.Create"/>).</param>
public sealed class ChosenTv(Func<string> brand, Func<string, ITvDriver> make, ILogger log) : ITvDriver, Couch.Core.Audio.ITvVolume
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ITvDriver> _made = new(StringComparer.OrdinalIgnoreCase);
    private string? _last;

    private ITvDriver Now
    {
        get
        {
            string b = brand();
            lock (_gate)
            {
                if (!_made.TryGetValue(b, out var driver)) _made[b] = driver = make(b);
                if (_last is not null && !string.Equals(_last, b, StringComparison.OrdinalIgnoreCase))
                    log.Line($"tv: TvBrand is {b} now (was {_last}); using that driver from here on");
                _last = b;
                return driver;
            }
        }
    }

    public string Name => Now.Name;
    public void WakeAndShowPc() => Now.WakeAndShowPc();
    public void GoHome() => Now.GoHome();
    public void Sleep() => Now.Sleep();
    public TvProbe Probe() => Now.Probe();

    public void Press(Couch.Core.Audio.TvVolumeKey key, int times) =>
        (Now as Couch.Core.Audio.ITvVolume ?? Couch.Core.Audio.NoTvVolume.Instance).Press(key, times);

    public bool WaitIdle(TimeSpan limit)
    {
        ITvDriver[] all;
        lock (_gate) all = [.. _made.Values];
        return all.Select(d => d.WaitIdle(limit)).ToArray().All(idle => idle);
    }
}

public static class TvDrivers
{
    public const string AndroidTv = "androidtv";
    public const string WebOs = "lg";
    public const string None = "none";

    /// <summary>The driver TvBrand names. Unknown names fall back to none, with a warning.</summary>
    public static ITvDriver Create(CouchSettings settings, Func<ITvDriver> androidTv, ILogger log, Func<ITvDriver>? webOs = null)
    {
        if (string.Equals(settings.TvBrand, AndroidTv, StringComparison.OrdinalIgnoreCase)) return androidTv();
        if (webOs is not null && string.Equals(settings.TvBrand, WebOs, StringComparison.OrdinalIgnoreCase)) return webOs();
        if (!string.Equals(settings.TvBrand, None, StringComparison.OrdinalIgnoreCase))
            log.Warn($"tv: TvBrand '{settings.TvBrand}' is not a known TV driver ({AndroidTv}, {WebOs}, {None}); the TV will not be controlled");
        return new NoTv(log);
    }
}
