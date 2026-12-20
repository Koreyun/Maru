using System.Globalization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Power;

/// <summary>A film or episode the player has open, as the sleep timer sees it.</summary>
/// <param name="Path">The file (what tells one film from the next).</param>
/// <param name="Title">Its name, for the menu.</param>
/// <param name="Left">Time until its end, when its length is known.</param>
public sealed record PlayingNow(string Path, string Title, TimeSpan? Left)
{
    /// <summary>The film, the same for each part of one in several files; null for anything else.</summary>
    public string? Film { get; init; }

    /// <summary>Another part of the same film plays after this file: its end is not the film's.</summary>
    public bool MoreParts { get; init; }
}

/// <summary>What one tick of the sleep timer says.</summary>
/// <param name="Fire">Time is up: everything off now (the timer is off again).</param>
/// <param name="Note">The quiet countdown note for the last minute, or null.</param>
/// <param name="Cancelled">The timer ended itself without firing (the film was stopped early): why, for a note.</param>
public sealed record SleepTimerTick(bool Fire, string? Note, string? Cancelled = null)
{
    public static readonly SleepTimerTick Nothing = new(false, null);
}

/// <summary>
/// The sleep timer: everything off after 30, 60, 90 or 120
/// minutes, or at the end of the film or episode playing (or, chosen before one plays, the next
/// one that plays). Cancellable at any time. In its last minute it gives a quiet countdown note.
///
/// "The end" is the file playing to its end: the player moving to another file (with no more than
/// <see cref="CreditsAtMost"/> left), or closing within <see cref="EndSlack"/> of the end (the credits). Stopped earlier, the person is clearly awake,
/// so the timer cancels itself and says so. Pure rules: the shell ticks it once a second with the
/// time and what is playing, and sends the agent PowerAction.EverythingOff when it fires.
/// </summary>
public sealed class SleepTimer(ILogger log)
{
    /// <summary>The choices in minutes.</summary>
    public static readonly IReadOnlyList<int> MinuteChoices = [30, 60, 90, 120];

    /// <summary>The countdown note shows for this long before everything turns off.</summary>
    public static readonly TimeSpan NoteFor = TimeSpan.FromMinutes(1);

    /// <summary>A film closed with this little left has reached its end (the credits).</summary>
    public static readonly TimeSpan EndSlack = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Moving on to another file with more than this left is the person choosing something else
    /// (no credits are this long), not the end: the timer follows the new one.
    /// </summary>
    public static readonly TimeSpan CreditsAtMost = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private DateTime? _endsAt;
    private int _minutes;
    private bool _atEnd;
    private string? _path;
    private string? _title;
    private TimeSpan? _lastLeft;
    private string? _film;
    private bool _moreParts;
    private bool _afterFailure;

    /// <summary>A film that broke off by itself (a server or share gone): everything off this much later, unless it plays on.</summary>
    public const int AfterFailureMinutes = 10;

    /// <summary>Raised after it starts, stops or fires (on the caller's thread).</summary>
    public event Action? Changed;

    public bool Running { get { lock (_gate) return _endsAt is not null || _atEnd; } }

    /// <summary>Set for the end of a film or episode (rather than a number of minutes).</summary>
    public bool AtEndOfPlaying { get { lock (_gate) return _atEnd; } }

    /// <summary>The minutes chosen, while a minutes timer runs (0 otherwise).</summary>
    public int Minutes { get { lock (_gate) return _endsAt is null ? 0 : _minutes; } }

    /// <summary>The film it waits for, once one is playing.</summary>
    public string? PlayingTitle { get { lock (_gate) return _title; } }

    public void StartMinutes(int minutes, DateTime nowUtc)
    {
        if (minutes <= 0) throw new ArgumentOutOfRangeException(nameof(minutes));
        lock (_gate)
        {
            Clear();
            _endsAt = nowUtc.AddMinutes(minutes);
            _minutes = minutes;
        }
        log.Line($"sleep timer: set: everything off in {minutes} min, at {_endsAt:HH:mm:ss} UTC");
        Changed?.Invoke();
    }

    /// <summary>At the end of what is playing, or of the next film or episode that plays when nothing is.</summary>
    public void StartAtEnd(PlayingNow? playing)
    {
        lock (_gate)
        {
            Clear();
            _atEnd = true;
            Latch(playing);
        }
        log.Line(playing is null
            ? "sleep timer: set: everything off at the end of the next film or episode that plays"
            : $"sleep timer: set: everything off at the end of {playing.Title} ({Left(playing.Left)} left)");
        Changed?.Invoke();
    }

