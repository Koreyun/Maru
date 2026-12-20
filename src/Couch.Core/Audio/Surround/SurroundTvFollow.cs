using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Audio.Surround;

/// <summary>The TV's volume as it reports it: with a soundbar on ARC, the soundbar's (0 to 100).</summary>
public sealed record TvVolume(int Level, bool Muted, string Output);

/// <summary>Tells of the TV's volume while it is open (Couch.Tv: an LG over the network; tests: a fake).</summary>
public interface ITvVolumeWatch : IDisposable
{
    /// <summary>Raised on a background thread: once when it connects, then on every change.</summary>
    event Action<TvVolume>? Changed;
}

/// <summary>
/// The surround speakers follow the TV remote: the soundbar on ARC changes with
/// the remote by itself, the desk and left speakers did not. While surround plays and
/// <see cref="CouchSettings.SurroundFollowTv"/> is on, the TV's volume is watched and each step
/// away from <see cref="CouchSettings.SurroundTvVolumeAt"/> (the volume the speakers were matched
/// at) moves the surround speakers by about <see cref="CouchSettings.SurroundDbPerTvStep"/>, in
/// proportion all the way down: silent together at 0.
/// </summary>
public sealed class SurroundTvFollow : IDisposable
{
    public const double MinDb = -60, MaxDb = 12;

    private readonly Func<ITvVolumeWatch?> _open;
    private readonly Func<CouchSettings> _settings;
    private readonly Action<int> _saveMatchedAt;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private ITvVolumeWatch? _watch;
    private ISurroundFollow? _session;
    private TvVolume? _last; // kept between films, so the next one starts at the right level

    public SurroundTvFollow(Func<ITvVolumeWatch?> open, Func<CouchSettings> settings, Action<int> saveMatchedAt, ILogger log)
    {
        _open = open;
        _settings = settings;
        _saveMatchedAt = saveMatchedAt;
        _log = log;
    }

    /// <summary>Follows <see cref="SurroundNow"/> from here on (the shell does this once at start).</summary>
    public SurroundTvFollow Attach()
    {
        SurroundNow.PlayingChanged += OnPlaying;
        return this;
    }

    /// <summary>The surround speakers' change in dB at this TV volume (never past -60 or +12).
    /// The sound itself is in proportion to the volume (half the matched volume, half the signal; 0,
    /// nothing), with the rest of the chosen step as an even slope on top, so one press near the
    /// matched volume changes what the setting says and presses near 0 change more.</summary>
    public static double OffsetDb(int volume, int matchedAt, double dbPerStep)
    {
        if (volume <= 0) return MinDb; // and muted: see Apply
        matchedAt = Math.Max(1, matchedAt);
        double nearMatch = 20 / Math.Log(10) / matchedAt; // dB a step the proportional part gives at the match
        double slope = Math.Max(0, dbPerStep - nearMatch);
        return Math.Clamp((volume - matchedAt) * slope + 20 * Math.Log10(volume / (double)matchedAt), MinDb, MaxDb);
    }

    public static double ParseStep(string s) =>
        double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 && d <= 5 ? d : 1;

    /// <summary>Surround started (the session) or stopped (null).</summary>
    public void OnPlaying(ISurroundFollow? session)
    {
        ITvVolumeWatch? old;
        CouchSettings s;
        try { s = _settings(); }
        catch (Exception ex) { _log.Line("surround: follow the TV: settings unreadable: " + ex.Message); return; }
        lock (_gate)
        {
            old = _watch;
            _watch = null;
            _session = session;
        }
        old?.Dispose();
        if (session is null || !s.SurroundFollowTv) return;

        // The last volume heard applies at once; the TV's own answer follows within a second.
        // Not while there is no match: the volume heard next is taken as one, and the last film's is
        // not where the TV is now.
        if (s.SurroundTvVolumeAt <= 0) _last = null;
        else if (_last is { } last) Apply(last, session, s, "last heard");
        ITvVolumeWatch? watch;
        try { watch = _open(); }
        catch (Exception ex) { _log.Line("surround: follow the TV: " + ex.Message); return; }
        if (watch is null) { _log.Line("surround: follow the TV: no TV to listen to (an LG set up on the network is needed)"); return; }
        watch.Changed += OnVolume;
        lock (_gate)
        {
            if (_session == session) { _watch = watch; watch = null; }
        }
        watch?.Dispose(); // surround stopped while it opened
        _log.Line("surround: following the TV's volume");
    }

    private void OnVolume(TvVolume v)
    {
        ISurroundFollow? session;
        lock (_gate) session = _session;
        if (session is null) return;
        bool same = _last == v;
        _last = v;
        if (same) return;
        try { Apply(v, session, _settings(), "TV"); }
        catch (Exception ex) { _log.Line("surround: follow the TV: " + ex.Message); }
    }

    private void Apply(TvVolume v, ISurroundFollow session, CouchSettings s, string from)
    {
        int at = s.SurroundTvVolumeAt;
        bool silent = v.Muted || v.Level <= 0;
        if (at <= 0 && silent)
        {
            // Nothing to match at while the soundbar is silent: the first volume heard will do.
            session.SetFollow(MinDb, true);
            _log.Line($"surround: {from} is silent ({v.Output}): surround speakers muted; not matched yet");
            return;
        }
        if (at <= 0)
        {
            // Not matched yet: the speakers sound right now, so this is where they were matched.
            at = v.Level;
            try { _saveMatchedAt(at); }
            catch (Exception ex) { _log.Line("surround: follow the TV: could not save the matched volume: " + ex.Message); }
            _log.Line($"surround: matched at TV volume {at} (taken now)");
        }
        double db = OffsetDb(v.Level, at, ParseStep(s.SurroundDbPerTvStep));
        session.SetFollow(db, silent);
        _log.Line($"surround: {from} volume {v.Level}{(v.Muted ? " muted" : "")} ({v.Output}), matched at {at}: surround speakers {db:+0.0;-0.0;0} dB{(silent ? ", muted" : "")}");
    }

    public void Dispose()
    {
        SurroundNow.PlayingChanged -= OnPlaying;
        ITvVolumeWatch? w;
        lock (_gate) { w = _watch; _watch = null; _session = null; }
        w?.Dispose();
    }
}
