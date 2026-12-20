using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Couch.Core.Design;
using Couch.Core.Logging;
using Couch.Media.Playback;
using Couch.Media.Subtitles;
using Couch.Shell.Input;

namespace Couch.Shell.Pages.Media;

// Package P6 (subtitles from OpenSubtitles): the Subtitles tab's "Find subtitles…" line, the
// results list over the film, subtitles kept in Maru's own folder added when the file opens,
// and the optional automatic fetch. Kept in its own part so the player's file only gains the
// hooks: a line in BuildItems and HandleItems, one in Handle, two in ApplyTracks.
public sealed partial class PlayerViewModel
{
    private bool _keptSubtitlesAdded;
    private bool _autoFetchDecided;

    /// <summary>The subtitle search for this player (the shell's; a fake in tests). Null: no "Find subtitles…" line.</summary>
    public SubtitleFinder? SubtitleFinder { get; set; }

    /// <summary>The subtitle settings, read when a search starts or a file opens.</summary>
    public Func<SubtitlePreferences> SubtitlePreferences { get; set; } = () => Couch.Media.Subtitles.SubtitlePreferences.Default;

    /// <summary>What a file is (title, TMDB id) for the search; set by the page (from the library).</summary>
    public Func<PlayRequest, SubtitleTarget?> SubtitleTargetFor { get; set; } =
        r => r.IsExtra || r.IsRemote ? null : new SubtitleTarget(r.FileId, r.Path, r.Title)
        {
            Year = r.Info.Year,
            Season = r.ShowId is null ? null : r.Season,
            Episode = r.ShowId is null ? null : r.Episode,
        };

    /// <summary>Moves the search's answers to the interface thread (the player's own post when null; captures post to the dispatcher).</summary>
    public Action<Action>? SubtitlePost { get; set; }

    private Action<Action> PostSubtitles => SubtitlePost ?? _post;

    /// <summary>The results list while it is open over the film, else null.</summary>
    public SubtitleSearchViewModel? SubtitleSearch { get; private set; }

    /// <summary>The last background fetch (tests wait for it).</summary>
    public Task AutoFetchTask { get; private set; } = Task.CompletedTask;

    /// <summary>The Subtitles tab's line that opens the search (a library file only).</summary>
    private PanelItem? FindSubtitlesItem(bool startsGroup) =>
        SubtitleFinder is null || Current.IsExtra || Current.IsRemote ? null : new(PanelItemKind.FindSubtitles, SubtitleWords.RowLabel, false) { StartsGroup = startsGroup };

    /// <summary>A on "Find subtitles…": the list opens over the film (the panel waits under it) and starts looking.</summary>
    private void OpenSubtitleSearch()
    {
        if (SubtitleFinder is null || SubtitleTargetFor(Current) is not { } target) { Sound?.Invoke(UiSound.Bump); return; }
        Sound?.Invoke(UiSound.Select);
        var search = new SubtitleSearchViewModel(SubtitleFinder, target, SubtitlePreferences(), _now, PostSubtitles, _log)
        {
            For = SubtitleServices.ForLine(Current),
        };
        search.Sound += s => Sound?.Invoke(s);
        search.Changed += Raise;
        search.Closed += () => CloseSubtitleSearch(search);
        search.Saved += (saved, result) => UseFoundSubtitle(search, saved, result);
        SubtitleSearch = search;
        // The list stays until B or a choice: nothing hides it while it works.
        _hideAt = null;
        _log.Line($"player page: find subtitles for {Current.Path}");
        Raise();
        _ = search.StartAsync();
    }

    private bool HandleSubtitleSearch(NavAction action)
    {
        // Everything stays with the list while it is open (the film keeps playing under it).
        SubtitleSearch?.Handle(action);
        return true;
    }

    /// <summary>Another file opens under the list: it closes, and what it was still fetching is left.</summary>
    private void CloseSubtitleSearchForFile()
    {
        if (SubtitleSearch is not { } search) return;
        SubtitleSearch = null;
        search.Close();
    }

    private void CloseSubtitleSearch(SubtitleSearchViewModel search)
    {
        if (!ReferenceEquals(SubtitleSearch, search)) return;
        SubtitleSearch = null;
        // Back on the Subtitles tab, which now lists anything that was added.
        if (Overlay == OverlayMode.Panel)
        {
            RefreshItems(keepFocus: true);
            Hold(_options.PanelHold);
        }
        Raise();
    }

