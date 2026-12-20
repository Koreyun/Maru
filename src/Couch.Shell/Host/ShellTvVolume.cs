using System;
using System.Threading.Tasks;
using Couch.Core.Audio;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The shell's side of the TV's volume: whether the volume
/// buttons go to the TV (TvVolumeRule: ControlTvVolume on, couch mode, sound straight to the TV),
/// and each press as a TvVolumeRequest to the agent, which throttles them and presses the TV's
/// keys, or only logs them in a dry run. A toast says what was pressed (over a film, the
/// player's overlay shows it). The decision is read at most once a second: a held button repeats
/// up to 18 times a second and the sound device does not change that fast.
/// </summary>
public sealed class ShellTvVolume(
    Func<CouchSettings> settings,
    Func<bool> inCouch,
    Func<SoundOutput?> output,
    Func<IpcMessage, Task<bool>> send,
    Action<string> toast,
    ILogger log,
    Func<DateTime>? now = null)
{
    public static readonly TimeSpan DecisionLife = TimeSpan.FromSeconds(1);

    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private TvVolumeRule.Decision? _decision;
    private DateTime _decidedAt;
    private string? _lastWhy;

    /// <summary>Whether volume presses go to the TV now (logged when the answer changes).</summary>
    public TvVolumeRule.Decision Decide()
    {
        var t = _now();
        if (_decision is { } d && t - _decidedAt < DecisionLife) return d;
        CouchSettings s;
        try { s = settings(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warn($"tv volume: settings could not be read ({ex.Message}); the volume stays Windows'");
            s = new CouchSettings();
        }
        var decision = TvVolumeRule.Decide(s.ControlTvVolume, s.TvControl, inCouch(), s.ControlTvVolume ? output() : null, s.CouchAudioDevice, s.AudioPassthroughDevices);
        if (decision.Why != _lastWhy) log.Line($"tv volume: {(decision.ToTv ? "to the TV" : "not to the TV")}: {decision.Why}");
        _lastWhy = decision.Why;
        _decision = decision;
        _decidedAt = t;
        return decision;
    }

    public bool ToTv => Decide().ToTv;

    /// <summary>A press for the TV: sent to the agent and toasted. False when the TV's volume does not apply or the agent is not there.</summary>
    public async Task<bool> Press(TvVolumeKey key, string why)
    {
        if (!ToTv) return false;
        bool sent = await send(new TvVolumeRequest(TvVolumeKeys.Name(key), why));
        if (!sent)
        {
            log.Warn($"tv volume: {TvVolumeKeys.Name(key)} ({why}) not sent: the agent is not running");
            return false;
        }
        toast(TvVolumeKeys.Toast(key));
        return true;
    }

    /// <summary>LB (-1) or RB (+1) in the player: down or up. True when it went to the TV.</summary>
    public bool Step(int direction, string why)
    {
        if (!ToTv) return false;
        _ = Press(direction > 0 ? TvVolumeKey.Up : TvVolumeKey.Down, why);
        return true;
    }
}
