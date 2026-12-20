using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Design;
using Couch.Core.Logging;
using Couch.Media.Subtitles;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Shell.Pages.Media;

/// <summary>Where the subtitle search is.</summary>
public enum SubtitleSearchState { Searching, Results, NoResults, NoKey, Offline, KeyRefused, RateLimited, QuotaReached, ServiceError, CannotSave, Downloading, Saved }

/// <summary>One line of the results list: the language (with "SDH" for sound descriptions), the release trimmed, and the badge for a hash match.</summary>
public sealed record SubtitleRow(SubtitleResult Result, string Title, string Release, bool MatchesFile);

/// <summary>Every word the subtitle search shows: one clear sentence per state, in Maru's voice.</summary>
public static class SubtitleWords
{
    public const string Heading = "Find subtitles";
    public const string RowLabel = "Find subtitles…";
    public const string Badge = "Matches this file";
    public const string Searching = "Looking for subtitles…";
    public const string Downloading = "Getting the subtitle…";
    public const string NoKey = "Add an OpenSubtitles key in Settings › " + Settings.ApiKeysPage.Title + " to find subtitles.";
    public const string Offline = "OpenSubtitles cannot be reached, so check the network and try again.";
    public const string KeyRefused = "OpenSubtitles did not accept the key, so check it in Settings › " + Settings.ApiKeysPage.Title + ".";
    public const string RateLimited = "OpenSubtitles asked to wait a moment, so try again in a minute.";
    public const string ServiceError = "OpenSubtitles had a problem, so try again later.";
    public const string CannotSave = "The subtitle could not be saved on this PC.";

    /// <summary>"Today's OpenSubtitles downloads are used up; more after 18:00." (local time), or "…more tomorrow."</summary>
    public static string QuotaReached(DateTime? resetUtc, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (resetUtc is not { } r) return "Today's OpenSubtitles downloads are used up; more come tomorrow.";
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(r, DateTimeKind.Utc), zone);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone).Date;
        string when = local.Date == today ? "after " + local.ToString("H:mm", CultureInfo.InvariantCulture)
                    : local.Date == today.AddDays(1) ? "tomorrow at " + local.ToString("H:mm", CultureInfo.InvariantCulture)
                    : "in a day";
        return $"Today's OpenSubtitles downloads are used up; more come {when}.";
    }

    /// <summary>"No English subtitles were found for this film." ("…or French…" for two languages).</summary>
    public static string NoResults(IReadOnlyList<string> languages, bool episode)
    {
        var names = languages.Select(SubtitleLanguages.Name).ToList();
        string list = names.Count switch
        {
            0 => "",
            1 => names[0] + " ",
            _ => string.Join(", ", names.Take(names.Count - 1)) + " or " + names[^1] + " ",
        };
        return $"No {list}subtitles were found for this {(episode ? "episode" : "film")}.";
    }

    /// <summary>"3 downloads left today", "1 download left today", or null when not known yet.</summary>
    public static string? Left(int? left) => left switch
    {
        null => null,
        1 => "1 download left today",
        _ => $"{left} downloads left today",
    };

    /// <summary>The sentence after a download from a film's or episode's X.</summary>
    public static string Saved(string language) => $"{SubtitleLanguages.Name(language)} subtitles are ready and show when it plays.";

    /// <summary>A results line's title: "English", "English · SDH".</summary>
    public static string RowTitle(SubtitleResult r) => SubtitleLanguages.Name(r.Language) + (r.HearingImpaired ? " · SDH" : "");
}

/// <summary>
/// The "Find subtitles" list, without a window: it looks once when started (no key, or a spent
/// quota, says so without asking), shows the results ranked (a hash match first, with its
/// badge), and on A downloads the focused one and reports where it was kept
/// (<see cref="Saved"/>); the player then switches to it, a film's page says it is ready. Up and
/// Down move, B leaves (also while it works: the answer is then ignored). Every state is one
/// sentence (<see cref="SubtitleWords"/>).
/// </summary>
public sealed class SubtitleSearchViewModel
{
    /// <summary>How many result lines are shown at once (the list scrolls to keep the focused one in view).</summary>
    public const int VisibleRows = 6;

