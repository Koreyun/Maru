using System.Globalization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Audio;

/// <summary>A volume key on the TV's own remote.</summary>
public enum TvVolumeKey
{
    Up,
    Down,
    /// <summary>Mute on, or off again: the TV keeps the state, Maru cannot read it.</summary>
    Mute,
}

public static class TvVolumeKeys
{
    /// <summary>The wire name (TvVolumeRequest.Key).</summary>
    public static string Name(TvVolumeKey key) => key switch
    {
        TvVolumeKey.Up => "up",
        TvVolumeKey.Down => "down",
        _ => "mute",
    };

    public static TvVolumeKey? Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "up" => TvVolumeKey.Up,
        "down" => TvVolumeKey.Down,
        "mute" => TvVolumeKey.Mute,
        _ => null,
    };

    /// <summary>What the toast says after a press.</summary>
    public static string Toast(TvVolumeKey key) => key switch
    {
        TvVolumeKey.Up => "TV volume up",
        TvVolumeKey.Down => "TV volume down",
        _ => "TV sound muted or back on",
    };
}

/// <summary>
/// The TV's own volume, pressed like its remote's keys. The Android TV driver sends adb's
/// "input keyevent" (KEYCODE_VOLUME_UP 24, KEYCODE_VOLUME_DOWN 25, KEYCODE_VOLUME_MUTE 164);
/// the agent wraps it with DryRun.TvVolume unless it runs --live; tests fake it. Never blocks.
/// </summary>
public interface ITvVolume
{
    /// <summary>Presses <paramref name="key"/> <paramref name="times"/> times in one go.</summary>
    void Press(TvVolumeKey key, int times);
}

/// <summary>No TV driver: nothing to press.</summary>
public sealed class NoTvVolume : ITvVolume
{
    public static readonly NoTvVolume Instance = new();
    public void Press(TvVolumeKey key, int times) { }
}

/// <summary>Presses to send at once, in order (one adb command each).</summary>
public sealed record TvVolumeSend(IReadOnlyList<(TvVolumeKey Key, int Times)> Presses)
{
    public override string ToString() => string.Join(", ", Presses.Select(p => $"{TvVolumeKeys.Name(p.Key)} x{p.Times.ToString(CultureInfo.InvariantCulture)}"));
}

/// <summary>
/// Throttles and coalesces volume presses (a held LB or RB repeats every 110 ms, then 55 ms):
/// the first press goes at once; presses within <see cref="Interval"/> of the last send wait
/// and go together when it has passed, up and down netted against each other, mute by its
/// parity (twice is nothing), at most <see cref="MaxPerSend"/> steps per send and
/// <see cref="MaxQueued"/> waiting (so letting go stops the TV soon). Pure: the caller passes the
/// time and runs <see cref="Flush"/> at <see cref="DueAt"/>.
/// </summary>
public sealed class TvVolumeThrottle(TimeSpan? interval = null, int maxPerSend = 4, int maxQueued = 8)
{
    public TimeSpan Interval { get; } = interval ?? TimeSpan.FromMilliseconds(150);
    public int MaxPerSend { get; } = maxPerSend;
    public int MaxQueued { get; } = maxQueued;

    private DateTime? _lastSend;
    private int _steps;     // + up, - down
    private bool _mute;     // an odd number of mute presses waits
    private DateTime? _due;

    /// <summary>When the waiting presses may go (null: nothing waits).</summary>
    public DateTime? DueAt => _due;

    public bool Waiting => _steps != 0 || _mute;

    /// <summary>A press: what to send now, or null when it waits (or cancelled one that waited).</summary>
    public TvVolumeSend? Press(TvVolumeKey key, DateTime now)
    {
        // The PC's clock was set back: the last send is not in the future, so presses do not wait for it.
        if (now < _lastSend) _lastSend = null;
        bool free = !Waiting && (_lastSend is not { } last || now - last >= Interval);
        if (free)
        {
            _lastSend = now;
            return new TvVolumeSend([(key, 1)]);
        }
        switch (key)
        {
            case TvVolumeKey.Up: _steps = Math.Min(_steps + 1, MaxQueued); break;
            case TvVolumeKey.Down: _steps = Math.Max(_steps - 1, -MaxQueued); break;
            default: _mute = !_mute; break;
        }
        _due = Waiting ? (_lastSend ?? now) + Interval : null;
        return null;
    }