    /// <summary>
    /// The film it follows stopped with an error while it played (nobody closed it, so nobody may
    /// be awake): everything off in <see cref="AfterFailureMinutes"/> minutes, with the usual
    /// countdown, instead of staying on all night. A film that plays before then is followed again.
    /// True when that was started now.
    /// </summary>
    public bool FilmFailed(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (!_atEnd || _path is null || _lastLeft is null) return false;
            log.Line($"sleep timer: {_title ?? "the film"} stopped with an error with {Left(_lastLeft)} to go; everything off in {AfterFailureMinutes} min unless something plays");
            Clear();
            _afterFailure = true;
            _endsAt = nowUtc.AddMinutes(AfterFailureMinutes);
            _minutes = AfterFailureMinutes;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>A minutes timer whose time has passed.</summary>
    public bool Overdue(DateTime nowUtc) { lock (_gate) return _endsAt <= nowUtc; }

    public void Cancel(string why)
    {
        bool was;
        lock (_gate)
        {
            was = _endsAt is not null || _atEnd;
            Clear();
        }
        if (!was) return;
        log.Line($"sleep timer: cancelled ({why})");
        Changed?.Invoke();
    }

    /// <summary>Once a second while it runs.</summary>
    public SleepTimerTick Tick(DateTime nowUtc, PlayingNow? playing)
    {
        SleepTimerTick tick;
        lock (_gate)
        {
            if (_afterFailure && playing?.Left is not null)
            {
                Clear();
                _atEnd = true;
                Latch(playing);
            }
            if (_endsAt is { } at)
            {
                var left = at - nowUtc;
                if (left <= TimeSpan.Zero) { Clear(); tick = new(true, null); }
                else tick = new(false, left <= NoteFor ? Note(left) : null);
            }
            else if (_atEnd) tick = TickAtEnd(playing);
            else return SleepTimerTick.Nothing;
        }
        if (tick.Fire) log.Line("sleep timer: time is up; everything off");
        if (tick.Cancelled is { } c) log.Line("sleep timer: cancelled (" + c + ")");
        if (tick.Fire || tick.Cancelled is not null) Changed?.Invoke();
        return tick;
    }

    private SleepTimerTick TickAtEnd(PlayingNow? playing)
    {
        if (_path is null)
        {
            // Waiting for the next film or episode to start.
            Latch(playing);
            return SleepTimerTick.Nothing;
        }
        if (playing is not null && string.Equals(playing.Path, _path, StringComparison.OrdinalIgnoreCase))
        {
            if (playing.Left is { } l) _lastLeft = l;
            _moreParts = playing.MoreParts;
            return new(false, !_moreParts && playing.Left is { } left && left <= NoteFor ? Note(left) : null);
        }
        // A film in several files went on to its next part: not its end.
        if (playing?.Film is { } film && film == _film)
        {
            Latch(playing);
            return SleepTimerTick.Nothing;
        }
        // Its length was never known: it never got going (it failed to open, or B while it loaded).
        // That is neither its end nor a choice to stop; wait for the next film, as before one started.
        if (_lastLeft is null)
        {
            log.Line($"sleep timer: {_title ?? "the film"} closed before it started playing; waiting for the next film");
            _path = null;
            _title = null;
            Latch(playing);
            return SleepTimerTick.Nothing;
        }
        if (playing is not null && _lastLeft > CreditsAtMost)
        {
            log.Line($"sleep timer: {_title ?? "the film"} was left for another with {Left(_lastLeft)} to go; not its end");
            Latch(playing);
            return SleepTimerTick.Nothing;
        }
        // The film is no longer playing: at its end (or on to the next file), or stopped early.
        bool ended = playing is not null || (_lastLeft <= EndSlack && !_moreParts);
        string title = _title ?? "the film";
        Clear();
        return ended
            ? new(true, null)
            : new(false, null, $"{title} was stopped before its end");
    }

    /// <summary>What the menu shows beside "Sleep timer".</summary>
    public string Describe(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_endsAt is { } at)
            {
                var left = at - nowUtc;
                return left <= TimeSpan.FromMinutes(1) ? "Under a minute" : $"{(int)Math.Ceiling(left.TotalMinutes)} min left";
            }
            if (_atEnd) return _title is null ? "After the next film" : "At the end of the film";
            return "Off";
        }
    }

    /// <summary>The quiet note in the last minute: "Everything turns off in 42 s."</summary>
    public static string Note(TimeSpan left)
    {
        int s = Math.Max(1, (int)Math.Ceiling(left.TotalSeconds));
        return $"Sleep timer: everything turns off in {s.ToString(CultureInfo.InvariantCulture)} s. Cancel it in Power.";
    }

    private void Latch(PlayingNow? playing)
    {
        if (playing is null) return;
        _path = playing.Path;
        _title = playing.Title;
        _lastLeft = playing.Left;
        _film = playing.Film;
        _moreParts = playing.MoreParts;
        log.Line($"sleep timer: following {playing.Title}; everything off when it ends");
    }

    private void Clear()
    {
        // Left set, the next film took over a timer set for a number of minutes, and one followed
        // again after a failure was latched anew on every tick, so it never ended the evening.
        _afterFailure = false;
        _endsAt = null;
        _minutes = 0;
        _atEnd = false;
        _path = null;
        _title = null;
        _lastLeft = null;
    }

    private static string Left(TimeSpan? left) => left is { } l ? $"{(int)Math.Ceiling(l.TotalMinutes)} min" : "length unknown";
}