    private readonly SubtitleFinder? _finder;
    private readonly SubtitlePreferences _prefs;
    private readonly Func<DateTime> _now;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly TimeZoneInfo _zone;
    private CancellationTokenSource _cancel = new();

    public SubtitleSearchViewModel(SubtitleFinder? finder, SubtitleTarget target, SubtitlePreferences prefs,
        Func<DateTime> utcNow, Action<Action> post, ILogger log, TimeZoneInfo? zone = null)
    {
        _finder = finder;
        Target = target;
        _prefs = prefs;
        _now = utcNow;
        _post = post;
        _log = log;
        _zone = zone ?? TimeZoneInfo.Local;
    }

    public SubtitleTarget Target { get; }

    /// <summary>What the list is for: the film's title, or the show and episode ("Severance · S1 · E3").</summary>
    public string For { get; init; } = "";

    public SubtitleSearchState State { get; private set; } = SubtitleSearchState.Searching;

    public IReadOnlyList<SubtitleRow> Rows { get; private set; } = [];

    public int FocusedIndex { get; private set; }

    /// <summary>The first row drawn, so the focused one stays in view.</summary>
    public int FirstVisible => Math.Clamp(FocusedIndex - VisibleRows / 2, 0, Math.Max(0, Rows.Count - VisibleRows));

    /// <summary>The one sentence for a state without results (null while results show).</summary>
    public string? Message { get; private set; } = SubtitleWords.Searching;

    /// <summary>"4 downloads left today" under results once the service has said, else null (a state's sentence stands alone).</summary>
    public string? QuotaLine => State is SubtitleSearchState.Results or SubtitleSearchState.Saved ? SubtitleWords.Left(_finder?.Quota?.Left(_now())) : null;

    /// <summary>The spinner shows (searching, downloading).</summary>
    public bool IsBusy => State is SubtitleSearchState.Searching or SubtitleSearchState.Downloading;

    public bool IsClosed { get; private set; }

    public event Action? Changed;

    /// <summary>B: the list should close.</summary>
    public event Action? Closed;

    /// <summary>A subtitle was downloaded and kept: where, and which.</summary>
    public event Action<SavedSubtitle, SubtitleResult>? Saved;

    public event Action<UiSound>? Sound;

    /// <summary>The last subtitle saved (the toast and the player use it).</summary>
    public SavedSubtitle? LastSaved { get; private set; }

    /// <summary>The search or download under way (tests and captures wait for it).</summary>
    public Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Starts looking (or says why it cannot). Completes when the first answer is shown.</summary>
    public Task StartAsync()
    {
        if (_finder is null || !_finder.HasKey) return Running = Show(SubtitleSearchState.NoKey, SubtitleWords.NoKey);
        // A spent quota is said at once: searching would only lead to a download that cannot happen.
        if (_finder.Quota is { } q && q.IsSpent(_now()))
            return Running = Show(SubtitleSearchState.QuotaReached, SubtitleWords.QuotaReached(q.ResetUtc, _now(), _zone));
        return Running = SearchAsync();
    }

