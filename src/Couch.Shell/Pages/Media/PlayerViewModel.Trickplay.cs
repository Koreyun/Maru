using System;
using System.Linq;
using Couch.Core.Logging;
using Couch.Media.Trickplay;
using Couch.Shell.Pages.Media.Trickplay;

namespace Couch.Shell.Pages.Media;

// Scrub thumbnails: the thumbnail above the playhead while a
// held Left or Right scrubs, the chapter's name with its thumbnail after LT or RT, and whether the
// player is busy (the thumbnail maker waits while it is). The strip itself is made and decoded
// elsewhere (TrickplayService, TrickplayStrip); this part only says what to show.
public sealed partial class PlayerViewModel
{
    private TrickplayStrip? _strip;
    private DateTime _lastPress;
    private string? _chapterPreview;
    private DateTime _chapterPreviewUntil;

    /// <summary>A new file opened (the first, the next episode): the page finds its strip.</summary>
    public event Action<PlayRequest>? FileOpened;

    /// <summary>The open file's scrub thumbnails, or null while it has none (the page sets it, and again when the strip is made).</summary>
    public TrickplayStrip? Strip
    {
        get => _strip;
        set
        {
            if (ReferenceEquals(_strip, value)) return;
            if (_strip is not null) _strip.SheetLoaded -= OnSheetLoaded;
            _strip = value;
            if (value is not null)
            {
                value.SheetLoaded += OnSheetLoaded;
                // The sheet under where the film is now, ready before the first scrub.
                if (value.TileAt(Position) is { } t) value.Prefetch(t.Sheet);
                _log.Line($"player page: scrub thumbnails for this file: {value.Index.Count}, one every {value.Index.IntervalSeconds} s");
            }
            Raise();
        }
    }

    private void OnSheetLoaded()
    {
        if (PreviewVisible) Raise();
    }

    /// <summary>The scrub preview shows: a held scrub, or just after a chapter jump.</summary>
    public bool PreviewVisible => Phase == PlayerPhase.Playing && Overlay != OverlayMode.Panel && (IsScrubbing || _chapterPreview is not null);

    /// <summary>The thumbnail under the shown position while the preview shows, or null.</summary>
    public TrickplayTile? PreviewTile => PreviewVisible && _strip is { } s ? s.TileAt(ShownPosition) : null;

    /// <summary>After a chapter jump: the chapter's name (its own, else "Chapter N"); while scrubbing, the named chapter under the playhead.</summary>
    public string? PreviewChapter => !PreviewVisible ? null
        : _chapterPreview ?? (_player is { } p && p.NamedChapters.Any(c => c.Title is { Length: > 0 }) ? ChapterNameAt(ShownPosition) : null);

    /// <summary>The chapter a moment is in: its name, else "Chapter N" (counted from 1); null without chapters.</summary>
    public string? ChapterNameAt(TimeSpan position)
    {
        if (_player is not { } p) return null;
        var chapters = p.NamedChapters;
        if (chapters.Count < 2) return null;
        int i = -1;
        for (int k = 0; k < chapters.Count; k++) if (chapters[k].Start <= position + TimeSpan.FromMilliseconds(500)) i = k;
        if (i < 0) return null;
        return chapters[i].Title is { Length: > 0 } t ? t : $"Chapter {i + 1}";
    }

    private void ShowChapterPreview(TimeSpan at)
    {
        _chapterPreview = ChapterNameAt(at);
        _chapterPreviewUntil = _now() + _options.ChapterPreviewHold;
        if (_chapterPreview is not null && _strip is { } s && s.TileAt(at) is { } t) s.Prefetch(t.Sheet);
    }

    /// <summary>
    /// The player is doing something that must stay smooth, so the thumbnail maker waits: opening
    /// a file, a scrub, the panel or the subtitle search, the TV's rate being matched, or a press
    /// within <see cref="PlayerOptions.TrickplayCalmAfter"/>.
    /// </summary>
    public bool IsBusy =>
        Phase != PlayerPhase.Playing || IsScrubbing || Overlay == OverlayMode.Panel || SubtitleSearch is not null || RefreshNote is not null
        || _now() - _lastPress < _options.TrickplayCalmAfter;

    private void ResetForFile()
    {
        _chapterPreview = null;
        CancelReplay("a new file");
        Strip = null;
    }

    private void TickPreviewAndToast(DateTime now)
    {
        if (_chapterPreview is not null && now >= _chapterPreviewUntil)
        {
            _chapterPreview = null;
            Raise();
        }
        if (Toast is not null && now >= _toastUntil)
        {
            Toast = null;
            Raise();
        }
    }
}
