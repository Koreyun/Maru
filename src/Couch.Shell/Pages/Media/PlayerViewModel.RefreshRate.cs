using System;
using System.Globalization;
using System.Threading.Tasks;
using Couch.Core.Displays;
using Couch.Core.Logging;
using Couch.Media.Playback;

namespace Couch.Shell.Pages.Media;

// Package P8: the TV's refresh rate matched to the film. When it may be (IRefreshMatch.Wanted),
// each file opens held paused on its first picture; once its frame rate is known the TV is
// switched, the player waits RefreshMatchPauseSeconds, then plays. Every way out puts the TV's
// own rate back (Leave, a failure, the player stopping, the page closing).
public sealed partial class PlayerViewModel
{
    private bool _holdForRefresh;
    private bool _matching; // the held file has loaded and the TV is being switched

    /// <summary>Held for the match: the player is paused, and <see cref="PlayAfterRefresh"/> starts it.</summary>
    private bool HeldForRefresh => _holdForRefresh || _matching;

    private bool _stayPaused; // paused by the person while the film was held
    private int _opens;

    /// <summary>
    /// A pause pressed while the film loads held for the match: the player is paused already, and
    /// its own toggle would start the film while the TV changes. It stays paused after the match.
    /// </summary>
    private bool HoldPaused()
    {
        if (!HeldForRefresh) { _stayPaused = false; return false; }
        _stayPaused = !_stayPaused;
        IsPaused = _stayPaused;
        Sound?.Invoke(Couch.Core.Design.UiSound.Select);
        _log.Line($"player page: {(_stayPaused ? "pause" : "play")} pressed before the TV's rate is matched; done after it");
        Overlay = OverlayMode.Transport;
        _hideAt = null;
        Raise();
        return true;
    }

    /// <summary>Matching the TV's refresh rate (P8). Null: never (capture, tests, no agent).</summary>
    public IRefreshMatch? RefreshMatch { get; set; }

    /// <summary>The quiet note while the TV changes rate ("Matching the TV to 23.976 Hz"), else null.</summary>
    public string? RefreshNote { get; private set; }

    /// <summary>Opens the file, held paused when the TV's rate is to be matched first.</summary>
    private bool _headersSent;

    /// <summary>The request headers a streamed file needs (MediaShell.RequestHeaders), or null.</summary>
    public Func<string, System.Collections.Generic.IReadOnlyList<string>>? RequestHeaders { get; set; }

    private void OpenFile(IPlayer player, PlayRequest request)
    {
        _opens++;
        RefreshNote = null;
        _holdForRefresh = _matching = _stayPaused = false;
        try
        {
            RefreshMatch?.Opening(request);
            _holdForRefresh = RefreshMatch?.Wanted() == true;
        }
        catch (Exception ex) { _log.Warn($"player page: the refresh rate check failed ({ex.Message}); playing as usual"); }
        // A streamed file's headers (its server's token), set before each file; cleared again after one.
        var headers = request.IsRemote ? RequestHeaders?.Invoke(request.Path) ?? [] : [];
        if (headers.Count > 0 || _headersSent)
        {
            player.SetRequestHeaders(headers);
            _headersSent = headers.Count > 0;
        }
        // A streamed file opens from where Streams says (the server's own file, or its converted copy).
        string address = request.Path;
        _streamConverted = false;
        if (request.IsRemote && !request.IsExtra && Streams is { } streams)
        {
            try
            {
                address = streams.Address(request, request.StartAt);
                _streaming = true;
                _streamConverted = !string.Equals(address, request.Path, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) { _log.Warn($"player page: no stream address ({ex.Message}); opening the file itself"); }
        }
        _openedAddress = address;
        if (_holdForRefresh) player.Open(address, request.StartAt, paused: true);
        else player.Open(address, request.StartAt);
    }

    /// <summary>The held file has loaded: match the TV to its frame rate, then play (on the interface thread when done).</summary>
    private void MatchRefreshRate()
    {
        if (!_holdForRefresh || _player is not { } p || RefreshMatch is not { } hook) return;
        _holdForRefresh = false;
        _matching = true;
        int open = _opens;
        double? fps = p.FrameRate;
        string what = Current.Subtitle is { } sub ? $"{Current.Title}, {sub}" : Current.Title;
        _log.Line($"player page: {what} held paused at its first picture ({(fps is { } f ? f.ToString("0.###", CultureInfo.InvariantCulture) + " fps" : "frame rate unknown")}) while the TV's rate is matched");
        Task<RefreshSwitch> switching;
        try
        {
            switching = hook.SwitchAsync(fps, what, note => _post(() =>
            {
                if (open != _opens || Phase is PlayerPhase.Closed or PlayerPhase.Failed) return;
                RefreshNote = note;
                // Options opened while the film loaded stay open.
                if (Overlay != OverlayMode.Panel)
                {
                    Overlay = OverlayMode.Transport;
                    _hideAt = null;
                }
                Raise();
            }));
        }
        catch (Exception ex) { switching = Task.FromException<RefreshSwitch>(ex); }
        switching.ContinueWith(t => _post(() => PlayAfterRefresh(t, open)), TaskContinuationOptions.ExecuteSynchronously);
    }

    private void PlayAfterRefresh(Task<RefreshSwitch> done, int open)
    {
        if (done.IsFaulted) _log.Warn($"player page: matching the TV's rate failed ({done.Exception?.GetBaseException().Message}); playing at the TV's rate");
        if (open != _opens || Phase is PlayerPhase.Closed or PlayerPhase.Failed || _player is not { } p) return;
        RefreshNote = null;
        _matching = false;
        if (_stayPaused)
        {
            IsPaused = true;
            _log.Line("player page: the refresh rate is matched; paused, as was pressed");
            Raise();
            return;
        }
        if (_pausedForWindowAbove || _pausedForPanel)
        {
            // The quick menu or the options opened meanwhile: closing them plays the film.
            IsPaused = true;
            _log.Line($"player page: the refresh rate is matched; paused until {(_pausedForWindowAbove ? "the menu over it" : "its options")} close");
            Raise();
            return;
        }
        _log.Line("player page: playing after the refresh rate match");
        p.Play();
        Hold(_options.OverlayHold);
        Raise();
    }

    /// <summary>Puts the TV's own rate back if a film changed it (no-op otherwise), off the interface thread.</summary>
    private void RestoreRefreshRate(string why)
    {
        _holdForRefresh = _matching = false;
        RefreshNote = null;
        if (RefreshMatch is not { } hook) return;
        try { _ = hook.RestoreAsync(why); }
        catch (Exception ex) { _log.Warn($"player page: putting the TV's rate back failed ({ex.Message})"); }
    }
}