    /// <summary>A downloaded subtitle: added to the film and shown at once, kept as this file's choice, and the list closes.</summary>
    private void UseFoundSubtitle(SubtitleSearchViewModel search, SavedSubtitle saved, SubtitleResult result)
    {
        if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || _player is null) return;
        string language = SubtitleLanguages.ForPlayer(result.Language);
        int before = _player.SubtitleTracks.Count;
        var memoryBefore = _memory;
        // Set first: the track list that follows must neither add it again nor choose another.
        _keptSubtitlesAdded = true;
        // Kept by language: the new track's number is only known once mpv lists it.
        _memory = _memory with { SubtitleChosen = true, SubtitleTrack = int.MaxValue, SubtitleLanguage = language };
        bool added = _player.AddSubtitle(saved.Path, language, select: true);
        if (!added) _memory = memoryBefore;
        _log.Line($"player page: subtitle {(added ? "added and shown" : "could not be added")}: {SubtitleLanguages.Name(result.Language)}" +
                  $" from {(saved.BesideFilm ? "beside the film" : "Maru's folder")} ({before} subtitle track(s) before)");
        search.Close();
    }

    /// <summary>
    /// Once per file, before the tracks are chosen: subtitles kept in Maru's own folder for it are
    /// added (not shown; the language settings and the file's memory then choose as usual). True
    /// when something was added: the choice waits for mpv's next track list, which has them.
    /// </summary>
    private bool AddKeptSubtitles(IPlayer p)
    {
        if (_keptSubtitlesAdded || Current.IsExtra || Current.IsRemote || SubtitleFinder is null) return false;
        _keptSubtitlesAdded = true;
        IReadOnlyList<string> kept = [.. SubtitleFinder.Files.KeptFor(Current.FileId), .. SubtitleFinder.Files.NumberedBeside(Current.Path)];
        int added = 0;
        foreach (var path in kept)
            if (p.AddSubtitle(path, SubtitleFiles.LanguageOf(path) is { } l ? SubtitleLanguages.ForPlayer(l) : null, select: false)) added++;
        if (kept.Count > 0) _log.Line($"player page: {added} of {kept.Count} subtitle(s) kept for this file added");
        return added > 0;
    }

    /// <summary>
    /// AutoFetchSubtitles: once the tracks are known, when the file has no subtitle in the wanted
    /// language, the best hash match is fetched in the background and added (and shown, since
    /// that language was asked for). Every decision is logged; nothing on screen.
    /// </summary>
    private void AutoFetchSubtitles(IReadOnlyList<MediaTrack> subtitleTracks)
    {
        if (_autoFetchDecided || SubtitleFinder is not { } finder) return;
        _autoFetchDecided = true;
        var prefs = SubtitlePreferences();
        var (language, why) = AutoFetchRule.Decide(prefs, Current.IsExtra || Current.IsRemote, subtitleTracks, finder.HasKey, finder.Quota, _now());
        if (language is null)
        {
            if (prefs.AutoFetch) _log.Line($"player page: no subtitle fetched: {why}");
            return;
        }
        if (SubtitleTargetFor(Current) is not { } target) return;
        _log.Line($"player page: fetching subtitles in the background: {why}");
        var request = Current;
        var (chosenBefore, trackBefore) = (_memory.SubtitleChosen, _memory.SubtitleTrack);
        AutoFetchTask = Task.Run(async () =>
        {
            SubtitleFetch? fetch;
            try { fetch = await finder.AutoFetchAsync(target, language, prefs).ConfigureAwait(false); }
            catch (Exception ex) { _log.Warn($"player page: the background subtitle fetch failed ({ex.Message})"); return; }
            if (fetch is not { Problem: SubtitleProblem.None, Saved: { } saved, Result: { } result })
            {
                if (fetch is { } f) _log.Line($"player page: no subtitle fetched ({f.Problem})");
                return;
            }
            var done = new TaskCompletionSource();
            PostSubtitles(() =>
            {
                try
                {
                    // Still the same file, still playing.
                    if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || !ReferenceEquals(Current, request) || _player is null) return;
                    string lang = SubtitleLanguages.ForPlayer(result.Language);
                    var memoryBefore = _memory;
                    _keptSubtitlesAdded = true;
                    // Subtitles (or none) chosen in the panel while it was fetched stay: it is only added.
                    if ((_memory.SubtitleChosen, _memory.SubtitleTrack) != (chosenBefore, trackBefore))
                    {
                        bool listed = _player.AddSubtitle(saved.Path, lang, select: false);
                        _log.Line($"player page: fetched {SubtitleLanguages.Name(result.Language)} subtitles {(listed ? "added" : "could not be added")}, not shown: others were chosen meanwhile");
                        Raise();
                        return;
                    }
                    _memory = _memory with { SubtitleChosen = true, SubtitleTrack = int.MaxValue, SubtitleLanguage = lang };
                    if (_player.AddSubtitle(saved.Path, lang, select: true))
                    {
                        _log.Line($"player page: fetched {SubtitleLanguages.Name(result.Language)} subtitles added and shown");
                        Raise();
                    }
                    else _memory = memoryBefore;
                }
                finally { done.TrySetResult(); }
            });
            await done.Task.ConfigureAwait(false);
        });
    }

    /// <summary>A new file (next episode): its own kept subtitles and its own auto-fetch decision.</summary>
    private void ResetSubtitlesForFile()
    {
        _keptSubtitlesAdded = false;
        _autoFetchDecided = false;
    }
}
