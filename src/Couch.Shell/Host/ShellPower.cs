using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using Couch.Shell.Design.Controls;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Power;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The Power menu's shell side: the one sleep timer and the one
/// PowerMenuModel shared by the main menu and the quick menu. The agent does the work
/// (PowerRequest; it puts the desk back first). While the timer runs it is ticked once a second
/// (no timer runs otherwise): in its last minute a quiet note counts down in the toast (no sound),
/// and when it runs out the agent is asked for everything off.
/// </summary>
public sealed class ShellPower : IPowerHost
{
    private readonly NavigationFrame _frame;
    private readonly Func<IpcMessage, Task<bool>> _send;
    private readonly Func<bool> _tvControl;
    private readonly Func<DateTime> _now;
    private readonly ILogger _log;
    private readonly DispatcherTimer _tick;

    public ShellPower(NavigationFrame frame, Func<IpcMessage, Task<bool>> send, Func<bool> tvControl, ILogger log, Func<DateTime>? now = null)
    {
        _frame = frame;
        _send = send;
        _tvControl = tvControl;
        _now = now ?? (() => DateTime.UtcNow);
        _log = log;
        Timer = new SleepTimer(log);
        Model = new PowerMenuModel(this, log);
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Tick();
        Timer.Changed += () =>
        {
            // A timer set or turned off in Power while one waits for a game replaces the wait.
            if (!_inTick && HeldForGame) { HeldForGame = false; _log.Line("sleep timer: the wait for the game to end was replaced in Power"); }
            if (Dispatcher.UIThread.CheckAccess()) Follow();
            else Dispatcher.UIThread.Post(Follow);
        };
    }

    public SleepTimer Timer { get; }

    public PowerMenuModel Model { get; }

    public bool TvControl => _tvControl();

    public DateTime UtcNow => _now();

    /// <summary>Whether Shut down is left out now (a Kids profile in use); null: never.</summary>
    public Func<bool>? HideShutDown { get; set; }

    public bool ShutDownHidden => HideShutDown?.Invoke() == true;

    /// <summary>The film or episode on the player page in front (loading or playing), or null.</summary>
    public PlayingNow? Playing => _frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage { ViewModel: var vm }
        && vm.Phase is global::Couch.Shell.Pages.Media.PlayerPhase.Starting or global::Couch.Shell.Pages.Media.PlayerPhase.Playing
        ? new PlayingNow(vm.Current.Path, vm.Current.Subtitle is { Length: > 0 } s ? $"{vm.Current.Title}: {s}" : vm.Current.Title,
            vm.Duration is { } d && d > TimeSpan.Zero ? (d - vm.Position < TimeSpan.Zero ? TimeSpan.Zero : d - vm.Position) : null)
        {
            Film = vm.Current.FilmId is { } film ? $"{(vm.Current.IsRemote ? "server" : "film")}:{film}" : null,
            MoreParts = vm.Next?.FilmId is not null,
        }
        : null;

    /// <summary>The timer is ticking (tests and the log).</summary>
    public bool Ticking => _tick.IsEnabled;

    /// <summary>
    /// A game started from Maru is running (not a web app: falling asleep over a film site is what
    /// the timer is for). Never sleeps or shuts down under a game: its unsaved progress would go.
    /// </summary>
    public Func<bool> GameRunning { get; set; } = () => false;

    /// <summary>The time ran out during a game: everything off waits until the game has ended.</summary>
    public bool HeldForGame { get; private set; }

    /// <summary>While a game holds the timer it is put off this long at a time; after the game, at most this long (with the countdown note) to cancel.</summary>
    public const int AfterGameMinutes = 1;

    public async Task<bool> Request(PowerAction action, string why)
    {
        bool sent = await _send(new PowerRequest(PowerActions.Name(action), why));
        // Turn off the TV (Power or the screensaver): the controller's next press turns it on again.
        if (sent && action == PowerAction.TvOff && TvControl) TvSleep.Slept(UtcNow, why);
        return sent;
    }

    /// <summary>The TV this shell asked to turn off, and nothing has woken since.</summary>
    public TvSleepState TvSleep { get; } = new();

