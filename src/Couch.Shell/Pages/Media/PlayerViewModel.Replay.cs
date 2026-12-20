using System;
using System.Linq;
using Couch.Core.Design;
using Couch.Core.Logging;
using Couch.Media.Playback;
using Couch.Shell.Design.Controls;

namespace Couch.Shell.Pages.Media;

/// <summary>The words of "What did they say?", one place for the panel line, the overlay's note and the hints.</summary>
public static class ReplayWords
{
    public const string Label = "What did they say?";

    /// <summary>The panel line's value: what it does.</summary>
    public const string PanelValue = "Back 10 s with subtitles";

    /// <summary>The note under the bar while it runs.</summary>
    public const string Running = "Back 10 s, subtitles on";

    public const string NoSubtitles = "Back 10 s. This file has no subtitles";

    /// <summary>The player's own hints (paused): its buttons, as the hint bar draws them elsewhere.</summary>
    public static readonly System.Collections.Generic.IReadOnlyList<ButtonHint> PlayerHints =
    [
        new(HintButton.A, "Play"),
        new(HintButton.Y, Label),
        new(HintButton.B, "Back"),
    ];
}

// "What did they say?" on Y, and on the Subtitles tab: back
// 10 s with subtitles on in the preferred language, then the subtitles exactly as they were
// (Couch.Media SubtitleReplay). Shell toasts and the quick menu over the film live here too: both
// would be drawn in the shell's own window, which full-screen video covers.
public sealed partial class PlayerViewModel
{
    private readonly SubtitleReplay _replay;
    private DateTime _toastUntil;
    private bool _pausedForWindowAbove;

    /// <summary>The replay is running: the note under the bar says so.</summary>
    public bool ReplayActive => _replay.Active;

    /// <summary>The note under the bar while the replay runs (null otherwise).</summary>
    public string? ReplayNote { get; private set; }

    /// <summary>Y (and the Subtitles tab's first line): back 10 s with subtitles on for a moment.</summary>
    public void WhatDidTheySay()
    {
        if (_player is null || Phase != PlayerPhase.Playing) { Sound?.Invoke(UiSound.Bump); return; }
        if (IsScrubbing) CommitScrub();
        var audio = _player.AudioTracks.FirstOrDefault(t => t.IsSelected)?.Language;
        var subs = _player.SubtitleTracks;
        string before = subs.FirstOrDefault(t => t.IsSelected)?.Label ?? "off";
        var step = _replay.Press(Position, subs, Preferences.SubtitleLanguage, audio);
        Sound?.Invoke(UiSound.Select);
        if (step.ChangeSubtitles) _player.SelectSubtitle(step.TrackId);
        if (step.SeekTo is { } to)
        {
            _player.Seek(to);
            Position = to;
        }
        string shown = step.TrackId is { } id ? subs.FirstOrDefault(t => t.Id == id)?.Label ?? $"track {id}" : "none";
        _log.Line($"player page: what did they say? at {MediaText.Clock(_replay.PressedAt)}: back to {MediaText.Clock(Position)}, subtitles {before} -> {shown} ({step.Why}); " +
                  $"they go back at {MediaText.Clock(_replay.Until)}");
        ReplayNote = subs.Count == 0 ? ReplayWords.NoSubtitles : ReplayWords.Running;
        if (!_replay.Active) ReplayNote = null;
        ShowTransport(_options.SeekHold);
    }

    private void ReplayAt(TimeSpan position)
    {
        if (_replay.At(position) is { } step) EndReplay(step);
    }

    private void CancelReplay(string why)
    {
        if (!_replay.Active) return;
        _replay.Cancel();
        ReplayNote = null;
        _log.Line($"player page: what did they say? ended ({why}); subtitles left as they are");
    }

    private void EndReplay(SubtitleReplayStep step)
    {
        ReplayNote = null;
        if (step.ChangeSubtitles && _player is { } p)
        {
            p.SelectSubtitle(step.TrackId);
            _log.Line($"player page: what did they say? over ({step.Why}) at {MediaText.Clock(Position)}: subtitles back to {(step.TrackId is { } id ? $"track {id}" : "off")}");
        }
        else _log.Line($"player page: what did they say? over ({step.Why}) at {MediaText.Clock(Position)}");
        Raise();
    }

    // ---- shell toasts over the film ----

    /// <summary>A shell toast shown over the film (the shell's own toast is under the video), or null.</summary>
    public (string Text, ToastKind Kind)? Toast { get; private set; }

    /// <summary>A toast raised anywhere in the shell while the player is up: drawn in the player's overlay for ToastHold.</summary>
    public void ShowToast(string text, ToastKind kind = ToastKind.Info)
    {
        if (Phase is PlayerPhase.Closed) return;
        Toast = (text, kind);
        _toastUntil = _now() + DesignTokens.Motion.ToastHold;
        _log.Line($"player page: toast over the film: \"{text}\"");
        Raise();
    }

    // ---- a window above the film (the quick menu) ----

    /// <summary>
    /// True while another window (the quick menu) is open over the film with the
    /// PlayerPauseForQuickMenu setting on: the film is paused and the page shows its last picture
    /// instead of the video's window (PlayerPage), so that window is composed over the shell's.
    /// </summary>
    public bool CoveredByWindow { get; private set; }

    private string? _windowAboveWaits; // opened while the film loads, and why
    private string? _pauseWaits;       // PauseFor while the film loads, and why

    /// <summary>The film has started: what opened over it, or took the TV away, while it loaded pauses it now.</summary>
    private void PauseWhatWaits()
    {
        if (_pauseWaits is { } away) { _pauseWaits = null; PauseFor(away); }
        if (Overlay == OverlayMode.Panel && !_pausedForPanel)
        {
            PauseForPanel();
            // The film waits for them now: they stay until closed (Hold), not ten seconds from opening.
            if (_pausedForPanel) _hideAt = null;
        }
        if (_windowAboveWaits is { } why) WindowAbove(true, why);
    }

    /// <summary>The quick menu opened (true) or closed (false) over the film. Pauses it, and plays it again only if it was playing.</summary>
    public void WindowAbove(bool open, string why)
    {
        _windowAboveWaits = null;
        if (open == CoveredByWindow || _player is null) return;
        if (open)
        {
            // Still loading: the film is held under it once it starts (PauseWhatWaits).
            if (Phase == PlayerPhase.Starting) _windowAboveWaits = why;
            if (Phase != PlayerPhase.Playing) return;
            if (IsScrubbing) CommitScrub();
            _pausedForWindowAbove = HeldForRefresh ? !_stayPaused && !_pausedForPanel : !IsPaused;
            if (_pausedForWindowAbove) { _player.Pause(); IsPaused = true; }
            CoveredByWindow = true;
            _log.Line($"player page: {why}: the film {(_pausedForWindowAbove ? "paused" : "was already paused")} at {MediaText.Clock(Position)} and its last picture shown under it (setting PlayerPauseForQuickMenu)");
        }
        else
        {
            CoveredByWindow = false;
            // While the TV's rate is being matched, the match plays it.
            if (_pausedForWindowAbove && Phase == PlayerPhase.Playing && !HeldForRefresh) { PickUpAfterPause(); _player.Play(); IsPaused = false; }
            _log.Line($"player page: {why}: the video is back{(_pausedForWindowAbove ? " and plays on" : "")}");
            _pausedForWindowAbove = false;
        }
        Raise();
    }
}
