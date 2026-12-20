using System;
using System.Collections.Generic;
using System.Threading;
using Couch.Core.Input;

namespace Couch.Shell.Input;

/// <summary>
/// Reads the controller on a thread of its own, every <see cref="Every"/>, while Maru is in front
/// (setting FastControllerReading). The interface thread's own timer only comes round with Windows'
/// clock, so a press waited up to two frames before anything moved; here a press is seen within a
/// few milliseconds and <c>wake</c> is called at once.
/// Each change is kept in order until <see cref="Take"/>, so a quick tap made while the interface
/// is busy (a page opening) is never lost. A change is what moves the shell: a button, a trigger or
/// the stick's direction, by GamepadNavigator's own thresholds. The stick's exact place is in the
/// newest reading, which Take always ends with.
/// </summary>
public sealed class PadReader : IDisposable
{
    /// <summary>Time between readings; a pad over Bluetooth or USB reports about this often.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(4);

    /// <summary>
    /// While the pad is in use (a button down, the stick pushed) and for this long after, the
    /// interface is woken every other reading, so a held direction repeats evenly and the tile's
    /// lean follows the stick on every frame. At rest it is not woken at all.
    /// </summary>
    public static readonly TimeSpan LiveFor = TimeSpan.FromMilliseconds(500);

    /// <summary>The most changes kept for a busy interface thread; past this the oldest go.</summary>
    public const int MostKept = 32;

    private readonly IGamepad _pad;
    private readonly Action _wake;
    private readonly Action<Exception> _failed;
    private readonly object _gate = new();
    private readonly Queue<GamepadState> _changes = new();
    private readonly ManualResetEventSlim _front = new(false);
    private GamepadState? _latest;
    private Moves _moves;
    private long _liveUntil;
    private bool _skip;
    private volatile bool _stop;

    private readonly record struct Moves(bool Connected, GamepadButtons Buttons, NavAction? Stick, NavAction? RightStick, bool LeftTrigger, bool RightTrigger);

    public PadReader(IGamepad pad, Action wake, Action<Exception> failed)
    {
        _pad = pad;
        _wake = wake;
        _failed = failed;
    }

    /// <summary>Starts the thread; <paramref name="wait"/> sleeps for the time given (Windows' precise timer in the shell).</summary>
    public void Start(Action<TimeSpan> wait) =>
        new Thread(() => Loop(wait)) { IsBackground = true, Name = "controller reader", Priority = ThreadPriority.AboveNormal }.Start();

    /// <summary>Whether Maru is in front. Away from it nothing is read, and what was read is forgotten.</summary>
    public bool InFront
    {
        get => _front.IsSet;
        set
        {
            if (value == _front.IsSet) return;
            if (value) { _front.Set(); return; }
            _front.Reset();
            lock (_gate) { _changes.Clear(); _latest = null; }
        }
    }

    /// <summary>The changes since the last call, oldest first, then the newest reading; empty before the first one.</summary>
    public IReadOnlyList<GamepadState> Take()
    {
        lock (_gate)
        {
            if (_latest is not { } latest) return [];
            var taken = new List<GamepadState>(_changes);
            _changes.Clear();
            if (taken.Count == 0 || taken[^1] != latest) taken.Add(latest);
            return taken;
        }
    }

    /// <summary>One reading (the thread's step; tests call it themselves).</summary>
    public void ReadOnce(long nowMs)
    {
        var state = _pad.Read();
        bool changed;
        if (InUse(state)) _liveUntil = nowMs + (long)LiveFor.TotalMilliseconds;
        _skip = !_skip;
        lock (_gate)
        {
            if (!_front.IsSet) return; // left the front while this was being read
            var moves = new Moves(state.Connected, state.Buttons,
                GamepadNavigator.StickDirection(state.LeftX, state.LeftY, _moves.Stick),
                GamepadNavigator.ScrollDirection(state.RightY, _moves.RightStick),
                GamepadNavigator.Trigger(state.LeftTrigger, _moves.LeftTrigger),
                GamepadNavigator.Trigger(state.RightTrigger, _moves.RightTrigger));
            changed = _latest is null || moves != _moves;
            _moves = moves;
            _latest = state;
            if (changed)
            {
                _changes.Enqueue(state);
                if (_changes.Count > MostKept) _changes.Dequeue();
            }
        }
        if (changed || (nowMs < _liveUntil && !_skip)) _wake();
    }

    private static bool InUse(GamepadState s) =>
        s.Connected && (s.Buttons != GamepadButtons.None || s.LeftTrigger > 0 || s.RightTrigger > 0
            || StickTilt.Target(s.LeftX, s.LeftY) != Tilt.None || Math.Abs((int)s.RightY) >= GamepadNavigator.StickReleaseThreshold);

    private void Loop(Action<TimeSpan> wait)
    {
        while (!_stop)
        {
            try
            {
                _front.Wait();
                if (_stop) return;
                ReadOnce(Environment.TickCount64);
                wait(Every);
            }
            catch (Exception ex)
            {
                _failed(ex);
                return;
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _front.Set(); // the thread wakes, sees the stop and ends
    }
}
