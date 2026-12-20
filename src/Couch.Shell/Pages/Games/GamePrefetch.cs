using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Library.Games;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Getting ready on intent: a game's tile that keeps focus for
/// <see cref="RestFor"/> has its page's online parts (Steam's news and the achievements' rarity)
/// read ahead into their disk caches, so the page shows them at once when it opens. Strictly
/// small: one at a time, at most <see cref="PerMinute"/> a minute, cancelled the moment focus
/// moves on or the tile goes, never while a game runs, never in screenshots. What is fresh on disk
/// is not asked again (the caches' own age rules), so resting on the same tile twice costs nothing.
/// </summary>
public static class GamePrefetch
{
    public static readonly TimeSpan RestFor = TimeSpan.FromMilliseconds(600);
    public const int PerMinute = 6;

    private static IDisposable? _timer;
    private static (Game Game, GamesContext Ctx, TimeSpan At)? _resting;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>The clock focus rests by (tests set it, then call <see cref="Flush"/>).</summary>
    public static Func<TimeSpan> Now { get; set; } = () => Clock.Elapsed;
    private static CancellationTokenSource? _running;
    private static readonly Queue<DateTime> _started = new();

    /// <summary>Prefetches done (for tests and the log).</summary>
    public static int Started { get; private set; }

    /// <summary>Tests: what a prefetch does instead of asking Steam (null: the real reads).</summary>
    public static Func<Game, CancellationToken, Task>? ReadAhead { get; set; }

    /// <summary>The tile's focus resting starts the wait; focus leaving it, or the tile going, cancels.</summary>
    public static void Attach(Control tile, Game game, GamesContext ctx)
    {
        if (ctx.Capture) return;
        tile.GotFocus += (_, _) => Rest(game, ctx);
        tile.LostFocus += (_, _) => Cancel();
        tile.DetachedFromVisualTree += (_, _) => Cancel();
    }

    private static void Rest(Game game, GamesContext ctx)
    {
        Cancel();
        _resting = (game, ctx, Now());
        _timer = DispatcherTimer.RunOnce(Flush, RestFor, DispatcherPriority.Background);
    }

    /// <summary>The timer's turn (tests call it with their own clock): starts the prefetch once focus has rested long enough.</summary>
    public static void Flush()
    {
        if (_resting is not { } r || Now() - r.At < RestFor) return;
        _resting = null;
        Start(r.Game, r.Ctx);
    }

    /// <summary>Focus moved on (or the page went): the wait, and a prefetch under way, stop.</summary>
    public static void Cancel()
    {
        _timer?.Dispose();
        _timer = null;
        _resting = null;
        _running?.Cancel();
        _running = null;
    }

    private static void Start(Game game, GamesContext ctx)
    {
        _timer?.Dispose();
        _timer = null;
        if (ctx.Play is { IsPlaying: true }) return; // a game runs: nothing in its way
        var test = ReadAhead;
        var host = Couch.Shell.Host.ShellHost.Current;
        if (test is null)
        {
            if (host is null) return;
            bool on = global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load().UseSteamStoreMetadata;
            if (!GameNews.Applies(game, on)) return;
        }
        var now = DateTime.UtcNow;
        while (_started.Count > 0 && now - _started.Peek() > TimeSpan.FromMinutes(1)) _started.Dequeue();
        if (_started.Count >= PerMinute) return;
        _started.Enqueue(now);
        Started++;
        var cts = _running = new CancellationTokenSource();
        var ct = cts.Token;
        var log = host?.Log ?? Serilog.Core.Logger.None;
        _ = Task.Run(async () =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                if (test is not null) { await test(game, ct).ConfigureAwait(false); return; }
                await GameNews.LatestAsync(game, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested) await GameNews.RarityAsync(game.StoreId, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested) log.Line($"prefetch: {game.Name}'s page read ahead in {watch.ElapsedMilliseconds} ms (focus rested {RestFor.TotalMilliseconds:0} ms)");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.Line($"prefetch: {game.Name}: {ex.GetType().Name}; the page asks again when it opens"); }
        }, ct);
    }
}
