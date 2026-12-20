using System;
using System.Collections.Generic;
using Couch.Core.Logging;
using Couch.Media.Data;

namespace Couch.Shell.Pages.Media;

// Cast on the pause screen: a pause that lasts CastAfter shows
// who is in the film or show, and where else in this library they are. Read once per file, from
// the library's own details (media.db, no call goes out), on the interface thread: the library's one
// connection belongs to it (a worker reading beside it broke both reads). Playing again takes it
// away at once. Never in the way: not while the panel, a search or a problem shows.
public sealed partial class PlayerViewModel
{
    /// <summary>How long a pause lasts before the cast shows (a quick pause stays the plain pause screen).</summary>
    public static readonly TimeSpan CastAfter = TimeSpan.FromSeconds(4);

    private DateTime? _pausedSince;
    private IReadOnlyList<CastLink>? _cast;
    private bool _castAsked, _castShown;
    private long? _castFor;

    /// <summary>Who is in it, shown while the pause has lasted <see cref="CastAfter"/>; empty otherwise.</summary>
    public IReadOnlyList<CastLink> PausedCast =>
        _castShown && IsPaused && Phase == PlayerPhase.Playing && Overlay == OverlayMode.Transport && SubtitleSearch is null && _cast is { } c ? c : [];

    private void TickCast(DateTime now)
    {
        if (!IsPaused)
        {
            _pausedSince = null;
            if (_castShown) { _castShown = false; Raise(); }
            return;
        }
        _pausedSince ??= now;
        if (_castFor != Current.FileId) { _castFor = Current.FileId; _cast = null; _castAsked = false; } // another file: its own cast
        if (_castShown || now - _pausedSince < CastAfter) return;
        if (_cast is null)
        {
            if (_castAsked) return;
            _castAsked = true;
            var (kind, id) = Current.FilmId is { } f ? ("film", f) : Current.ShowId is { } s ? ("show", s) : ("", 0L);
            if (kind.Length == 0) { _cast = []; return; }
            try { _cast = _library.Cast(kind, id); }
            catch (Exception ex) { _log.Line($"player page: cast unreadable ({ex.Message}); the pause screen stays plain"); _cast = []; }
        }
        if (_cast.Count == 0) return;
        _castShown = true;
        Raise();
    }
}
