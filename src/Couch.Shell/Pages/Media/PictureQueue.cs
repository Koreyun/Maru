using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Couch.Shell.Pages.Media;

/// <summary>How soon a picture is needed; a later value goes first.</summary>
public enum PictureNeed
{
    /// <summary>For the disk only, while nothing else is asked for (CoverKeeper).</summary>
    Later,
    /// <summary>A screen or so away.</summary>
    Near,
    /// <summary>On screen now.</summary>
    Now,
}

/// <summary>A picture asked for: how soon it is needed, and whether anybody still waits for it.</summary>
public sealed class PictureTicket
{
    internal PictureNeed Need;
    internal long Asked;
    internal int Wanted = 1;
    /// <summary>Its download has begun: that is finished, and kept.</summary>
    internal bool Started;
    internal bool Dropped;
}

/// <summary>
/// A few places to work in, given to the picture needed soonest and, among those, asked for last.
/// In the order they were asked for, a run down a long list loaded every poster it had already
/// passed before the ones it stopped at: rows stayed bare for seconds. A ticket nobody wants any
/// more leaves the line without ever working. Thread-safe.
/// </summary>
public sealed class PictureQueue(int places)
{
    private static long _asked;
    private readonly object _gate = new();
    private readonly List<(PictureTicket Ticket, TaskCompletionSource<bool> Turn)> _waiting = [];
    private int _free = places;

    /// <summary>Waiting for a place (tests).</summary>
    public int Waiting { get { lock (_gate) return _waiting.Count; } }

    /// <summary>Marks a ticket as asked for just now.</summary>
    public static void Ask(PictureTicket ticket, PictureNeed need)
    {
        ticket.Need = need;
        ticket.Asked = System.Threading.Interlocked.Increment(ref _asked);
    }

    /// <summary>True: a place is held, to be given back with <see cref="Leave"/>. False: nobody wants the picture any more.</summary>
    public Task<bool> Enter(PictureTicket ticket)
    {
        lock (_gate)
        {
            if (ticket.Dropped) return Task.FromResult(false);
            if (_free > 0) { _free--; return Task.FromResult(true); }
            var turn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Add((ticket, turn));
            return turn.Task;
        }
    }

    public void Leave()
    {
        List<TaskCompletionSource<bool>>? gone = null;
        TaskCompletionSource<bool>? next = null;
        lock (_gate)
        {
            for (int i = _waiting.Count - 1; i >= 0; i--)
                if (_waiting[i].Ticket.Dropped) { (gone ??= []).Add(_waiting[i].Turn); _waiting.RemoveAt(i); }
            if (_waiting.Count == 0) _free++;
            else
            {
                int best = 0;
                for (int i = 1; i < _waiting.Count; i++)
                {
                    var (a, b) = (_waiting[i].Ticket, _waiting[best].Ticket);
                    if (a.Need > b.Need || a.Need == b.Need && a.Asked > b.Asked) best = i;
                }
                next = _waiting[best].Turn;
                _waiting.RemoveAt(best);
            }
        }
        foreach (var turn in gone ?? []) turn.TrySetResult(false);
        next?.TrySetResult(true);
    }
}
