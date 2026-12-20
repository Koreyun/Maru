namespace Couch.Core.Power;

/// <summary>
/// "Turn off the TV" during couch mode (the power menu, or the screensaver's TV off) and the way
/// back with the controller: the TV was
/// sent to standby while the PC stays in couch mode, so the next controller press (in the shell)
/// or a controller switched on again (in the agent's watcher) wakes it and switches it to the PC,
/// through the TV driver's own wake (adb). One instance in the agent (CouchSession.TvSleep) and
/// one in the shell (ShellPower). Forgotten when couch mode starts or ends: both wake or send
/// the TV home themselves.
/// </summary>
public sealed class TvSleepState
{
    /// <summary>
    /// A press this soon after the TV was sent off does not wake it: the A that chose
    /// "Turn off", still held or bouncing, would turn it straight back on.
    /// </summary>
    public static readonly TimeSpan WakeGuard = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private DateTime _since;

    /// <summary>The TV was sent to standby by Maru during couch mode and nothing has woken it since.</summary>
    public bool Asleep { get; private set; }

    /// <summary>Why it was sent off (the log).</summary>
    public string Why { get; private set; } = "";

    public void Slept(DateTime nowUtc, string why)
    {
        lock (_gate) { Asleep = true; _since = nowUtc; Why = why; }
    }

    /// <summary>
    /// A press or a controller switched on: true once (it should wake the TV now), when it was
    /// asleep and the guard has passed; false otherwise (nothing to do).
    /// </summary>
    public bool TryWake(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (!Asleep) return false;
            if (nowUtc - _since < WakeGuard && nowUtc >= _since) return false;
            Asleep = false;
            return true;
        }
    }

    /// <summary>Couch mode started or ended, or the TV was woken another way: nothing left to wake.</summary>
    public void Forget()
    {
        lock (_gate) Asleep = false;
    }
}
