namespace Couch.Core.Input;

/// <summary>One pulse of a rumble pattern: both motors at <see cref="Strength"/> (0..1) for <see cref="On"/>, then still for <see cref="Off"/>.</summary>
public sealed record RumblePulse(double Strength, TimeSpan On, TimeSpan Off);

/// <summary>
/// Find my controller: one pad, and only that pad, gives
/// three short, firm buzzes, so the person can tell which is Controller 2 or which one is low.
/// Asked for on purpose (Settings › Connected controllers, "Find"), so it buzzes whether or not the
/// ControllerRumble setting is on. Only an XInput pad can rumble here (Windows.Gaming.Input pads
/// have no rumble through Maru, WinRtGaming); the others get no Find button. Pure.
/// </summary>
public static class PadFind
{
    public const string ButtonText = "Find";

    /// <summary>Three buzzes, under a second in all: noticeable in a hand or on a cushion, never long.</summary>
    public static readonly IReadOnlyList<RumblePulse> Pattern =
    [
        new(0.8, TimeSpan.FromMilliseconds(160), TimeSpan.FromMilliseconds(120)),
        new(0.8, TimeSpan.FromMilliseconds(160), TimeSpan.FromMilliseconds(120)),
        new(0.8, TimeSpan.FromMilliseconds(160), TimeSpan.Zero),
    ];

    /// <summary>The pad can be found by rumble: an XInput pad with a known slot.</summary>
    public static bool CanFind(PadInfo pad) => pad.Source == PadSource.XInput && pad.XInputSlot is >= 0 and <= 3;

    /// <summary>How long the pattern lasts.</summary>
    public static TimeSpan Length(IEnumerable<RumblePulse> pattern) => pattern.Aggregate(TimeSpan.Zero, (t, p) => t + p.On + p.Off);
}

/// <summary>
/// Plays a Find pattern on one pad (PadFind; Platform.Windows gives it the motors). It starts
/// after <see cref="StartAfter"/>, so the press's own Select rumble (45 ms on every pad, when
/// ControllerRumble is on) is over and cannot clip the first buzz; and a pad already buzzing
/// ignores another press until its pattern is done, so two patterns never interleave. The motors
/// are always left off at the end. Pure apart from the motors and the clock it is given.
/// </summary>
public sealed class PadBuzzer(Action<int, double> setMotors, Func<TimeSpan, Task> delay)
{
    public static readonly TimeSpan StartAfter = TimeSpan.FromMilliseconds(60);

    private readonly int[] _busy = new int[4];

    /// <summary>Whether this slot is playing a pattern now.</summary>
    public bool Buzzing(int slot) => slot is >= 0 and <= 3 && Volatile.Read(ref _busy[slot]) == 1;

    /// <summary>The pattern on this slot; null when the slot is not 0 to 3 or is already buzzing (the press is ignored).</summary>
    public Task? Play(int slot, IReadOnlyList<RumblePulse> pattern)
    {
        if (slot is < 0 or > 3 || Interlocked.Exchange(ref _busy[slot], 1) == 1) return null;
        return Run();

        async Task Run()
        {
            try
            {
                await delay(StartAfter).ConfigureAwait(false);
                foreach (var pulse in pattern)
                {
                    setMotors(slot, Math.Clamp(pulse.Strength, 0, 1));
                    await delay(pulse.On).ConfigureAwait(false);
                    setMotors(slot, 0);
                    if (pulse.Off > TimeSpan.Zero) await delay(pulse.Off).ConfigureAwait(false);
                }
            }
            finally
            {
                setMotors(slot, 0); // never left running
                Volatile.Write(ref _busy[slot], 0);
            }
        }
    }
}
