using System;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Displays;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Shell.Pages.Media;

/// <summary>The player's side of matching the TV's refresh rate to a film (P8). Faked in the view model's tests.</summary>
public interface IRefreshMatch
{
    /// <summary>Could the next film be matched (the setting on, couch mode, a TV that is not a desk screen)? Quick: no Windows call.</summary>
    bool Wanted();

    /// <summary>
    /// The film's frame rate is known and it is held paused: switch the TV if a rate fits, then
    /// wait for the TV to find the new signal. <paramref name="note"/> gets the player's quiet note
    /// while it waits. Never on the interface thread.
    /// </summary>
    Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note);

    /// <summary>Puts the TV's own rate back if a film changed it; does nothing otherwise. Safe on every way out.</summary>
    Task RestoreAsync(string why);

    /// <summary>A file is about to open (before <see cref="Wanted"/>): which film or show it is, for its own picture and sound.</summary>
    void Opening(PlayRequest request) { }
}

/// <summary>
/// <see cref="IRefreshMatch"/> over Core's RefreshRateSwitcher: one switch or restore at a time,
/// off the interface thread (a mode change takes a second or two), then the resync pause
/// (RefreshMatchPauseSeconds) outside the lock, so Back during the pause restores at once.
/// </summary>
public sealed class RefreshRateHook(RefreshRateSwitcher switcher, Func<int> pauseSeconds, ILogger log) : IRefreshMatch
{
    private readonly SemaphoreSlim _one = new(1, 1);

    public bool Wanted() => switcher.Wanted(out _);

    public async Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note)
    {
        RefreshSwitch result;
        await _one.WaitAsync().ConfigureAwait(false);
        try { result = await Task.Run(() => switcher.Match(fps, what)).ConfigureAwait(false); }
        finally { _one.Release(); }
        int wait = Math.Clamp(pauseSeconds(), 0, 10);
        if (result.Changed && result.Note is { } text)
        {
            note(text);
            if (wait > 0)
            {
                log.Line($"refresh rate: waiting {wait} s for the TV to find the new signal before {what} plays (RefreshMatchPauseSeconds)");
                await Task.Delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
            }
        }
        return result;
    }

    public async Task RestoreAsync(string why)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => switcher.Restore(why)).ConfigureAwait(false); }
        catch (Exception ex) { log.Warn($"refresh rate: putting the TV's rate back failed: {ex.GetType().Name}: {ex.Message}"); }
        finally { _one.Release(); }
    }
}