    private Task Show(SubtitleSearchState state, string? message)
    {
        State = state;
        Message = message;
        _log.Line($"subtitles screen: {state}{(message is null ? "" : $" (\"{message}\")")}");
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    private async Task SearchAsync()
    {
        var ct = _cancel.Token;
        await Show(SubtitleSearchState.Searching, SubtitleWords.Searching);
        SubtitleSearchOutcome outcome;
        try { outcome = await _finder!.FindAsync(Target, _prefs, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _log.Error(ex, "subtitles screen: the search failed");
            outcome = SubtitleSearchOutcome.Failed(SubtitleProblem.ServiceError);
        }
        if (ct.IsCancellationRequested) return;
        var tcs = new TaskCompletionSource();
        _post(() =>
        {
            if (!IsClosed) ShowOutcome(outcome);
            tcs.TrySetResult();
        });
        await tcs.Task.ConfigureAwait(false);
    }

    private void ShowOutcome(SubtitleSearchOutcome outcome)
    {
        if (outcome.Problem != SubtitleProblem.None)
        {
            ShowProblem(outcome.Problem);
            return;
        }
        Rows = outcome.Results.Select(r => new SubtitleRow(r, SubtitleWords.RowTitle(r), SubtitleRanking.TrimRelease(r.Release ?? r.FileName), r.HashMatch)).ToList();
        FocusedIndex = 0;
        if (Rows.Count == 0) Show(SubtitleSearchState.NoResults, SubtitleWords.NoResults(_prefs.Languages, Target.Season is not null));
        else Show(SubtitleSearchState.Results, null);
    }

    private void ShowProblem(SubtitleProblem problem)
    {
        var q = _finder?.Quota;
        var (state, words) = problem switch
        {
            SubtitleProblem.NoKey => (SubtitleSearchState.NoKey, SubtitleWords.NoKey),
            SubtitleProblem.Offline => (SubtitleSearchState.Offline, SubtitleWords.Offline),
            SubtitleProblem.KeyRefused => (SubtitleSearchState.KeyRefused, SubtitleWords.KeyRefused),
            SubtitleProblem.RateLimited => (SubtitleSearchState.RateLimited, SubtitleWords.RateLimited),
            SubtitleProblem.QuotaReached => (SubtitleSearchState.QuotaReached, SubtitleWords.QuotaReached(q?.ResetUtc, _now(), _zone)),
            SubtitleProblem.CannotSave => (SubtitleSearchState.CannotSave, SubtitleWords.CannotSave),
            _ => (SubtitleSearchState.ServiceError, SubtitleWords.ServiceError),
        };
        Rows = [];
        Show(state, words);
    }

    /// <summary>A press: the moves, A and B are the list's; Menu, the tabs and Search are left to the shell (false).</summary>
    public bool Handle(NavAction action)
    {
        if (IsClosed) return false;
        switch (action)
        {
            case NavAction.Back:
                Close();
                return true;
            case NavAction.Up or NavAction.Down when State == SubtitleSearchState.Results:
                int to = FocusedIndex + (action == NavAction.Down ? 1 : -1);
                if (to < 0 || to >= Rows.Count) { Sound?.Invoke(UiSound.Bump); return true; }
                Sound?.Invoke(UiSound.Move);
                FocusedIndex = to;
                Changed?.Invoke();
                return true;
            case NavAction.Activate when State == SubtitleSearchState.Results && Rows.Count > 0:
                Sound?.Invoke(UiSound.Select);
                Running = DownloadAsync(Rows[FocusedIndex].Result);
                return true;
            case NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right or NavAction.Activate or NavAction.X:
                Sound?.Invoke(UiSound.Bump);
                return true;
            default:
                // Menu, the tabs and Search stay the shell's (the player keeps them away from here).
                return false;
        }
    }

    /// <summary>Downloads a result (A on its line); exposed for tests.</summary>
    public async Task DownloadAsync(SubtitleResult result)
    {
        var ct = _cancel.Token;
        var rows = Rows;
        await Show(SubtitleSearchState.Downloading, SubtitleWords.Downloading);
        SubtitleFetch fetch;
        try { fetch = await _finder!.FetchAsync(Target, result, _prefs, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _log.Error(ex, "subtitles screen: the download failed");
            fetch = SubtitleFetch.Failed(SubtitleProblem.ServiceError);
        }
        if (ct.IsCancellationRequested) return;
        var tcs = new TaskCompletionSource();
        _post(() =>
        {
            try
            {
                if (IsClosed) return;
                if (fetch.Problem != SubtitleProblem.None || fetch.Saved is null)
                {
                    ShowProblem(fetch.Problem == SubtitleProblem.None ? SubtitleProblem.CannotSave : fetch.Problem);
                    return;
                }
                LastSaved = fetch.Saved;
                Rows = rows;
                Show(SubtitleSearchState.Saved, fetch.Saved.Note is { } note ? SubtitleWords.Saved(result.Language) + " " + note : SubtitleWords.Saved(result.Language));
                Saved?.Invoke(fetch.Saved, result);
            }
            finally { tcs.TrySetResult(); }
        });
        await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Closes the list; work under way is cancelled and its answer ignored.</summary>
    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        Sound?.Invoke(UiSound.Back);
        _cancel.Cancel();
        _log.Line("subtitles screen: closed");
        Closed?.Invoke();
    }
}
