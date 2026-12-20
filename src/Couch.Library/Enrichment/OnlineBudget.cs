using System.Globalization;
using System.Text.Json;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Library.Enrichment;

/// <summary>
/// A hard cap on the online look's requests, shared by every service (the Steam store,
/// SteamGridDB, IGDB and its Twitch sign-in): at most <see cref="PerLook"/> in one look and
/// <see cref="PerHour"/> in any hour across looks (the OnlineRequestsPerLook and
/// OnlineRequestsPerHour settings). Looks are automatic (at start, on coming to the front, on
/// folder changes, hourly), so a bug or a service answering oddly must never turn into
/// thousands of requests on the person's key. A request past a cap is not sent; the game waits
/// for a later look, and the cap is logged once per look. The hour's requests are kept on disk
/// (times only), so restarting does not reset the hour.
/// </summary>
public sealed class OnlineBudget
{
    private readonly object _gate = new();
    private readonly Queue<DateTime> _hour = new();
    private readonly Func<DateTime> _now;
    private readonly ILogger _log;
    private readonly string? _path;
    private int _look;
    private bool _toldLook, _toldHour, _dirty, _inLook;

    /// <param name="path">Where the last hour's request times are kept (null: memory only).</param>
    public OnlineBudget(int perLook, int perHour, ILogger log, Func<DateTime>? utcNow = null, string? path = null)
    {
        PerLook = Math.Max(0, perLook);
        PerHour = Math.Max(0, perHour);
        _log = log;
        _now = utcNow ?? (() => DateTime.UtcNow);
        _path = path;
        Load();
    }

    public int PerLook { get; }
    public int PerHour { get; }

    /// <summary>Requests sent in this look.</summary>
    public int ThisLook { get { lock (_gate) return _look; } }

    /// <summary>Requests sent in the last hour.</summary>
    public int LastHour { get { lock (_gate) { Expire(); return _hour.Count; } } }

    /// <summary>A cap was reached in this look: what was not asked waits for a later one.</summary>
    public bool CapReached { get; private set; }

    /// <summary>No more requests may be sent now.</summary>
    public bool Exhausted
    {
        get
        {
            lock (_gate)
            {
                Expire();
                return (_inLook && _look >= PerLook) || _hour.Count >= PerHour;
            }
        }
    }

    /// <summary>A new look: its own count starts at zero; the hour's carries on.</summary>
    public void StartLook()
    {
        lock (_gate)
        {
            _inLook = true;
            _look = 0;
            _toldLook = _toldHour = false;
            CapReached = false;
        }
    }

    /// <summary>
    /// The look is over: requests the person asks for between looks (the Edit game picker) are
    /// held only by the hour's cap.
    /// </summary>
    public void EndLook()
    {
        lock (_gate) _inLook = false;
    }

    /// <summary>Counts one request to <paramref name="service"/>, or says no (and logs the cap once a look) when a cap is reached.</summary>
    public bool TryTake(string service)
    {
        lock (_gate)
        {
            Expire();
            if (_inLook && _look >= PerLook)
            {
                CapReached = true;
                if (!_toldLook)
                    _log.Line($"library: online details: the cap of {PerLook} request(s) a look is reached (setting OnlineRequestsPerLook) at {service}; the rest wait for a later look");
                _toldLook = true;
                return false;
            }
            if (_hour.Count >= PerHour)
            {
                CapReached = true;
                if (!_toldHour)
                    _log.Line($"library: online details: the cap of {PerHour} request(s) an hour is reached (setting OnlineRequestsPerHour) at {service}; the rest wait until the hour allows more");
                _toldHour = true;
                return false;
            }
            _look++;
            _hour.Enqueue(_now());
            _dirty = true;
            return true;
        }
    }

    private void Expire()
    {
        var now = _now();
        // The PC's clock was set back: times still to come would never leave the hour. They count from now.
        if (_hour.Any(t => t > now))
        {
            var times = _hour.Select(t => t > now ? now : t).ToList();
            _hour.Clear();
            foreach (var t in times) _hour.Enqueue(t);
            _dirty = true;
        }
        var since = now - TimeSpan.FromHours(1);
        while (_hour.Count > 0 && _hour.Peek() <= since) { _hour.Dequeue(); _dirty = true; }
    }

    /// <summary>Keeps the last hour's request times on disk (only when they changed).</summary>
    public void Save()
    {
        if (_path is null) return;
        lock (_gate)
        {
            Expire();
            if (!_dirty) return;
            try
            {
                if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                string temp = _path + ".new";
                File.WriteAllText(temp, JsonSerializer.Serialize(_hour.Select(t => t.ToString("O", CultureInfo.InvariantCulture)).ToArray()));
                File.Move(temp, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"library: online details: the request times could not be kept ({ex.GetType().Name})");
            }
        }
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            var times = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_path)) ?? [];
            var now = _now();
            foreach (var t in times.Select(s => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : (DateTime?)null)
                         .OfType<DateTime>().Where(d => d <= now).Order())
                _hour.Enqueue(t);
            Expire();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"library: online details: the kept request times could not be read ({ex.GetType().Name}); the hour starts empty");
        }
    }
}