    /// <summary>
    /// A controller press or a key, before anything else sees it: when the TV was turned off from
    /// here, the agent is asked to wake it and show the PC (the TV driver's wake, adb), and the press
    /// is swallowed (nobody could see what it would have done). True when it was.
    /// </summary>
    public bool WakeTvOnPress(string what)
    {
        if (!TvSleep.TryWake(UtcNow)) return false;
        _log.Line($"power: before: the TV was turned off ({TvSleep.Why}); {what} -> asking the agent to turn it on and show the PC");
        _ = WakeAsync();
        return true;

        async Task WakeAsync()
        {
            bool sent;
            try { sent = await Request(PowerAction.TvOn, $"{what} after the TV was turned off"); }
            catch (Exception ex) { _log.Warn("power: the TV-on request failed: " + ex.Message); sent = false; }
            _log.Line(sent ? "power: after: the agent was asked to turn the TV on" : "power: after: nothing was sent (no agent); the TV stays off");
        }
    }

    /// <summary>Once a second while the timer runs (tests call it with their own clock).</summary>
    public void Tick()
    {
        _inTick = true;
        try { TickInside(); }
        finally { _inTick = false; }
    }

    private bool _inTick;
    private DateTime? _lastTick;

    /// <summary>The timer ticks once a second: this long without a tick means the PC slept (or its clock was put forward).</summary>
    public static readonly TimeSpan SleptGap = TimeSpan.FromMinutes(5);

    private bool FilmFailed => _frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage { ViewModel.Phase: global::Couch.Shell.Pages.Media.PlayerPhase.Failed };

    private void TickInside()
    {
        if (HeldForGame && !SafeGameRunning())
        {
            // The game is gone: the countdown that ran behind it is now on screen, and Power can cancel it.
            HeldForGame = false;
            _log.Line("sleep timer: the game ended; everything turns off at the end of the countdown unless the timer is cancelled in Power");
        }
        // It ran out while the PC slept: firing now would turn everything off as someone sits down.
        var now = UtcNow;
        if (_lastTick is { } last && now - last > SleptGap && Timer.Overdue(now))
        {
            Timer.Cancel("the PC was asleep when it ran out");
            _frame.ShowToast("Sleep timer off: the PC was asleep.");
            return;
        }
        _lastTick = now;
        if (FilmFailed && Timer.FilmFailed(now)) _frame.ShowToast($"Sleep timer: the film stopped. Everything turns off in {SleepTimer.AfterFailureMinutes} min.");
        var tick = Timer.Tick(now, Playing);
        if (tick.Note is { } note) _frame.ShowToast(note);
        if (tick.Cancelled is { } why) _frame.ShowToast($"Sleep timer off: {why}.");
        if (!tick.Fire) return;
        if (SafeGameRunning())
        {
            // Postponed a minute at a time while the game runs: the timer stays on (Power shows it
            // and can turn it off), and the last minute's note is seen once the game is gone.
            if (!HeldForGame) _log.Line("sleep timer: time is up, but a game is running; everything off waits until the game ends (nothing is slept or shut down under a game)");
            HeldForGame = true;
            Timer.StartMinutes(AfterGameMinutes, UtcNow);
            return;
        }
        _frame.ShowToast("Sleep timer: turning everything off");
        _ = FireAsync();
    }

    private async Task FireAsync()
    {
        bool sent = await Request(PowerAction.EverythingOff, "the sleep timer ran out");
        if (!sent)
        {
            _log.Warn("sleep timer: the agent is not running; nothing turned off");
            _frame.ShowToast(PowerMenuModel.AgentMissing, ToastKind.Error);
        }
    }

    private bool SafeGameRunning()
    {
        try { return GameRunning(); }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return true; } // unknown: treat as a game
    }

    private void Follow()
    {
        bool needed = Timer.Running;
        if (needed && !_tick.IsEnabled)
        {
            _lastTick = null;
            _tick.Start();
        }
        else if (!needed && _tick.IsEnabled) _tick.Stop();
    }
}
