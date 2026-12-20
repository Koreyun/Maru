using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Media;
using Serilog;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// The shell's side of the library keeping itself up to date:
/// one <see cref="LibraryAutoRefresh"/> fed by the shell starting, coming to the front (a new
/// couch session, or the window activated) and play ending, with the games looked through by
/// <see cref="GameLibraryState.RefreshInBackgroundAsync"/> and the films and shows by
/// <see cref="BackgroundMediaScan.RescanAsync"/>. One timer, set to the next moment something is
/// due and stopped otherwise, so an idle shell does not wake for it. A look that added or removed
/// something says so in the quiet toast; a look that found nothing changes nothing on screen.
/// No Avalonia window needed: the shell passes what it has (tests pass fakes).
/// </summary>
public sealed class LibraryKeeper : IDisposable
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private readonly LibraryAutoRefresh _auto;
    private readonly DispatcherTimer _timer;
    private readonly ILogger _log;
    private readonly Func<TimeSpan> _now;
    private bool _disposed;

    /// <param name="games">The games (null: no games side, as in captures).</param>
    /// <param name="films">The media side once it exists (MediaShell.Current).</param>
    /// <param name="playing">A game or a film plays now.</param>
    /// <param name="toast">Shows the quiet toast.</param>
    /// <param name="now">A monotonic clock; the shell's own Stopwatch when null.</param>
    public LibraryKeeper(RefreshTimings timings, GameLibraryState? games, Func<MediaShell?> films, Func<bool> playing,
        Action<string> toast, ILogger log, IFolderChanges? watcher = null, Func<TimeSpan>? now = null, Action<Action>? post = null)
    {
        _log = log;
        _now = now ?? (() => Clock.Elapsed);
        post ??= a => Dispatcher.UIThread.Post(a);
        _auto = new LibraryAutoRefresh(timings, _now, post, log, watcher) { Playing = playing };
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            var looked = _now();
            _auto.Check();
            // The timer can ring a moment early: nothing was due, the wake is the same as before, so
            // nobody sets the timer again and the new film waited for the next page change.
            if (_auto.WakeAt is { } at && at > looked) Reschedule();
        };
        _auto.WakeChanged += Reschedule;

        if (games is not null && games.CanRefresh)
        {
            games.UpdatedInBackground += s => { if (GameLibraryState.QuietToast(s) is { } text) toast(text); };
            _auto.SetRunner(LibraryPart.Games, _ => games.RefreshInBackgroundAsync());
        }
        MediaShell? hooked = null;
        _auto.SetRunner(LibraryPart.Films, _ =>
        {
            if (films() is not { } media) return Task.CompletedTask;
            if (!ReferenceEquals(hooked, media))
            {
                hooked = media;
                media.Scan.UpdatedInBackground += o => { if (o.Toast() is { } text) toast(text); };
            }
            return media.Scan.HasFolders ? media.Scan.RescanAsync() : Task.CompletedTask;
        });
    }

    /// <summary>The rules and their state (tests and the log).</summary>
    public LibraryAutoRefresh Auto => _auto;

    /// <summary>When the timer fires next, or null when it is stopped (tests).</summary>
    public TimeSpan? WakeAt => _auto.WakeAt;

    public void Watch(LibraryPart part, IReadOnlyList<FolderWatch> folders) => _auto.Watch(part, folders);

    public void Started() => _auto.Started();

    public void CameForward(string why) => _auto.CameForward(why);

    /// <summary>Something that may hold or free a look happened (play ended, a page changed): look whether anything is due.</summary>
    public void Check() => _auto.Check();

    private void Reschedule()
    {
        _timer.Stop();
        if (_disposed || _auto.WakeAt is not { } at) return;
        var wait = at - _now();
        _timer.Interval = wait < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : wait;
        _timer.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _auto.Dispose();
        _log.Line("library: no longer keeping itself up to date (the shell is closing)");
    }

    /// <summary>
    /// The media folders from settings as watch requests (the films side). Network shares are
    /// left out while WatchSharesByTimer is on: they are looked at on a timer (<see cref="ShareLook"/>).
    /// </summary>
    public static IReadOnlyList<FolderWatch> FilmFolders(CouchSettings settings, Func<char, bool>? isNetworkDrive = null) =>
        Couch.Library.LibraryWatchFolders.ForFilms(settings.MediaFolders,
            settings.WatchSharesByTimer ? f => Couch.Core.Shares.ShareRules.IsShare(f, isNetworkDrive) : null);

    /// <summary>How often the films are looked at for the network shares among the media folders (null: none, or they are watched).</summary>
    public static TimeSpan? ShareLook(CouchSettings settings, Func<char, bool>? isNetworkDrive = null) =>
        settings.WatchSharesByTimer && Couch.Library.LibraryWatchFolders.SharesIn(settings.MediaFolders, f => Couch.Core.Shares.ShareRules.IsShare(f, isNetworkDrive)).Count > 0
            ? TimeSpan.FromMinutes(Math.Max(1, settings.ShareLookMinutes))
            : null;

    /// <summary>The media player is on screen (a film or episode plays).</summary>
    public static bool FilmPlaying(Host.NavigationFrame frame) => frame.CurrentPage is PlayerPage;
}