    /// <summary>The waiting presses, once <see cref="DueAt"/> has come; null before then or when none wait.</summary>
    public TvVolumeSend? Flush(DateTime now)
    {
        if (!Waiting || _due is not { } due || (now < due && due - now <= Interval)) return null; // further off than that: the clock went back
        var presses = new List<(TvVolumeKey, int)>();
        if (_mute) presses.Add((TvVolumeKey.Mute, 1));
        int take = Math.Min(Math.Abs(_steps), MaxPerSend);
        if (take > 0) presses.Add((_steps > 0 ? TvVolumeKey.Up : TvVolumeKey.Down, take));
        _mute = false;
        _steps -= Math.Sign(_steps) * take;
        _lastSend = now;
        _due = Waiting ? now + Interval : null;
        return new TvVolumeSend(presses);
    }
}

/// <summary>
/// The agent's TV volume: presses through the throttle to the TV (or the dry run). Each send
/// logs the state before (the TV does not say its level, so what was pressed so far), what was
/// pressed, and after. <paramref name="later"/> runs an action after a delay (a timer in the
/// agent; tests run it by hand).
/// </summary>
public sealed class TvVolumeControl(ITvVolume tv, ILogger log, Func<DateTime> now, Action<TimeSpan, Action> later, TvVolumeThrottle? throttle = null)
{
    private readonly TvVolumeThrottle _throttle = throttle ?? new TvVolumeThrottle();
    private readonly object _gate = new();
    private bool _scheduled;
    private int _sent;

    /// <summary>Presses sent to the TV since this agent started (for the log and tests).</summary>
    public int Sent { get { lock (_gate) return _sent; } }

    public void Press(TvVolumeKey key, string why)
    {
        TvVolumeSend? send;
        lock (_gate)
        {
            send = _throttle.Press(key, now());
            if (send is null)
            {
                log.Line($"tv volume: {TvVolumeKeys.Name(key)} ({why}) waits {_throttle.Interval.TotalMilliseconds:0} ms to go with the next presses");
                Schedule();
            }
        }
        if (send is not null) Send(send, why);
    }

    private void Schedule()
    {
        if (_scheduled || _throttle.DueAt is not { } due) return;
        _scheduled = true;
        var wait = due - now();
        later(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > _throttle.Interval ? _throttle.Interval : wait, Tick);
    }

    /// <summary>The throttle's time has come: what waited goes, and the next wait is set.</summary>
    public void Tick()
    {
        TvVolumeSend? send;
        lock (_gate)
        {
            _scheduled = false;
            send = _throttle.Flush(now());
            Schedule();
        }
        if (send is not null) Send(send, "held");
    }

    private void Send(TvVolumeSend send, string why)
    {
        if (send.Presses.Count == 0) return;
        int before;
        lock (_gate) before = _sent;
        foreach (var (key, times) in send.Presses)
        {
            try { tv.Press(key, times); }
            catch (Exception ex)
            {
                log.Warn($"tv volume: {TvVolumeKeys.Name(key)} x{times} could not be sent: {ex.Message}");
                return;
            }
        }
        int after;
        lock (_gate) after = _sent += send.Presses.Sum(p => p.Times);
        log.Line($"tv volume: before: {before} press(es) sent (the TV does not report its level) -> {send} ({why}) -> after: {after}");
    }
}

/// <summary>
/// Whether the controller's volume goes to the TV: the setting ControlTvVolume is on,
/// couch mode is on, and Windows plays to the TV itself over HDMI: the device in use is the TV's
/// (its name holds CouchAudioDevice) and has no formats set for a receiver ("Sound to a
/// receiver"). Otherwise the volume stays Windows' own.
/// </summary>
public static class TvVolumeRule
{
    public sealed record Decision(bool ToTv, string Why);

    public static Decision Decide(bool setting, bool tvControl, bool inCouch, SoundOutput? output, string tvDeviceName, IEnumerable<string> passthroughDevices)
    {
        if (!setting) return new(false, "the setting Control the TV's volume (ControlTvVolume) is off");
        if (!tvControl) return new(false, "TV control (TvControl) is off");
        if (!inCouch) return new(false, "not in couch mode");
        if (output is null) return new(false, "the sound device in use is not known");
        if (!PassthroughRules.IsTvSpeakers(output, tvDeviceName))
            return new(false, $"the sound goes to {output.Name}, not the TV ('{tvDeviceName}')");
        if (PassthroughDevices.For(passthroughDevices, output.Id).Any)
            return new(false, $"{output.Name} is set to pass sound to a receiver, which has its own volume");
        return new(true, $"the sound goes to the TV ({output.Name}) with no receiver");
    }
}
