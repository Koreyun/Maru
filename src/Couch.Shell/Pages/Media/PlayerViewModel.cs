using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Couch.Core.Design;
using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Shell.Input;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>Why the player page cannot play. <paramref name="Kind"/>: one of the shared error screens
/// (the player missing), which the shell shows instead.</summary>
public sealed record PlayerProblem(string Title, string Text, IReadOnlyList<string>? Steps = null, Couch.Core.Support.CouchErrorKind? Kind = null)
{
    /// <summary>A small line under the steps (the file's name, mpv's message); never the main
    /// words.</summary>
    public string? Detail { get; init; }
}


/// <summary>Makes the video player once the page has a native window for it to draw into.</summary>
public interface IPlayerFactory
{
    /// <summary>Null when a player can be made; otherwise what to tell the user (for example: libmpv
    /// is missing).</summary>
    PlayerProblem? Check();

    /// <summary>A player drawing into <paramref name="windowHandle"/> (mpv's "wid").</summary>
    IPlayer Create(long windowHandle);
}

public static class PlayerAvailability
{
    /// <summary>
    /// The player missing is the shared error screen "Films and shows cannot play yet"
    /// (CouchErrors.LibMpvMissing), with its one action, Install video player, which opens the
    /// short guide (VideoPlayerGuide). Maru never fetches the player itself. The builds linked
    /// from mpv.io's installation page for Windows include an archive holding libmpv-2.dll.
    /// docs/PACKAGING.md explains the licence.
    /// </summary>
    private static readonly Couch.Core.Support.CouchError Missing = Couch.Core.Support.CouchErrors.Describe(Couch.Core.Support.CouchErrorKind.LibMpvMissing);
    public static string MissingTitle => Missing.Title;
    public static string MissingText => Missing.WhatHappened;
    public static IReadOnlyList<string> MissingSteps => Missing.WhatToDo;
    /// <summary>A file was there but Windows could not load it (the wrong kind, or half copied): the install puts Maru's own in its place.</summary>
    public static bool FoundBroken { get; set; }

    public static PlayerProblem MissingProblem => new(MissingTitle, MissingText, MissingSteps, Couch.Core.Support.CouchErrorKind.LibMpvMissing);

    /// <summary>Looks for libmpv-2.dll where <see cref="LibMpv"/> will look, without loading it.</summary>
    public static PlayerProblem? CheckLibMpv(string? configuredPath, string localAppData, string programFolder, Func<string, bool> exists) =>
        LibMpv.Candidates(configuredPath, localAppData, programFolder).Any(exists) ? null : MissingProblem;
}

/// <summary>mpv through Couch.Media's binding (MpvPlayer), drawing into the page's video window.</summary>
public sealed class MpvPlayerFactory(ILogger log, Func<MpvPlayerOptions>? options = null) : IPlayerFactory
{
    // Read for every film, so a changed SubtitleSize applies to the next one without a restart.
    private readonly Func<MpvPlayerOptions> _options = options ?? (() => new MpvPlayerOptions());

    public PlayerProblem? Check() => PlayerAvailability.CheckLibMpv(_options().LibraryPath, LibMpv.LocalRoot(), AppContext.BaseDirectory, File.Exists);


    public IPlayer Create(long windowHandle) => MpvPlayer.Create(_options() with { WindowHandle = windowHandle }, log);
}

/// <summary>
/// Inter for mpv's subtitles. The shell's copy is inside Avalonia.Fonts.Inter, where mpv
/// cannot see it, so the font files are written once to %LOCALAPPDATA%\Maru\cache\fonts and
/// mpv is pointed there (sub-fonts-dir). Without them mpv falls back to a system font.
/// </summary>
public static class SubtitleFonts
{
    public static string? Prepare(string cacheDirectory, ILogger log)
    {
        string dir = Path.Combine(cacheDirectory, "fonts");
        try
        {
            if (Directory.Exists(dir) && Directory.GetFiles(dir, "Inter*.*tf").Length > 0) return dir;
            var assets = Avalonia.Platform.AssetLoader.GetAssets(new Uri("avares://Avalonia.Fonts.Inter/Assets"), null)
                .Where(u => u.AbsolutePath.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (assets.Count == 0) { log.Warn("player: Inter's font files were not found in Avalonia.Fonts.Inter; subtitles use a system font"); return null; }
            Directory.CreateDirectory(dir);
            foreach (var a in assets)
            {
                using var from = Avalonia.Platform.AssetLoader.Open(a);
                using var to = File.Create(Path.Combine(dir, Path.GetFileName(a.AbsolutePath)));
                from.CopyTo(to);
            }
            log.Line($"player: Inter written to {dir} for subtitles ({assets.Count} file(s))");
            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.Warn($"player: Inter could not be prepared for subtitles: {ex.Message}");
            return null;
        }
    }
}


/// <summary>
/// The player page's behaviour. Each is a named setting so it can be changed and is logged.
/// The auto-hide times are the design system's holds (DesignTokens.Motion).
/// </summary>
public sealed record PlayerOptions
{
    /// <summary>Left / Right: one press skips this far (tvOS: 10 s).</summary>
    public TimeSpan SeekStep { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Held: after <see cref="SeekSpeedUpAfter"/> repeats the scrub moves this far per
    /// repeat...</summary>
    public TimeSpan BigSeekStep { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>...and on a long hold (twice as many repeats) this far.</summary>
    public TimeSpan MaxSeekStep { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Presses in the same direction this close together are one held run (the controller
    /// repeats every 110 ms, then 55).</summary>
    public TimeSpan SeekRunWindow { get; init; } = TimeSpan.FromMilliseconds(400);

    public int SeekSpeedUpAfter { get; init; } = 4;

    /// <summary>
    /// While a scrub is held, the video follows it to the nearest keyframe at most this often, so
    /// the picture itself previews where the scrub is (a cheap stand-in for tvOS's thumbnails).
    /// Zero switches it off: the video jumps once, when the scrub ends.
    /// </summary>
    public TimeSpan ScrubPreviewEvery { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>LT / RT without chapters: this fraction of the film back or forward.</summary>
    public double JumpFraction { get; init; } = 0.10;

    /// <summary>LT this far into a chapter goes to its start; nearer the start, to the chapter before
    /// (as a CD player does).</summary>
    public TimeSpan ChapterRestartWithin { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>While playing, the resume point is saved this often, so a crash or power cut loses
    /// little.</summary>
    public TimeSpan CheckpointEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The next episode is offered this long before the end.</summary>
    public TimeSpan UpNextLead { get; init; } = TimeSpan.FromSeconds(40);

    /// <summary>At the end of an episode the next one starts unless the offer was turned down (B).
    /// Off: the page closes.</summary>
    public bool AutoPlayNext { get; init; } = true;

    /// <summary>The speeds on the Speed tab (tvOS's own list).</summary>
    public IReadOnlyList<double> Speeds { get; init; } = [0.5, 1, 1.25, 1.5, 2];

    /// <summary>One press of Left or Right on Sync (Audio) or Timing (Subtitles); held, the
    /// controller repeats it.</summary>
    public TimeSpan OffsetStep { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Sync goes no further than this either way (a TV's lip-sync error is well under a
    /// second).</summary>
    public TimeSpan AudioOffsetLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Timing goes no further than this either way (a subtitle file made for another cut can
    /// be seconds out).</summary>
    public TimeSpan SubtitleOffsetLimit { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan OverlayHold { get; init; } = T.Motion.PlayerOverlayHold;

    public TimeSpan SeekHold { get; init; } = T.Motion.PlayerSeekHold;

    public TimeSpan PanelHold { get; init; } = T.Motion.PlayerPanelHold;

    /// <summary>
    /// The overlay drawn inside the video (MpvOverlayPresenter): while something on it moves (a
    /// fade, the spinner, a held scrub) it is drawn again at most this often. Still, it is drawn
    /// only when it changes (the clock: once a second).
    /// </summary>
    public int OverlayFramesPerSecond { get; init; } = 30;

    /// <summary>The overlay is drawn at the video window's own pixels, but never taller than this
    /// (mpv scales it up the rest).</summary>
    public int OverlayMaxRenderHeight { get; init; } = 2160;

    /// <summary>
    /// The overlay is sent to mpv in this many horizontal bands, so a frame sends only the bands
    /// that changed. One: each frame is one overlay-add, so it lands in one of mpv's frames. With
    /// 8, a change over the whole picture (the pause's dim, the bars fading) was 8 commands, and
    /// mpv drew a frame after each: with the TV at 24 Hz for the film, the bands landed one after
    /// another over a third of a second, lines running down the screen. A single band is still
    /// trimmed to the drawn pixels' box.
    /// </summary>
    public int OverlayBands { get; init; } = 1;

    /// <summary>
    /// With scrub thumbnails for the film, a held scrub shows the thumbnail above the playhead and
    /// the video stays where it is until the scrub ends (tvOS); true: the video also follows to
    /// keyframes, which decodes twice as much while scrubbing.
    /// </summary>
    public bool ScrubVideoFollowsWithThumbnails { get; init; }

    /// <summary>While the bar or the panel is up, subtitles stand above the bar (tvOS) instead of
    /// running through the times.</summary>
    public bool LiftSubtitlesOverBar { get; init; } = true;

    /// <summary>After a chapter jump (LT/RT) the chapter's name and thumbnail stay this long.</summary>
    public TimeSpan ChapterPreviewHold { get; init; } = T.Motion.PlayerSeekHold;

    /// <summary>The player counts as busy for the thumbnail maker this long after a press
    /// (Couch.Media TrickplayRules.PlayerCalmAfter).</summary>
    public TimeSpan TrickplayCalmAfter { get; init; } = Couch.Media.Trickplay.TrickplayRules.Default.PlayerCalmAfter;

    /// <summary>"What did they say?" (Y): how far back, how long the subtitles stay, and whether they
    /// end at the press point.</summary>
    public SubtitleReplayOptions Replay { get; init; } = SubtitleReplayOptions.Default;

    public static readonly PlayerOptions Default = new();
}

public enum PlayerPhase
{
    /// <summary>Waiting for the video window, or for the file to load: the loading state.</summary>
    Starting,
    Playing,
    /// <summary>Cannot play: <see cref="PlayerViewModel.Problem"/> says why.</summary>
    Failed,
    Closed,
}

public enum OverlayMode
{
    /// <summary>Nothing over the video.</summary>
    Hidden,
    /// <summary>The transport bar: title at the top, the progress line, elapsed and remaining time.</summary>
    Transport,
    /// <summary>The swipe-down panel (Down): Info, Audio, Subtitles, Speed.</summary>
    Panel,
}

/// <summary>The panel's tabs; Episodes only while an episode plays with the EpisodesInPlayerPanel
/// setting on.</summary>
public enum PanelTab { Info, Episodes, Audio, Subtitles, Speed, Quality }

public enum PanelItemKind { Audio, Subtitle, SubtitleSize, Speed, Heading, AudioSync, SubtitleTiming, NightMode, VoiceBoost, UpmixStereo, FindSubtitles, WhatDidTheySay, Episode, Quality }

/// <summary>
/// One card on an Audio, Subtitles or Speed tab. Headings ("Size") are not focusable. Sync and
/// Timing are steppers (A takes hold, then Left and Right, <see cref="Milliseconds"/>); Voice boost
/// and Night mode are switches (<see cref="IsSelected"/> = on).
/// </summary>
public sealed record PanelItem(PanelItemKind Kind, string Label, bool IsSelected, int? TrackId = null, string? Value = null)
{
    public bool IsHeading => Kind == PanelItemKind.Heading;

    public bool IsStepper => Kind is PanelItemKind.AudioSync or PanelItemKind.SubtitleTiming;

    public bool IsSwitch => Kind is PanelItemKind.NightMode or PanelItemKind.VoiceBoost or PanelItemKind.UpmixStereo;

    /// <summary>A stepper's value.</summary>
    public int Milliseconds { get; init; }

    /// <summary>The first line of a group after the tracks: a little space above it.</summary>
    public bool StartsGroup { get; init; }

    /// <summary>An Episodes line: the episode's number in the playing season.</summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>How far an episode got ("42 min left", "Watched"); only an Episodes line has it.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// The card's two lines: the name, and what goes with it. A track's label splits after its
    /// language ("English", "Dolby Digital 5.1 · Commentary"); a stepper says its value, a switch On
    /// or Off, or why it changes nothing now.
    /// </summary>
    public (string Name, string? Under) Words
    {
        get
        {
            if (IsStepper || Kind == PanelItemKind.WhatDidTheySay) return (Label, Value);
            if (IsSwitch) return (Label, Value ?? (IsSelected ? "On" : "Off"));
            if (Kind == PanelItemKind.FindSubtitles) return (Label, "Online");
            if (Kind == PanelItemKind.SubtitleSize) return (Label, "Size");
            if (Kind is PanelItemKind.Audio or PanelItemKind.Subtitle or PanelItemKind.Quality && Label.IndexOf(" · ", StringComparison.Ordinal) is var at and > 0)
                return (Label[..at], Label[(at + 3)..]);
            return (Label, Detail);
        }
    }
}

/// <summary>
/// The settings the player reads when it opens (CouchSettings.Player.cs): the language defaults
/// for a file never set up before, night mode, Skip intro and the per-file memory.
/// </summary>
public sealed record PlayerPreferences
{
    public string AudioLanguage { get; init; } = "eng";
    public string SubtitleLanguage { get; init; } = TrackChoice.Automatic;
    public bool NightMode { get; init; }
    public bool VoiceBoost { get; init; }

    /// <summary>The SurroundUpmixFilms setting: stereo tracks on every speaker (the Audio tab's "All speakers").</summary>
    public bool UpmixStereo { get; init; }
    public bool SkipIntro { get; init; } = true;

    /// <summary>The SkipIntroAutomatically setting: an intro or recap is skipped as playing reaches
    /// it (AutoSkip; off by default).</summary>
    public bool SkipIntroAutomatically { get; init; }

    /// <summary>The FindIntros setting: an opening found by its sound is offered when the file's
    /// chapters mark none.</summary>
    public bool FindIntros { get; init; }

    public bool RememberPerFile { get; init; } = true;

    /// <summary>The PlayerOverlayInVideo setting: the overlay drawn by mpv inside the video (true) or
    /// in a window over it (false).</summary>
    public bool OverlayInVideo { get; init; } = true;

    /// <summary>The PlayerVideoReadyAtFullSize setting: the video's window waits off stage at full
    /// size (true) or hidden (false).</summary>
    public bool VideoReadyAtFullSize { get; init; } = true;

    /// <summary>The PlayerPauseForQuickMenu setting: the quick menu pauses the film and the page
    /// shows its last picture under it.</summary>
    public bool PauseForWindowAbove { get; init; } = true;

    /// <summary>The PlayerPauseForOptions setting: the film's options (the panel) pause a playing
    /// film while open.</summary>
    public bool PauseForOptions { get; init; } = true;

    /// <summary>The AskStillWatchingAfterEpisodes setting: when the next episode is offered instead
    /// of started.</summary>
    public StillWatchingRule StillWatching { get; init; } = StillWatchingRule.Default;

    /// <summary>The ShowEndTime setting: "Ends at 10:42 PM" beside the remaining time (off by
    /// default).</summary>
    public bool ShowEndTime { get; init; }

    /// <summary>The EpisodesInPlayerPanel setting: an Episodes tab in the panel while an episode
    /// plays (off by default).</summary>
    public bool EpisodesInPanel { get; init; }

    /// <summary>The ResumeAFewSecondsEarlier setting: a resume or play after a long pause picks up 5
    /// s earlier (LeadIn; off by default).</summary>
    public bool PickUpEarlier { get; init; }

    public static readonly PlayerPreferences Default = new();
}

/// <summary>
/// Everything the player page does, without a window, the tvOS way (docs/TV-DESIGN-STANDARDS.md,
/// "Player"): A plays and pauses; Left and Right skip 10 s, and held they scrub with
/// acceleration (the video follows to keyframes, the exact frame when let go); LT and RT jump a
/// chapter, or a tenth of the film without chapters; Down opens the panel (Info, Audio,
/// Subtitles with their size, Speed); B closes what is open and then leaves, saving where it
/// stopped. The transport bar hides after its hold; paused it stays, over a dimmed picture.
/// Resume points are saved on stop and every <see cref="PlayerOptions.CheckpointEvery"/>,
/// watched marks follow <see cref="PlaybackRules"/>, and the next episode is offered near the
/// end. Focus is kept here (the overlay lives in its own window and never takes keyboard
/// focus). Player events are moved to the UI thread with <c>post</c>.
/// </summary>
public sealed partial class PlayerViewModel : IDisposable
{
    private readonly IMediaLibrary _library;
    private readonly IPlayerFactory _factory;
    private readonly PlaybackRules _rules;
    private readonly PlayerOptions _options;
    private readonly Func<DateTime> _now;
    private readonly Action<Action> _post;
    private readonly ILogger _log;

    private IPlayer? _player;
    private PlayState _startState = PlayState.None;
    private DateTime? _hideAt;
    private DateTime _lastCheckpoint;
    private bool _played;
    private bool _upNextDismissed;
    // "Still watching?": episodes ended with no press since the last press, and when that press was.
    private int _endedQuietly;
    private DateTime _quietSince;
    private int _lastShownSecond = -1;
    // This file's remembered choices as they stand now, and as last written.
    private FileSettings _memory = FileSettings.None;
    private FileSettings _savedMemory = FileSettings.None;
    private bool _tracksApplied;
    private SkipSpan? _dismissedSkip;
    // Skip intros by themselves (AutoSkip): the last position playing reported, and the spans
    // skipped or left to play since the file opened.
    private TimeSpan? _autoSkipFrom;
    // Where the last skip by itself jumped to, until a position there arrives: positions read
    // before the jump still come in after it and are not "the position before".
    private TimeSpan? _autoSkipTo;
    private readonly HashSet<SkipSpan> _autoSkipHandled = new();

    public PlayerViewModel(PlayRequest request, IMediaLibrary library, IPlayerFactory factory, PlaybackRules rules,
        PlayerOptions options, Func<DateTime> utcNow, Action<Action> post, ILogger log)
    {
        Current = request;
        _library = library;
        _factory = factory;
        _rules = rules;
        _options = options;
        _now = utcNow;
        _post = post;
        _log = log;
        _replay = new SubtitleReplay(options.Replay);
        _quietSince = utcNow();
    }

    /// <summary>Something on screen changed; the view reads the properties again.</summary>
    public event Action? Changed;

    /// <summary>The page should close (back to where playback was started).</summary>
    public event Action? Closed;

    /// <summary>An interface sound to play (the overlay's controls are not focused for real, so they
    /// cannot play their own).</summary>
    public event Action<UiSound>? Sound;

    /// <summary>The SubtitleSize setting (small, medium, large): read when the page opens, changed on
    /// the Subtitles tab.</summary>
    public string SubtitleSize { get; set; } = "medium";

    /// <summary>Saves a size chosen on the Subtitles tab to settings (the same setting as Settings'
    /// "Subtitle size").</summary>
    public Action<string>? SaveSubtitleSize { get; set; }

    /// <summary>The player's settings (languages, night mode, Skip intro, memory), read when the page
    /// opens.</summary>
    public PlayerPreferences Preferences { get; set; } = PlayerPreferences.Default;

    /// <summary>Where each file's tracks, offsets and speed are kept (the media database); null:
    /// nothing is kept.</summary>
    public IFileSettingsStore? FileMemory { get; set; }

    /// <summary>Saves night mode switched on the Audio tab to settings (the same setting as Settings'
    /// "Night mode").</summary>
    public Action<bool>? SaveNightMode { get; set; }

    /// <summary>Saves Voice boost switched on the Audio tab to settings (the same setting as
    /// Settings' "Voice boost").</summary>
    public Action<bool>? SaveVoiceBoost { get; set; }

    /// <summary>Saves "All speakers" switched on the Audio tab to settings (Settings' "Upmix stereo films").</summary>
    public Action<bool>? SaveUpmixStereo { get; set; }

    /// <summary>The player in use; null until the video window exists.</summary>
    internal IPlayer? Player => _player;

    public PlayRequest Current { get; private set; }

    public PlayerPhase Phase { get; private set; } = PlayerPhase.Starting;
    public PlayerProblem? Problem { get; private set; }

    public string Title => Current.Title;
    public string? Subtitle => Current.Subtitle;

    /// <summary>Where the player is (as it last reported, or where a skip sent it).</summary>
    public TimeSpan Position { get; private set; }
    public TimeSpan? Duration { get; private set; }
    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            // When it paused, for Pick up a few seconds earlier (LeadIn.AfterPause).
            if (value && !_isPaused) _pausedSinceUtc = _now();
            _isPaused = value;
        }
    }

    private bool _isPaused;
    private DateTime _pausedSinceUtc;

    /// <summary>
    /// The file is opening, or a stream (Plex) stalled waiting for more to arrive: the overlay keeps
    /// its layout and says so with the spinner (no jump when it starts).
    /// </summary>
    public bool IsLoading => Phase == PlayerPhase.Starting || Phase == PlayerPhase.Playing && Buffering is not null;

    /// <summary>The player is waiting for the stream: how full its read-ahead is (0 to 100, -1
    /// unknown); null when not waiting.</summary>
    public int? Buffering { get; private set; }

    /// <summary>The words under the spinner while a stream fills ("Buffering 42%"); null for a file
    /// on this PC opening.</summary>
    public string? WaitingText => Buffering is not { } fill ? null
        : (Phase == PlayerPhase.Starting ? "Loading" : "Buffering") + (fill >= 0 ? $" {fill}%" : "");

    /// <summary>A held Left or Right is moving the playhead; <see cref="ScrubTarget"/> is where it
    /// is.</summary>
    public bool IsScrubbing { get; private set; }
    public TimeSpan ScrubTarget { get; private set; }

    /// <summary>The time the bar and the clock show: the scrub's while scrubbing, else the
    /// player's.</summary>
    public TimeSpan ShownPosition => IsScrubbing ? ScrubTarget : Position;

    public double Progress => Duration is { TotalSeconds: > 0 } d ? Math.Clamp(ShownPosition / d, 0, 1) : 0;
    public string PositionText => MediaText.Clock(ShownPosition);
    public string RemainingText => Duration is { } d ? "−" + MediaText.Clock(d - ShownPosition) : "";

    /// <summary>
    /// "Ends at 10:42 PM" (setting ShowEndTime): when the film would end if it played on from
    /// the time shown (a scrub's target while scrubbing), at the playing speed; null when off or
    /// the length is not known yet. A film ends where its credits start, when its server or a
    /// chapter says where that is.
    /// </summary>
    public string? EndsAtText
    {
        get
        {
            if (!Preferences.ShowEndTime || Duration is not { } d || d - ShownPosition <= TimeSpan.Zero) return null;
            // Held within a few seconds (ClockWords.Steady), so the minute shown does not flicker at a
            // boundary.
            var end = Couch.Core.Support.ClockWords.Steady(_endShown, Couch.Core.Support.ClockWords.EndsAt(LocalNow(),
                Couch.Core.Support.ClockWords.LeftToWatch(d, ShownPosition, Current.FilmId is null || Current.IsExtra ? null : _serverCredits ?? CreditsStart()), _player?.Speed ?? 1));
            _endShown = end;
            return Couch.Core.Support.ClockWords.EndsAtWords(end);
        }
    }

    // The exact end last shown (EndsAtText).
    private DateTime? _endShown;

    /// <summary>The right end of the time row: "Ends at 10:42 PM · −1:14:50", or the remaining time
    /// alone.</summary>
    public string RemainingLine => EndsAtText is { } ends && RemainingText.Length > 0 ? $"{ends} · {RemainingText}" : RemainingText;

    /// <summary>The time of day the end time is counted from (tests set it; the player's own clock
    /// otherwise).</summary>
    public Func<DateTime>? LocalClock { get; set; }

    private DateTime LocalNow() => LocalClock?.Invoke() ?? _now().ToLocalTime();

    // The end time last drawn: while paused it moves on with the clock, so Tick draws again when it changes.
    private string? _shownEndsAt;

    /// <summary>Where the chapters start, as fractions of the length (the marks on the progress
    /// line); empty without chapters or length.</summary>
    public IReadOnlyList<double> ChapterMarks =>
        _player is { Chapters.Count: > 1 } p && Duration is { TotalSeconds: > 0 } d
            ? p.Chapters.Where(c => c > TimeSpan.Zero && c < d).Select(c => c / d).ToList()
            : [];

    public OverlayMode Overlay { get; private set; } = OverlayMode.Hidden;

    /// <summary>The playhead's dot shows while scrubbing or paused (tvOS).</summary>
    public bool ShowsPlayhead => IsScrubbing || IsPaused;

    // ---- the panel ----

    public IReadOnlyList<PanelTab> Tabs => HasQuality ? [.. (_episodesTab ? WithEpisodes : Plain), PanelTab.Quality] : _episodesTab ? WithEpisodes : Plain;

    /// <summary>
    /// Where a streamed file (Plex) is opened from and at what quality (MediaShell.Streams); a
    /// Quality tab when it offers more than one. Null: every file opens as itself.
    /// </summary>
    public IStreamChoices? Streams { get; set; }

    private bool HasQuality => Current.IsRemote && !Current.IsExtra && Streams is { } s && s.Choices(Current).Count > 1;

    private static readonly IReadOnlyList<PanelTab> Plain = [PanelTab.Info, PanelTab.Audio, PanelTab.Subtitles, PanelTab.Speed];
    private static readonly IReadOnlyList<PanelTab> WithEpisodes = [PanelTab.Info, PanelTab.Episodes, PanelTab.Audio, PanelTab.Subtitles, PanelTab.Speed];

    // The open file is an episode whose season has another episode to jump to
    // (EpisodesInPlayerPanel), worked out on Open.
    private bool _episodesTab;
    public PanelTab Tab { get; private set; } = PanelTab.Info;

    /// <summary>Focus is on the tab names (true) or on an item of the tab (false).</summary>
    public bool FocusOnTabs { get; private set; } = true;
    public IReadOnlyList<PanelItem> Items { get; private set; } = [];
    public int FocusedItem { get; private set; }

    /// <summary>The Info tab: "2021 · 1 h 52 min" (null when nothing is known), the certification's
    /// badge, the synopsis.</summary>
    public string? InfoLine
    {
        get
        {
            var parts = new List<string>();
            if (Current.Info.Year is { } y) parts.Add(y.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (Duration is { TotalMinutes: >= 1 } d) parts.Add(MediaText.Length(d));
            else if (Current.Info.RuntimeMinutes is { } m && m > 0) parts.Add(MediaText.Length(TimeSpan.FromMinutes(m)));
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    public string? Certification => Current.Info.Certification;

    /// <summary>
    /// The Info tab's small sound badge, "Dolby Atmos" or "DTS:X", while that sound goes to a
    /// receiver as it is; null otherwise (decoded, or neither).
    /// </summary>
    public string? SoundBadge => _player?.SoundBadge;

    /// <summary>
    /// LB (-1) and RB (+1) in the player, held to repeat: the TV's own volume, when the
    /// shell says it goes to the TV (ShellTvVolume); false when it does not, and the press bumps.
    /// </summary>
    public Func<int, bool>? Volume { get; set; }
    public string? Overview => Current.Info.Overview;

    public static string TabName(PanelTab tab) => tab switch
    {
        PanelTab.Episodes => "Episodes",
        PanelTab.Audio => "Audio",
        PanelTab.Subtitles => "Subtitles",
        PanelTab.Speed => "Speed",
        PanelTab.Quality => "Quality",
        _ => "Info",
    };

    /// <summary>"0.5×", "Normal", "1.25×".</summary>
    public static string SpeedName(double speed) =>
        Math.Abs(speed - 1) < 0.001 ? "Normal" : speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";

    public static string SizeName(string size) => size switch { "small" => "Small", "large" => "Large", _ => "Medium" };

    /// <summary>What plays next (next episode or next part), or null.</summary>
    public PlayRequest? Next { get; private set; }

    /// <summary>The "Up next" card is on screen.</summary>
    public bool UpNextVisible =>
        Phase == PlayerPhase.Playing && Next is { ShowId: not null } && !_upNextDismissed
        && Overlay is OverlayMode.Hidden or OverlayMode.Transport
        && Duration is { } d && d - Position <= _options.UpNextLead;

    public string? UpNextTitle => Next is null ? null : Next.Subtitle ?? Next.Title;

    /// <summary>
    /// The next episode will not start by itself: nobody has pressed anything for a while
    /// (StillWatchingRule), so the Up next card asks "Still watching?" and, unanswered, playback
    /// stops after this episode.
    /// </summary>
    public bool AskingStillWatching =>
        Next is { ShowId: not null } && Preferences.StillWatching.Ask(_endedQuietly + 1, _now() - _quietSince);

    // ---- skip intro ----

    /// <summary>
    /// The opening found by its sound for the open file (Couch.Media.Intros, the FindIntros
    /// setting), set by the page when the file opens or when it is found; null when none.
    /// </summary>
    public Couch.Media.Intros.IntroSpan? FoundIntro { get; set; }

    /// <summary>The title a found opening's Skip span carries (logged when it is skipped).</summary>
    public const string FoundIntroTitle = "opening found by its sound";

    /// <summary>
    /// The skippable chapters of the open file (none with the SkipIntro setting off), and the
    /// opening found by its sound when the file's own chapters mark no intro (they win).
    /// </summary>
    public IReadOnlyList<SkipSpan> SkipSpans
    {
        get
        {
            if (!Preferences.SkipIntro || _player is not { } p) return [];
            var spans = IntroChapters.Find(p.NamedChapters, Duration);
            if (!Preferences.FindIntros || FoundIntro is not { } found || spans.Any(s => s.Kind == SkipKind.Intro)) return spans;
            return [.. spans.Where(s => !(s.Start < found.End && found.Start < s.End)).Append(new SkipSpan(SkipKind.Intro, found.Start, found.End, FoundIntroTitle)).OrderBy(s => s.Start)];
        }
    }

    /// <summary>
    /// The chapter the Skip button offers now, or null: while playing inside an intro, recap or
    /// (on an episode with one after it) the credits, unless B turned it down, the panel is open,
    /// a scrub is under way, Up next is showing, or the chapter is about to end anyway.
    /// </summary>
    public SkipSpan? ActiveSkip
    {
        get
        {
            if (Phase != PlayerPhase.Playing || _player is null || IsScrubbing || Overlay == OverlayMode.Panel || UpNextVisible) return null;
            if (IntroChapters.At(SkipSpans, Position) is not { } span || span == _dismissedSkip) return null;
            if (span.End - Position < TimeSpan.FromSeconds(1)) return null;
            if (span.Kind == SkipKind.Credits && Next is not { ShowId: not null }) return null;
            return span;
        }
    }

    public bool SkipVisible => ActiveSkip is not null;

    /// <summary>"Skip intro", "Skip recap", "Skip credits".</summary>
    public string? SkipLabel => ActiveSkip is { } s ? SkipName(s.Kind) : null;

    public static string SkipName(SkipKind kind) => kind switch
    {
        SkipKind.Recap => "Skip recap",
        SkipKind.Credits => "Skip credits",
        _ => "Skip intro",
    };

    /// <summary>"0 ms", "+200 ms", "−100 ms" (a real minus, as the remaining time).</summary>
    public static string OffsetName(int milliseconds) =>
        milliseconds == 0 ? "0 ms" : (milliseconds > 0 ? "+" : "−") + Math.Abs(milliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";

    /// <summary>The choices remembered for the open file so far (written on stop, on leaving the
    /// panel and on moving on).</summary>
    public FileSettings Memory => _memory;

    // ---- start and stop ----

    /// <summary>Checks the player can be made. False: <see cref="Problem"/> is shown and no video
    /// window is needed.</summary>
    public bool Start()
    {
        var problem = _factory.Check();
        if (problem is not null)
        {
            Fail(problem);
            return false;
        }
        // The loading state: the title and an empty bar, in their places, until the file plays.
        Overlay = OverlayMode.Transport;
        return true;
    }

    /// <summary>The page's video window exists: make the player in it and open the file.</summary>
    public void AttachSurface(long windowHandle)
    {
        if (Phase != PlayerPhase.Starting || _player is not null) return;
        try
        {
            _player = _factory.Create(windowHandle);
        }
        catch (Exception ex)
        {
            _log.Warn($"player page: could not start the video player: {ex.Message}");
            bool broken = ex is BadImageFormatException or DllNotFoundException or EntryPointNotFoundException;
            if (broken) PlayerAvailability.FoundBroken = true;
            Fail(broken || ex is MpvException { Message: var m } && m.Contains(LibMpv.FileName, StringComparison.OrdinalIgnoreCase) && m.Contains("not found", StringComparison.OrdinalIgnoreCase)
                ? PlayerAvailability.MissingProblem
                : new PlayerProblem("The video player could not start", "Something on this PC stopped it from starting.",
                    ["Try again. If it keeps happening, send the logs from Settings."]) { Detail = ex.Message });
            return;
        }
        _player.StateChanged += OnState;
        _player.PositionChanged += OnPosition;
        _player.TracksChanged += OnTracks;
        _player.Ended += OnEnded;
        _player.BufferingChanged += OnBuffering;
        // The NightMode setting (the factory's options usually set it already).
        if (_player.NightMode != Preferences.NightMode) _player.SetNightMode(Preferences.NightMode);
        if (_player.VoiceBoost != Preferences.VoiceBoost) _player.SetVoiceBoost(Preferences.VoiceBoost);
        if (_player.CanUpmixStereo && _player.UpmixStereo != Preferences.UpmixStereo) _player.SetUpmixStereo(Preferences.UpmixStereo);
        Open(Current);
    }

    private bool _opened;

    /// <summary>
    /// The file has been handed to mpv. The overlay is drawn into the video only after this
    /// (MpvOverlayPresenter): on the TV its first frame took 0.5 to 0.8 s and was drawn before the
    /// file was opened, so the film started that much later.
    /// </summary>
    public bool FileHanded => _opened;

    // A streamed file is open from Streams' address (a Plex transcode to end when it is left).
    private bool _streaming;

    // What the player was last told to open: the request's own path, or a server's converted copy of it.
    private string? _openedAddress;
    private bool _streamConverted;

    private void StopStream()
    {
        if (!_streaming) return;
        _streaming = false;
        try { Streams?.Stopped(); }
        catch (Exception ex) { _log.Warn($"player page: the stream could not be ended ({ex.Message})"); }
    }

    // A streamed file's subtitle files on its server (Plex), asked for as it opens.
    private System.Threading.Tasks.Task<IReadOnlyList<StreamSubtitle>>? _serverSubtitles;
    private bool _serverSubtitlesAdded;

    /// <summary>
    /// Before the tracks are chosen for a streamed file: waits for the server's list of its
    /// subtitle files (asked for as it opened; Streams caps the wait), then adds them, so the
    /// language settings choose among them too. True while waiting or once added (the player's
    /// next track list applies the choice).
    /// </summary>
    private bool WaitForServerSubtitles(IPlayer p)
    {
        if (_serverSubtitles is not { } asked || _serverSubtitlesAdded) return false;
        if (!asked.IsCompleted) return true;
        _serverSubtitlesAdded = true;
        var subs = asked.IsCompletedSuccessfully ? asked.Result : [];
        int added = subs.Count(s => p.AddSubtitle(s.Address, s.Language, select: false));
        if (subs.Count > 0) _log.Line($"player page: {added} of {subs.Count} subtitle file(s) from the server added");
        return added > 0;
    }

    // Where the film's server says its end credits start (Plex), for "Ends at".
    private TimeSpan? _serverCredits;

    private void AskServerCredits(PlayRequest request)
    {
        _serverCredits = null;
        if (!Preferences.ShowEndTime || !request.IsRemote || request.IsExtra || request.FilmId is null || Streams is not { } streams) return;
        int opened = System.Threading.Volatile.Read(ref _openCount);
        streams.CreditsStartAsync(request.FileId).ContinueWith(asked => _post(() =>
        {
            if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || opened != _openCount || !asked.IsCompletedSuccessfully || asked.Result is not { } start) return;
            _serverCredits = start;
            Raise();
        }), System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, System.Threading.Tasks.TaskScheduler.Default);
    }

    private void AskServerSubtitles(PlayRequest request)
    {
        _serverSubtitlesAdded = false;
        _serverSubtitles = null;
        if (!request.IsRemote || request.IsExtra || Streams is not { } streams) return;
        int opened = System.Threading.Volatile.Read(ref _openCount);
        var asked = streams.SubtitlesAsync(request);
        _serverSubtitles = asked;
        if (asked.IsCompleted) return;
        // The answer applies the track choice that waited for it.
        asked.ContinueWith(_ => _post(() =>
        {
            if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || opened != _openCount || !ReferenceEquals(asked, _serverSubtitles)) return;
            ApplyTracks();
            if (Overlay == OverlayMode.Panel) RefreshItems(keepFocus: true);
            Raise();
        }), System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, System.Threading.Tasks.TaskScheduler.Default);
    }

    private bool _sameViewing;

    /// <summary>The film playing, opened again at another quality: still the same viewing.</summary>
    private void OpenAgain(PlayRequest request)
    {
        _sameViewing = true;
        try { Open(request); }
        finally { _sameViewing = false; }
    }

    private void Open(PlayRequest request)
    {
        if (_opened) SaveMemory();
        CloseSubtitleSearchForFile(); // its answers were for the file before
        StopStream();
        _opened = true;
        // Pick up a few seconds earlier (ResumeAFewSecondsEarlier): a resume starts just before where
        // it stopped.
        if (Preferences.PickUpEarlier && !request.IsExtra && request.StartAt is { } at && LeadIn.Resume(at) is { } earlier && earlier != at)
        {
            _log.Line($"player page: resuming at {MediaText.Clock(earlier)}, {LeadIn.Back.TotalSeconds:0} s before where it stopped ({MediaText.Clock(at)}; setting ResumeAFewSecondsEarlier)");
            request = request with { StartAt = earlier };
        }
        Current = request;
        // Another file to jump to: the other episodes of a multi-episode file are this one.
        _episodesTab = Preferences.EpisodesInPanel && SeasonEpisodes().Any(e => e.FileId != request.FileId);
        // The same film again at another quality is the same viewing: counted from where it began,
        // so changing it in the closing scene does not count the film twice.
        if (!_sameViewing) _startState = request.IsExtra ? PlayState.None : _library.GetPlayState(request.FileId);
        Next = request.IsExtra ? null : PlayQueue.After(_library, request, _rules);
        LoadMemory();
        Position = request.StartAt ?? TimeSpan.Zero;
        Duration = _startState.DurationSeconds is { } d ? TimeSpan.FromSeconds(d) : null;
        _played = false;
        System.Threading.Interlocked.Increment(ref _openCount);
        _upNextDismissed = false;
        IsScrubbing = false;
        ResetForFile();
        FoundIntro = null; // the page sets this file's own on FileOpened
        _lastCheckpoint = _now();
        _log.Line($"player page: play {request.Path}" + (request.StartAt is { } s ? $" from {MediaText.Clock(s)}" : " from the start") +
                  $" (was {(_startState.Watched ? "watched" : "unwatched")}, resume {(_startState.ResumeSeconds is { } r ? MediaText.Clock(TimeSpan.FromSeconds(r)) : "none")})" +
                  (Next is { } n ? $"; next: {n.Subtitle ?? n.Title}" : "") +
                  (request.Shuffled is { } round ? $"; shuffled, {round.Count} played in this round (setting ShuffleShows)" : ""));
        if (Phase == PlayerPhase.Playing) Phase = PlayerPhase.Starting;
        Buffering = null;
        _soundRepicked = false;
        OpenFile(_player!, request);
        // Again once the player has the file: a position of the old file that mpv's thread read
        // while this file was being reset and handed over carries the count from above, and the
        // player was not loading yet to drop it itself.
        System.Threading.Interlocked.Increment(ref _openCount);
        AskServerSubtitles(request);
        AskServerCredits(request);
        Overlay = OverlayMode.Transport;
        _hideAt = null;
        Hold(_options.OverlayHold);
        FileOpened?.Invoke(request);
        Raise();
    }

    /// <summary>Back: saves where playback stopped, stops the player and closes the page.</summary>
    public void Leave()
    {
        if (Phase == PlayerPhase.Closed) return;
        if (Phase == PlayerPhase.Playing && _played) Save(reachedEnd: false, "stopped");
        SaveMemory();
        Phase = PlayerPhase.Closed;
        _player?.Stop();
        StopStream();
        RestoreRefreshRate("the film stopped");
        Raise();
        Closed?.Invoke();
    }

    /// <summary>The page is going away (or the shell is hiding): same as Back, without the page
    /// needing to pop.</summary>
    public void Dispose()
    {
        if (Phase is PlayerPhase.Playing or PlayerPhase.Starting && _played) Save(reachedEnd: false, "closed");
        SaveMemory();
        if (Phase != PlayerPhase.Failed) Phase = PlayerPhase.Closed;
        StopStream();
        if (_player is { } p)
        {
            p.StateChanged -= OnState;
            p.PositionChanged -= OnPosition;
            p.TracksChanged -= OnTracks;
            p.Ended -= OnEnded;
            p.BufferingChanged -= OnBuffering;
            _player = null;
            p.Dispose();
        }
    }

    private void Fail(PlayerProblem problem)
    {
        _log.Warn($"player page: {problem.Title}: {problem.Text}" + (problem.Steps is { Count: > 0 } s ? $" ({string.Join("; ", s)})" : ""));
        Problem = problem;
        Phase = PlayerPhase.Failed;
        RestoreRefreshRate("the film could not play");
        Overlay = OverlayMode.Hidden;
        IsScrubbing = false;
        Raise();
    }

    private void Save(bool reachedEnd, string why)
    {
        SaveMemory();
        // A trailer is not in the library: nothing to resume or mark.
        if (Current.IsExtra) return;
        var state = _rules.OnStopped(_startState, Position, Duration, reachedEnd, _now(), CreditsStart());
        _library.SavePlayState(Current.FileId, state);
        _lastCheckpoint = _now();
        _log.Line($"player page: {why} at {MediaText.Clock(Position)}" + (Duration is { } d ? $" of {MediaText.Clock(d)}" : "") +
                  $": resume {(state.ResumeSeconds is { } r ? MediaText.Clock(TimeSpan.FromSeconds(r)) : "none")}, {(state.Watched ? "watched" : "not watched")}");
    }

    /// <summary>Where the open file's end credits start, from its chapter names (the last credits
    /// chapter), or null.</summary>
    private TimeSpan? CreditsStart() =>
        _player is { } p ? IntroChapters.Find(p.NamedChapters, Duration).LastOrDefault(s => s.Kind == SkipKind.Credits)?.Start : null;

    // ---- per-file memory and the language defaults ----

    /// <summary>
    /// The file's remembered choices (or none), and its offsets and speed set before it loads:
    /// mpv keeps audio-delay and sub-delay from the file before, so a file without memory is put
    /// back to 0. Speed is only set when one was kept (as before, the next episode keeps the speed).
    /// </summary>
    private void LoadMemory()
    {
        _tracksApplied = false;
        _dismissedSkip = null;
        _autoSkipFrom = null;
        _autoSkipTo = null;
        _autoSkipHandled.Clear();
        ResetSubtitlesForFile();
        FileSettings? kept = null;
        if (Preferences.RememberPerFile && !Current.IsExtra && !Current.IsRemote && FileMemory is { } store)
        {
            try { kept = store.GetFileSettings(Current.FileId); }
            catch (Exception ex) { _log.Warn($"player page: the file's kept settings could not be read ({ex.Message}); the defaults"); }
        }
        _memory = _savedMemory = kept ?? FileSettings.None;
        if (kept is not null)
            _log.Line($"player page: kept for this file: sound {kept.AudioTrack?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}, subtitles " +
                      $"{(kept.SubtitleChosen ? kept.SubtitleTrack?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "off" : "-")}, sync {OffsetName(kept.AudioDelayMs)}, timing {OffsetName(kept.SubtitleDelayMs)}" +
                      (kept.Speed is { } sp ? $", speed {SpeedName(sp)}" : ""));
        if (_player is not { } p) return;
        var audio = TimeSpan.FromMilliseconds(_memory.AudioDelayMs);
        var subs = TimeSpan.FromMilliseconds(_memory.SubtitleDelayMs);
        if (p.AudioDelay != audio) p.SetAudioDelay(audio);
        if (p.SubtitleDelay != subs) p.SetSubtitleDelay(subs);
        if (_memory.Speed is { } speed && Math.Abs(p.Speed - speed) > 0.001) p.SetSpeed(speed);
    }

    /// <summary>
    /// Once the file's tracks are known (it is playing): the kept tracks, else the language
    /// settings (TrackChoice). Only once per file, so a choice made in the panel is never undone.
    /// </summary>
    private void ApplyTracks()
    {
        if (_tracksApplied || _player is not { State: PlayerState.Playing or PlayerState.Paused } p) return;
        var audioTracks = p.AudioTracks;
        var subtitleTracks = p.SubtitleTracks;
        if (audioTracks.Count + subtitleTracks.Count == 0) return;
        if (WaitForServerSubtitles(p)) return; // the server's subtitle files first: chosen from the list that has them
        if (AddKeptSubtitles(p)) return; // chosen from mpv's next track list, which has them
        _tracksApplied = true;
        var kept = Preferences.RememberPerFile ? _memory : null;
        string from = kept is { AudioTrack: not null } or { SubtitleChosen: true } ? "kept for this file" : "the language settings";
        var audioLanguage = audioTracks.FirstOrDefault(t => t.IsSelected)?.Language;
        if (TrackChoice.Audio(audioTracks, kept, Preferences.AudioLanguage) is { } a)
        {
            audioLanguage = audioTracks.First(t => t.Id == a).Language;
            _log.Line($"player page: sound {audioTracks.First(t => t.Id == a).Label}, from {from}");
            p.SelectAudio(a);
        }
        if (TrackChoice.Subtitle(subtitleTracks, kept, Preferences.SubtitleLanguage, audioLanguage) is { } s)
        {
            _log.Line($"player page: subtitles {(s.TrackId is { } id ? subtitleTracks.First(t => t.Id == id).Label : "off")}, from {from}");
            p.SelectSubtitle(s.TrackId);
        }
        AutoFetchSubtitles(subtitleTracks);
    }

    /// <summary>Writes the file's choices when they changed (never for a trailer, nor with
    /// RememberTracksPerFile off).</summary>
    private void SaveMemory()
    {
        if (!Preferences.RememberPerFile || Current.IsExtra || Current.IsRemote || FileMemory is not { } store || _memory == _savedMemory) return;
        try
        {
            store.SaveFileSettings(Current.FileId, _memory);
            _savedMemory = _memory;
        }
        catch (Exception ex) { _log.Warn($"player page: the file's settings could not be kept ({ex.Message})"); }
    }

    // ---- player events (any thread) ----

    private void OnState(object? sender, PlayerState state) => _post(() =>
    {
        if (Phase is PlayerPhase.Closed or PlayerPhase.Failed) return;
        bool wasPaused = IsPaused;
        IsPaused = state == PlayerState.Paused;
        if (state is PlayerState.Playing or PlayerState.Paused && Phase == PlayerPhase.Starting) Started();
        if (state is PlayerState.Playing or PlayerState.Paused) MatchRefreshRate();
        ApplyTracks();
        if (IsPaused && !wasPaused && _played) Save(reachedEnd: false, "paused");
        Raise();
    });

    // The file plays: the loading state gives way to the bar's own hold.
    private void Started()
    {
        Phase = PlayerPhase.Playing;
        if (Overlay == OverlayMode.Transport) Hold(_options.OverlayHold);
        PauseWhatWaits();
    }

    // Counts the files opened. A position read before the next episode opened can reach the
    // interface thread after it (posted, then run behind Open): it belongs to the file before and
    // is dropped. 2026-12-08 22:56:00: E7's 23:56 of 26:58 arrived after E8 opened, so the
    // first "paused" save wrote E7's place into E8 (on 12-01 it marked the next episode watched).
    private int _openCount;

    private void OnPosition(object? sender, (TimeSpan Position, TimeSpan? Duration) p)
    {
        int opened = System.Threading.Volatile.Read(ref _openCount);
        _post(() => OnPosition(opened, p));
    }

    private void OnPosition(int opened, (TimeSpan Position, TimeSpan? Duration) p)
    {
        if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || opened != _openCount) return;
        Position = p.Position;
        if (p.Duration is { } d) Duration = d;
        _played = true;
        if (Phase == PlayerPhase.Starting) Started();
        ReplayAt(Position);
        if (Preferences.SkipIntroAutomatically && SkipByItself()) return;
        int second = (int)Position.TotalSeconds;
        if (second != _lastShownSecond)
        {
            _lastShownSecond = second;
            Raise();
        }
    }

    private void OnBuffering(object? sender, int? fill)
    {
        int opened = System.Threading.Volatile.Read(ref _openCount);
        _post(() =>
        {
            if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || opened != _openCount || Buffering == fill) return;
            Buffering = fill;
            Raise();
        });
    }

    /// <summary>
    /// The file has sound tracks but none plays (mpv let it go, say when the sound device would not
    /// open): one is picked again, once per file, so a film never sits silent with nothing chosen.
    /// </summary>
    private void KeepSoundChosen()
    {
        if (!_tracksApplied || _soundRepicked || _player is not { State: PlayerState.Playing or PlayerState.Paused } p) return;
        var tracks = p.AudioTracks;
        if (tracks.Count == 0 || tracks.Any(t => t.IsSelected) || TrackChoice.Fallback(tracks) is not { } pick) return;
        _soundRepicked = true;
        _log.Warn($"player page: no sound track was playing; {pick.Label} chosen again");
        p.SelectAudio(pick.Id);
    }

    private bool _soundRepicked;

    private void OnTracks(object? sender, EventArgs e) => _post(() =>
    {
        if (Phase is PlayerPhase.Closed or PlayerPhase.Failed) return;
        ApplyTracks();
        KeepSoundChosen();
        if (Overlay == OverlayMode.Panel) RefreshItems(keepFocus: true);
        Raise();
    });

    /// <summary>A streamed file "ended" where stopping would not count as watched: its stream stopped, not the film.</summary>
    private bool StreamCutShort() =>
        Current.IsRemote && !Current.IsExtra && Duration is { TotalSeconds: > 0 }
        && !_rules.OnStopped(PlayState.None, Position, Duration, reachedEnd: false, _now(), CreditsStart()).Watched;

    private void OnEnded(object? sender, PlaybackEnded e) => _post(() =>
    {
        // Ignore the end of a file we moved away from ourselves (next episode, another quality, Back):
        // matched on what was opened, which for a converted stream is not the request's path, and
        // the same film at another quality has the same path as the one just left.
        if (Phase is PlayerPhase.Closed or PlayerPhase.Failed || !string.Equals(e.Path, _openedAddress ?? Current.Path, StringComparison.OrdinalIgnoreCase)) return;
        // A server's converted copy that would not open: the film itself plays on from there instead.
        if (e.Reason == EndReason.Error && _streamConverted && Streams is { } streams)
        {
            var at = e.Position > TimeSpan.Zero ? e.Position : Current.StartAt ?? TimeSpan.Zero;
            _log.Warn($"player page: the server's converted copy would not open ({e.Error}); playing the original from {MediaText.Clock(at)}");
            streams.Failed(Current, at);
            ShowToast("That quality didn't start. Playing the original.", Couch.Shell.Design.Controls.ToastKind.Error);
            OpenAgain(Current with { StartAt = at });
            return;
        }
        Position = e.Position;
        if (e.Duration is { } d) Duration = d;
        switch (e.Reason)
        {
            case EndReason.Error:
                // A calm notice: what happened in words, the file's name, Back. Its play state is left as it was.
                // mpv's code stays in the log (the player wrote it there); the screen has the sentence.
                string said = System.Text.RegularExpressions.Regex.Replace(e.Error ?? "The video player stopped while opening it.", @"\s*\(mpv error -?\d+\)$", "");
                Fail(new PlayerProblem("This file could not be played", said,

                    ["Other films and episodes still play. This one may need replacing at the PC."]) { Detail = Path.GetFileName(e.Path) });
                break;
            case EndReason.EndOfFile when StreamCutShort():
                // A server that stops sending looks to mpv like the end of the file: not watched, and
                // the next episode does not start. The place is kept.
                if (_played) Save(reachedEnd: false, "the stream stopped coming");
                Fail(new PlayerProblem("The connection was lost", "The server stopped sending this film or episode before its end. Your place is kept.",
                    ["Check that the server is on and connected, then play it again."]));
                break;
            case EndReason.EndOfFile:
                Save(reachedEnd: true, "played to the end");
                bool ask = AskingStillWatching;
                if (Next is { } next && (next.FilmId is not null || (_options.AutoPlayNext && !_upNextDismissed && !ask)))
                {
                    if (next.ShowId is not null) _endedQuietly++;
                    Open(next);
                }
                else
                {
                    if (ask && !_upNextDismissed && _options.AutoPlayNext)
                        _log.Line($"player page: still watching? nobody answered after {_endedQuietly + 1} episode(s) without a press; stopping here (AskStillWatchingAfterEpisodes)");
                    Leave();
                }
                break;
            default:
                if (_played) Save(reachedEnd: false, "stopped by the player");
                Phase = PlayerPhase.Closed;
                RestoreRefreshRate("the player stopped");
                Raise();
                Closed?.Invoke();
                break;
        }
    });

    // ---- time ----

    /// <summary>Called a few times a second by the page: ends a scrub that was let go, hides what has
    /// had its hold, saves checkpoints.</summary>
    public void Tick()
    {
        var now = _now();
        if (IsScrubbing && now - _lastSeek > _options.SeekRunWindow) CommitScrub();
        TickPreviewAndToast(now);
        if (Phase != PlayerPhase.Playing) return;
        TickCast(now);
        // Paused, the position stands still but the clock does not: "Ends at" moves on a minute at a time.
        if (Preferences.ShowEndTime && Overlay != OverlayMode.Hidden && EndsAtText is var ends && ends != _shownEndsAt)
        {
            _shownEndsAt = ends;
            Raise();
        }
        if (_hideAt is { } at && now >= at)
        {
            _hideAt = null;
            // While paused the title and position stay up; an open panel goes away.
            var to = IsPaused ? OverlayMode.Transport : OverlayMode.Hidden;
            if (Overlay != to)
            {
                Overlay = to;
                FocusOnTabs = true;
                Raise();
            }
        }
        if (_played && !IsPaused && now - _lastCheckpoint >= _options.CheckpointEvery && Position >= _rules.MinimumResume)
            Save(reachedEnd: false, "checkpoint");
    }

    // ---- input ----

    /// <summary>Every press goes here while the player is up. True when it was used (all but Guide
    /// and View are: the Guide button's menu and the quick menu, which open over a film too).</summary>
    public bool Handle(NavAction action)
    {
        if (action is NavAction.Guide or NavAction.View) return false;
        _lastPress = _now();
        _quietSince = _lastPress; // someone is awake: "Still watching?" counts again from here
        _endedQuietly = 0;
        switch (Phase)
        {
            case PlayerPhase.Closed:
                return true;
            case PlayerPhase.Failed:
                if (action is NavAction.Back or NavAction.Activate) { Sound?.Invoke(action == NavAction.Back ? UiSound.Back : UiSound.Select); Leave(); }
                return true;
        }

        if (SubtitleSearch is not null) return HandleSubtitleSearch(action);
        if (Overlay == OverlayMode.Panel) return HandlePanel(action);

        if (UpNextVisible && action is NavAction.Activate or NavAction.Back)
        {
            if (action == NavAction.Activate) { Sound?.Invoke(UiSound.Select); PlayNext(); }
            else { Sound?.Invoke(UiSound.Back); _upNextDismissed = true; _log.Line("player page: next episode turned down"); Raise(); }
            return true;
        }

        // Skip intro: A skips (the button is what A presses while it shows); B turns it down for this
        // chapter.
        if (ActiveSkip is { } skip && action is NavAction.Activate or NavAction.Back)
        {
            if (action == NavAction.Activate) { Sound?.Invoke(UiSound.Select); SkipChapter(skip); }
            else { Sound?.Invoke(UiSound.Back); _dismissedSkip = skip; _log.Line($"player page: {SkipName(skip.Kind).ToLowerInvariant()} turned down"); Raise(); }
            return true;
        }

        switch (action)
        {
            case NavAction.Left: Skip(-1); break;
            case NavAction.Right: Skip(1); break;
            case NavAction.PageUp: Jump(-1); break;
            case NavAction.PageDown: Jump(1); break;
            case NavAction.Activate: TogglePause(); break;
            case NavAction.Down or NavAction.Menu: OpenPanel(PanelTab.Info); break;
            case NavAction.X: OpenPanel(PanelTab.Subtitles); break;
            case NavAction.Y: WhatDidTheySay(); break;
            case NavAction.Up: ShowTransport(_options.OverlayHold); break;
            case NavAction.PreviousTab or NavAction.NextTab:
                // The TV's volume (ControlTvVolume); its toast comes over the film from the shell.
                if (Volume?.Invoke(action == NavAction.NextTab ? 1 : -1) != true) Sound?.Invoke(UiSound.Bump);
                break;
            case NavAction.Back:
                Sound?.Invoke(UiSound.Back);
                if (IsScrubbing)
                {
                    // B mid-scrub puts the playhead back where playback is.
                    IsScrubbing = false;
                    _seekRun = 0;
                    _log.Line($"player page: scrub to {MediaText.Clock(ScrubTarget)} cancelled; back to {MediaText.Clock(_scrubFrom)}");
                    _player?.Seek(_scrubFrom);
                    Position = _scrubFrom;
                    Raise();
                }
                else if (Overlay != OverlayMode.Hidden)
                {
                    Overlay = OverlayMode.Hidden;
                    _hideAt = null;
                    Raise();
                }
                else Leave();
                break;
        }
        return true;
    }

    // ---- skip and scrub ----

    private int _seekRun;
    private int _seekDirection;
    private DateTime _lastSeek;
    private DateTime _lastPreview;
    private TimeSpan _scrubFrom;

    /// <summary>The step for this press: SeekStep, growing to BigSeekStep and MaxSeekStep while the
    /// same direction is held.</summary>
    private TimeSpan RunStep(int direction)
    {
        var now = _now();
        _seekRun = direction == _seekDirection && now - _lastSeek <= _options.SeekRunWindow ? _seekRun + 1 : 0;
        _seekDirection = direction;
        _lastSeek = now;
        return _seekRun >= 2 * _options.SeekSpeedUpAfter ? _options.MaxSeekStep
            : _seekRun >= _options.SeekSpeedUpAfter ? _options.BigSeekStep
            : _options.SeekStep;
    }

    /// <summary>
    /// A press skips 10 s at once (an exact seek). Repeats of a held direction scrub: the playhead
    /// moves (faster the longer it is held), the video follows to keyframes at most every
    /// <see cref="PlayerOptions.ScrubPreviewEvery"/>, and the exact frame is sought once it is let go
    /// (<see cref="Tick"/>).
    /// </summary>
    private void Skip(int direction)
    {
        if (_player is null) return;
        var step = RunStep(direction);
        if (_seekRun == 0 && !IsScrubbing)
        {
            SeekBy(step * direction);
            return;
        }
        if (!IsScrubbing)
        {
            IsScrubbing = true;
            ScrubTarget = Position;
            _scrubFrom = Position;
            _log.Line($"player page: scrubbing {(direction > 0 ? "forward" : "back")} from {MediaText.Clock(Position)}");
        }
        ScrubTarget = Clamp(ScrubTarget + step * direction);
        var now = _now();
        bool follow = Strip is null || _options.ScrubVideoFollowsWithThumbnails;
        if (follow && _options.ScrubPreviewEvery > TimeSpan.Zero && now - _lastPreview >= _options.ScrubPreviewEvery)
        {
            _lastPreview = now;
            _player.Seek(ScrubTarget, exact: false);
        }
        ShowTransport(_options.SeekHold);
    }

    private void CommitScrub()
    {
        IsScrubbing = false;
        _seekRun = 0;
        if (_player is null) return;
        _log.Line($"player page: scrubbed to {MediaText.Clock(ScrubTarget)}");
        _player.Seek(ScrubTarget);
        Position = ScrubTarget;
        ShowTransport(_options.SeekHold);
    }

    /// <summary>LT / RT: the chapter before or after, else a tenth of the film. At either end: the
    /// bump.</summary>
    private void Jump(int direction)
    {
        if (_player is null) return;
        if (IsScrubbing) CommitScrub();
        TimeSpan? to;
        var chapters = _player.Chapters;
        if (chapters.Count > 1)
        {
            to = direction > 0
                ? chapters.Where(c => c > Position + TimeSpan.FromSeconds(1)).Cast<TimeSpan?>().FirstOrDefault()
                : chapters.Where(c => c <= Position - _options.ChapterRestartWithin).Cast<TimeSpan?>().LastOrDefault() ?? TimeSpan.Zero;
        }
        else if (Duration is { } d)
        {
            var raw = Position + d * _options.JumpFraction * direction;
            // Never jump into the end (that would end the film); back past the start is the start.
            to = direction > 0 && raw >= d ? null : Clamp(raw);
        }

        else to = null;

        if (to is not { } target || (direction < 0 && Position <= TimeSpan.FromSeconds(1)))
        {
            Sound?.Invoke(UiSound.Bump);
            ShowTransport(_options.SeekHold);
            return;
        }
        Sound?.Invoke(UiSound.Move);
        _log.Line($"player page: {(chapters.Count > 1 ? "chapter" : "jump")} {(direction > 0 ? "forward" : "back")} to {MediaText.Clock(target)}");
        _player.Seek(target);
        Position = target;
        if (chapters.Count > 1) ShowChapterPreview(target);
        ShowTransport(_options.SeekHold);
    }

    private TimeSpan Clamp(TimeSpan t)
    {
        if (t < TimeSpan.Zero) return TimeSpan.Zero;
        // A scrub stops a moment before the end so it never ends the film by itself.
        if (Duration is { } d && t > d - TimeSpan.FromSeconds(1)) return d - TimeSpan.FromSeconds(1) < TimeSpan.Zero ? TimeSpan.Zero : d - TimeSpan.FromSeconds(1);
        return t;
    }

    /// <summary>
    /// Pauses a playing film for a reason outside the player (the TV went to another app): the
    /// paused screen shows when the person comes back. Nothing when it is already paused or not playing.
    /// </summary>
    public void PauseFor(string why)
    {
        if (_player is not null && Phase == PlayerPhase.Starting)
        {
            _pauseWaits = why;
            _log.Line($"player page: {why}; the film is still loading and is paused once it starts");
            return;
        }
        if (_player is not null && Phase == PlayerPhase.Playing && HeldForRefresh && !_stayPaused)
        {
            // Paused already for the match, which would then have played it to nobody.
            _stayPaused = IsPaused = true;
            _log.Line($"player page: {why}; the film stays paused once the TV's rate is matched");
            Raise();
            return;
        }
        if (_player is null || Phase != PlayerPhase.Playing || IsPaused)
        {
            _log.Line($"player page: {why}; the film {(IsPaused ? "was already paused" : "is not playing")}, nothing to do");
            return;
        }
        if (IsScrubbing) CommitScrub();
        _player.Pause();
        IsPaused = true;
        Overlay = OverlayMode.Transport;
        _hideAt = null;
        _log.Line($"player page: {why}; the film paused at {MediaText.Clock(Position)}");
        Raise();
    }

    public void TogglePause()
    {
        if (_player is null) return;
        if (HoldPaused()) return;
        if (IsScrubbing) CommitScrub();
        Sound?.Invoke(UiSound.Select);
        PickUpAfterPause();
        _player.TogglePause();
        // The player confirms through StateChanged; show the result straight away.
        IsPaused = !IsPaused;
        _log.Line($"player page: {(IsPaused ? "pause" : "play")} at {MediaText.Clock(Position)}");
        if (IsPaused) { Overlay = OverlayMode.Transport; _hideAt = null; }
        else ShowTransport(_options.OverlayHold);
        Raise();
    }

    public void SeekBy(TimeSpan offset)
    {
        if (_player is null) return;
        _player.SeekBy(offset);
        Position = Clamp(Position + offset);
        ShowTransport(_options.SeekHold);
    }

    /// <summary>To the end of the intro or recap (the exact frame); for the credits, the next
    /// episode.</summary>
    private void SkipChapter(SkipSpan skip)
    {
        if (_player is null) return;
        _log.Line($"player page: {SkipName(skip.Kind).ToLowerInvariant()} (\"{skip.Title}\" {MediaText.Clock(skip.Start)} to {MediaText.Clock(skip.End)}) at {MediaText.Clock(Position)}");
        if (skip.Kind == SkipKind.Credits)
        {
            PlayNext();
            return;
        }
        _player.Seek(skip.End);
        Position = skip.End;
        Raise();
    }

    /// <summary>
    /// Skip intros by themselves (setting SkipIntroAutomatically): playing reached an intro or
    /// recap, so it is skipped with a quiet note; moved into by hand, it plays (AutoSkip). True
    /// when it skipped (the jump raises the change itself).
    /// </summary>
    private bool SkipByItself()
    {
        if (_autoSkipTo is { } to)
        {
            // From before the jump (mpv read it, then the seek): the step from it to the jump's end
            // would look like a move by hand, and an opening right after a recap would be left to play.
            if (Position < to - AutoSkip.ArrivedWithin) return false;
            _autoSkipTo = null;
        }
        var from = _autoSkipFrom;
        _autoSkipFrom = Position;
        if (Phase != PlayerPhase.Playing || _player is null || IsPaused) return false;
        var (step, span) = AutoSkip.Decide(SkipSpans, from, Position, _autoSkipHandled, IsScrubbing);
        if (span is null || step == AutoSkipStep.None) return false;
        _autoSkipHandled.Add(span);
        if (step == AutoSkipStep.LeaveIt)
        {
            _log.Line($"player page: {SkipName(span.Kind).ToLowerInvariant()} not done by itself: moved into by hand at {MediaText.Clock(Position)} (SkipIntroAutomatically)");
            return false;
        }
        _log.Line($"player page: skipping by itself (SkipIntroAutomatically)");
        SkipChapter(span);
        _autoSkipFrom = Position;
        _autoSkipTo = Position;
        ShowToast(AutoSkip.Note(span.Kind));
        return true;
    }

    public void PlayNext()
    {
        if (Next is not { } next || _player is null) return;
        if (_played) Save(reachedEnd: Duration is { } d && d - Position <= TimeSpan.FromSeconds(1), "moving to the next");
        Overlay = OverlayMode.Hidden;
        Open(next);
    }

    private void ShowTransport(TimeSpan hold)
    {
        if (Overlay == OverlayMode.Panel) { Hold(_options.PanelHold); Raise(); return; }
        Overlay = OverlayMode.Transport;
        if (!IsPaused) Hold(hold);
        Raise();
    }

    // A longer hold already running is kept (a skip right after opening does not cut the title short).
    private void Hold(TimeSpan hold)
    {
        // Options that paused the film stay until they are closed (the film waits for them).
        if (Overlay == OverlayMode.Panel && _pausedForPanel) { _hideAt = null; return; }
        var at = _now() + hold;
        if (Overlay == OverlayMode.Panel || _hideAt is null || at > _hideAt) _hideAt = at;
    }

    // ---- the panel (Down) ----

    private void OpenPanel(PanelTab tab)
    {
        if (IsScrubbing) CommitScrub();
        Sound?.Invoke(UiSound.Select);
        Overlay = OverlayMode.Panel;
        Tab = tab;
        FocusOnTabs = true;
        RefreshItems(keepFocus: false);
        _hideAt = null;
        // The film waits while its options are open (setting PlayerPauseForOptions); it plays on when
        // they close.
        PauseForPanel();
        Hold(_options.PanelHold);
        _log.Line($"player page: panel opened on {TabName(tab)}" + (_pausedForPanel ? $"; the film paused at {MediaText.Clock(Position)} while it is open (setting PlayerPauseForOptions)" : ""));
        Raise();
    }

    private bool _pausedForPanel;

    private void PauseForPanel()
    {
        _pausedForPanel = Preferences.PauseForOptions && Phase == PlayerPhase.Playing && _player is not null
            && (HeldForRefresh ? !_stayPaused : !IsPaused);
        if (_pausedForPanel) { _player!.Pause(); IsPaused = true; }
    }

    private void ClosePanel()
    {
        Adjusting = false;
        SaveMemory();
        // While the TV's rate is being matched, the match plays it.
        if (_pausedForPanel && IsPaused && Phase == PlayerPhase.Playing && _player is not null && !HeldForRefresh)
        {
            PickUpAfterPause();
            _player.Play();
            IsPaused = false;
            _log.Line($"player page: panel closed; the film plays on from {MediaText.Clock(Position)}");
        }
        _pausedForPanel = false;
        Overlay = IsPaused ? OverlayMode.Transport : OverlayMode.Hidden;
        FocusOnTabs = true;
        _hideAt = null;
        if (Overlay == OverlayMode.Transport && !IsPaused) Hold(_options.OverlayHold);
    }

    private bool HandlePanel(NavAction action)
    {
        if (Adjusting) return HandleAdjusting(action);
        if (action is NavAction.Back or NavAction.Menu)
        {
            Sound?.Invoke(UiSound.Back);
            ClosePanel();
            Raise();
            return true;
        }
        if (action is NavAction.PreviousTab or NavAction.NextTab) StepTab(action == NavAction.NextTab ? 1 : -1);
        else if (FocusOnTabs) HandleTabs(action);
        else HandleItems(action);
        // "Find subtitles" stays until it is closed, with the tab under it.
        if (Overlay == OverlayMode.Panel && SubtitleSearch is null) Hold(_options.PanelHold);
        Raise();
        return true;
    }

    /// <summary>Sync or Timing is held: Left and Right change it, and A or B lets it go.</summary>
    public bool Adjusting { get; private set; }

    private bool HandleAdjusting(NavAction action)
    {
        switch (action)
        {
            case NavAction.Left or NavAction.Right:
                Step(Items[FocusedItem].Kind, action == NavAction.Right ? 1 : -1);
                break;
            case NavAction.Activate or NavAction.Back:
                Sound?.Invoke(action == NavAction.Back ? UiSound.Back : UiSound.Select);
                Adjusting = false;
                break;
            default:
                Sound?.Invoke(UiSound.Bump);
                break;
        }
        Hold(_options.PanelHold);
        Raise();
        return true;
    }

    /// <summary>The tab beside this one: from its cards onto the other's (LB and RB), from the names along them.</summary>
    private void StepTab(int direction)
    {
        int to = Tabs.ToList().IndexOf(Tab) + direction;
        if (to < 0 || to >= Tabs.Count) { Sound?.Invoke(UiSound.Bump); return; }
        Sound?.Invoke(UiSound.Move);
        Tab = Tabs[to];
        RefreshItems(keepFocus: false);
        if (!FocusOnTabs) FocusedItem = StartingCard();
    }

    /// <summary>The card a tab starts on: the choice in use, else its first.</summary>
    private int StartingCard() =>
        Items.ToList().FindIndex(x => x.IsSelected && !x.IsHeading && !x.IsSwitch) is var chosen and >= 0 ? chosen : Math.Max(0, FirstFocusable());

    private void HandleTabs(NavAction action)
    {
        switch (action)
        {
            case NavAction.Left or NavAction.Right:
                StepTab(action == NavAction.Right ? 1 : -1);
                break;
            case NavAction.Down or NavAction.Activate:
                if (FirstFocusable() < 0) { Sound?.Invoke(UiSound.Bump); break; }
                Sound?.Invoke(UiSound.Move);
                FocusOnTabs = false;
                FocusedItem = StartingCard();
                break;
            case NavAction.Up:
                // Up from the tabs puts the panel away (tvOS: swipe up).
                Sound?.Invoke(UiSound.Back);
                ClosePanel();
                break;
            case NavAction.PageUp or NavAction.PageDown or NavAction.X or NavAction.Y:
                Sound?.Invoke(UiSound.Bump);
                break;
        }
    }

    private void HandleItems(NavAction action)
    {
        switch (action)
        {
            case NavAction.Up:
                Sound?.Invoke(UiSound.Move);
                FocusOnTabs = true;
                break;
            case NavAction.Left or NavAction.Right:
                int step = action == NavAction.Right ? 1 : -1;
                int to = FocusedItem + step;
                while (to >= 0 && to < Items.Count && Items[to].IsHeading) to += step;
                if (to < 0 || to >= Items.Count) { Sound?.Invoke(UiSound.Bump); break; }
                Sound?.Invoke(UiSound.Move);
                FocusedItem = to;
                break;
            case NavAction.Activate when Items[FocusedItem].IsStepper:
                Sound?.Invoke(UiSound.Select);
                Adjusting = true;
                break;
            case NavAction.Activate when Items[FocusedItem].Kind == PanelItemKind.FindSubtitles:
                OpenSubtitleSearch();
                break;
            case NavAction.Activate when Items[FocusedItem].Kind == PanelItemKind.WhatDidTheySay:
                // The panel goes away so the line can be read again under it.
                ClosePanel();
                WhatDidTheySay();
                break;
            case NavAction.Activate when Items[FocusedItem] is { Kind: PanelItemKind.Episode, EpisodeNumber: { } number }:
                JumpToEpisode(number);
                break;
            case NavAction.Activate when Items[FocusedItem].IsSwitch:
                Sound?.Invoke(UiSound.Select);
                if (Items[FocusedItem].Kind == PanelItemKind.VoiceBoost) ToggleVoiceBoost();
                else if (Items[FocusedItem].Kind == PanelItemKind.UpmixStereo) ToggleUpmixStereo();
                else ToggleNightMode();
                break;
            case NavAction.Activate:
                Sound?.Invoke(UiSound.Select);
                var chosen = Items[FocusedItem];
                Choose(chosen);
                // Checked at once; the player's own track list confirms it a moment later (TracksChanged).
                Items = Items.Select(x => x.Kind == chosen.Kind ? x with { IsSelected = ReferenceEquals(x, chosen) } : x).ToList();
                break;

            default:
                Sound?.Invoke(UiSound.Bump);
                break;
        }
    }

    private int FirstFocusable() => Items.ToList().FindIndex(x => !x.IsHeading);

    private void RefreshItems(bool keepFocus)
    {
        int keep = FocusedItem;
        Items = BuildItems(Tab);
        FocusedItem = keepFocus && keep < Items.Count && !Items[keep].IsHeading ? keep : Math.Max(0, FirstFocusable());
        if (Items.Count == 0 || FirstFocusable() < 0) FocusOnTabs = true;
        Adjusting &= !FocusOnTabs && Items[FocusedItem].IsStepper;
    }

    /// <summary>
    /// The cards of a tab, in tvOS's words: the sound tracks, then Sync, Voice boost and Night mode;
    /// subtitles Off and the tracks, then "What did they say?", Timing and Find subtitles, then Size;
    /// the speeds.
    /// </summary>
    public List<PanelItem> BuildItems(PanelTab tab)
    {
        var list = new List<PanelItem>();
        switch (tab)
        {
            case PanelTab.Audio:
                if (_player is null) break;
                foreach (var t in _player.AudioTracks) list.Add(new(PanelItemKind.Audio, t.Label, t.IsSelected, t.Id));
                if (list.Count == 0) break;
                int sync = Ms(_player.AudioDelay);
                list.Add(new(PanelItemKind.AudioSync, "Sync", false, Value: OffsetName(sync)) { Milliseconds = sync, StartsGroup = true });
                // Sound bitstreamed to a receiver is never decoded here, so neither switch reaches it: said
                // on both.
                string? bypassed = _player.SoundPassedThrough ? PassedThroughNote : null;
                list.Add(new(PanelItemKind.VoiceBoost, "Voice boost", _player.VoiceBoost, Value: bypassed));
                list.Add(new(PanelItemKind.NightMode, "Night mode", _player.NightMode, Value: bypassed));
                // Stereo on every speaker, only where surround speakers are set up.
                if (_player.CanUpmixStereo)
                    list.Add(new(PanelItemKind.UpmixStereo, UpmixLabel, _player.UpmixStereo,
                        Value: bypassed ?? (_player.TrackIsSurround ? SurroundTrackNote : null)));
                break;
            case PanelTab.Subtitles:
                if (_player is null) break;
                var subs = _player.SubtitleTracks;
                list.Add(new(PanelItemKind.Subtitle, "Off", subs.All(t => !t.IsSelected)));
                foreach (var t in subs) list.Add(new(PanelItemKind.Subtitle, t.Label, t.IsSelected, t.Id));
                list.Add(new(PanelItemKind.WhatDidTheySay, ReplayWords.Label, false, Value: ReplayWords.PanelValue) { StartsGroup = true });
                if (subs.Count > 0)
                {
                    int timing = Ms(_player.SubtitleDelay);
                    list.Add(new(PanelItemKind.SubtitleTiming, "Timing", false, Value: OffsetName(timing)) { Milliseconds = timing });
                }
                if (FindSubtitlesItem() is { } find) list.Add(find);
                list.Add(new(PanelItemKind.Heading, "Size", false));
                foreach (var size in new[] { "small", "medium", "large" })
                    list.Add(new(PanelItemKind.SubtitleSize, SizeName(size), string.Equals(SubtitleSize, size, StringComparison.OrdinalIgnoreCase), Value: size));
                break;
            case PanelTab.Episodes:
                var episodes = SeasonEpisodes();
                if (episodes.Count == 0) break;
                list.Add(new(PanelItemKind.Heading, MediaText.SeasonName(Current.Season), false));
                foreach (var e in episodes)
                {
                    // An episode in the same file as the one playing (S01E01E02) is playing too.
                    bool playing = e.Number == Current.Episode || e.FileId == Current.FileId;
                    list.Add(new(PanelItemKind.Episode, MediaText.EpisodeHeading(e), playing) { EpisodeNumber = e.Number, Detail = playing ? null : EpisodeDetail(e.State) });
                }
                break;
            case PanelTab.Quality:
                if (Streams is not { } streams) break;
                string chosen = streams.Chosen(Current);
                foreach (var q in streams.Choices(Current)) list.Add(new(PanelItemKind.Quality, q.Label, q.Id == chosen, Value: q.Id));
                break;
            case PanelTab.Speed:
                double now = _player?.Speed ?? 1;
                foreach (var s in _options.Speeds)
                    list.Add(new(PanelItemKind.Speed, SpeedName(s), Math.Abs(s - now) < 0.001, Value: s.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                break;
        }
        return list;
    }

    // ---- Episodes (setting EpisodesInPlayerPanel) ----

    /// <summary>The playing season's episodes that have a file, in order; none for a film, a trailer
    /// or with the setting off.</summary>
    private IReadOnlyList<EpisodeItem> SeasonEpisodes()
    {
        if (!Preferences.EpisodesInPanel || Current.IsExtra || Current.ShowId is not { } id) return [];
        try
        {
            return _library.Show(id)?.Seasons.FirstOrDefault(x => x.Number == Current.Season)?.Episodes
                .Where(e => e.FileId is not null && e.Path is not null).OrderBy(e => e.Number).ToList() ?? [];
        }
        catch (Exception ex)
        {
            _log.Warn($"player page: the season's episodes could not be read ({ex.Message}); no Episodes tab");
            return [];
        }
    }

    /// <summary>An Episodes line's right end: "42 min left" when stopped part-way, "Watched", or
    /// nothing.</summary>
    public static string? EpisodeDetail(PlayState state) =>
        MediaText.Left(state) ?? (state.Watched ? "Watched" : null);

    /// <summary>
    /// A on an Episodes line: that episode plays from where it was stopped (as the show's page
    /// plays it), after this one's place is saved. Up next and Still watching? are worked out
    /// again from it (Open; the press already counts as someone awake). The one playing just
    /// closes the panel, and so does one in the same file (a multi-episode file, S01E01E02):
    /// opening that file again had mpv end the one playing, an end with the same path, which
    /// closed the player.
    /// </summary>
    private void JumpToEpisode(int number)
    {
        if (number == Current.Episode || (Current.ShowId is { } sid && _library.Show(sid)?.Episode(Current.Season, number) is { FileId: { } f } && f == Current.FileId))
        {
            Sound?.Invoke(UiSound.Select);
            ClosePanel();
            return;
        }
        if (_player is null || Current.ShowId is not { } id || _library.Show(id) is not { } show
            || show.Episode(Current.Season, number) is not { FileId: not null, Path: not null } e)
        {
            Sound?.Invoke(UiSound.Bump);
            return;
        }
        Sound?.Invoke(UiSound.Select);
        if (_played) Save(reachedEnd: false, "moving to another episode");
        _log.Line($"player page: Episodes -> {MediaText.EpisodeLine(e)} (setting EpisodesInPlayerPanel)");
        // The new file plays (the player's open plays it), whatever paused this one.
        _pausedForPanel = false;
        IsPaused = false;
        FocusOnTabs = true;
        Open(PlayRequest.ForEpisode(show, e, _rules.ResumeAt(e.State)));
    }

    // ---- Pick up a few seconds earlier (setting ResumeAFewSecondsEarlier) ----

    /// <summary>About to play on after a pause: after a long one (LeadIn.LongPause), back a few
    /// seconds first.</summary>
    private void PickUpAfterPause()
    {
        if (!Preferences.PickUpEarlier || !IsPaused || _player is null || Phase != PlayerPhase.Playing || IsScrubbing) return;
        var away = _now() - _pausedSinceUtc;
        if (LeadIn.AfterPause(away, Position) is not { } to) return;
        _log.Line($"player page: paused for {MediaText.Length(away)}; playing on from {MediaText.Clock(to)}, {LeadIn.Back.TotalSeconds:0} s before {MediaText.Clock(Position)} (setting ResumeAFewSecondsEarlier)");
        _player.Seek(to);
        Position = to;
    }

    private void Choose(PanelItem item)
    {
        if (_player is null) return;
        switch (item.Kind)
        {
            case PanelItemKind.Audio when item.TrackId is { } id:
                _player.SelectAudio(id);
                _memory = _memory with { AudioTrack = id, AudioLanguage = _player.AudioTracks.FirstOrDefault(t => t.Id == id)?.Language };
                break;
            case PanelItemKind.Subtitle:
                CancelReplay("subtitles chosen in the panel");
                _player.SelectSubtitle(item.TrackId);
                _memory = _memory with
                {
                    SubtitleChosen = true, SubtitleTrack = item.TrackId,
                    SubtitleLanguage = item.TrackId is { } sid ? _player.SubtitleTracks.FirstOrDefault(t => t.Id == sid)?.Language : null,
                };
                break;
            case PanelItemKind.SubtitleSize when item.Value is { } size:
                SubtitleSize = size;
                _player.SetSubtitleSize(size);
                SaveSubtitleSize?.Invoke(size);
                break;
            case PanelItemKind.Quality when item.Value is { } id && Streams is { } streams && streams.Chosen(Current) != id:
                streams.Choose(id);
                _log.Line($"player page: quality {item.Label} from {MediaText.Clock(Position)}");
                // The same film again from here, at the new quality.
                if (_played) Save(reachedEnd: false, "changing quality");
                _pausedForPanel = false;
                IsPaused = false;
                OpenAgain(Current with { StartAt = Position });
                break;
            case PanelItemKind.Speed when double.TryParse(item.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double speed):
                _player.SetSpeed(speed);
                _memory = _memory with { Speed = Math.Abs(speed - 1) < 0.001 ? null : speed };
                break;
        }
        _log.Line($"player page: {TabName(Tab)} -> {item.Label}");
    }

    private static int Ms(TimeSpan t) => (int)Math.Round(t.TotalMilliseconds);

    /// <summary>
    /// Sync (sound) or Timing (subtitles) one <see cref="PlayerOptions.OffsetStep"/> later
    /// (Right) or earlier (Left), applied at once; past the limit, the bump. Held, the
    /// controller's repeat moves it on.
    /// </summary>
    private void Step(PanelItemKind kind, int direction)
    {
        if (_player is null) return;
        bool audio = kind == PanelItemKind.AudioSync;
        int step = Ms(_options.OffsetStep);
        int limit = Ms(audio ? _options.AudioOffsetLimit : _options.SubtitleOffsetLimit);
        int now = Ms(audio ? _player.AudioDelay : _player.SubtitleDelay);
        // On the step grid (a value kept from elsewhere may be off it), inside the limit.
        int next = Math.Clamp((int)Math.Round((double)now / step) * step + direction * step, -limit, limit);
        if (next == now)
        {
            Sound?.Invoke(UiSound.Bump);
            return;
        }
        Sound?.Invoke(UiSound.Move);
        if (audio)
        {
            _player.SetAudioDelay(TimeSpan.FromMilliseconds(next));
            _memory = _memory with { AudioDelayMs = next };
        }
        else
        {
            _player.SetSubtitleDelay(TimeSpan.FromMilliseconds(next));
            _memory = _memory with { SubtitleDelayMs = next };
        }
        RefreshItems(keepFocus: true);
    }

    /// <summary>
    /// The note on Voice boost and Night mode while the track goes to a receiver as it is (Dolby
    /// or DTS bitstreamed): the receiver decodes it, so the PC cannot change it.
    /// </summary>
    public const string PassedThroughNote = "Not with receiver sound";

    /// <summary>The Audio tab's upmix switch (setting SurroundUpmixFilms).</summary>
    public const string UpmixLabel = "Stereo on all speakers";

    /// <summary>Beside it while a 5.1 or 7.1 track plays: that one is on every speaker already, as mixed.</summary>
    public const string SurroundTrackNote = "This track is surround already";

    /// <summary>Voice boost on or off at once; kept as the VoiceBoost setting for the next film.</summary>
    private void ToggleVoiceBoost()
    {
        if (_player is null) return;
        bool on = !_player.VoiceBoost;
        if (_player.SetVoiceBoost(on))
        {
            Preferences = Preferences with { VoiceBoost = on };
            SaveVoiceBoost?.Invoke(on);
            _log.Line($"player page: voice boost {(on ? "on" : "off")}" + (_player.SoundPassedThrough ? " (the track goes to the receiver as it is, so it applies once a decoded track plays)" : ""));
        }
        else Sound?.Invoke(UiSound.Error);
        RefreshItems(keepFocus: true);
    }

    /// <summary>Stereo on all speakers on or off at once; kept as the SurroundUpmixFilms setting for the next film.</summary>
    private void ToggleUpmixStereo()
    {
        if (_player is null) return;
        bool on = !_player.UpmixStereo;
        if (_player.SetUpmixStereo(on))
        {
            Preferences = Preferences with { UpmixStereo = on };
            SaveUpmixStereo?.Invoke(on);
            _log.Line($"player page: stereo on all speakers {(on ? "on" : "off")}" + (_player.TrackIsSurround ? " (this track is surround, so it plays as mixed either way)" : ""));
        }
        else Sound?.Invoke(UiSound.Error);
        RefreshItems(keepFocus: true);
    }

    /// <summary>Night mode on or off at once; kept as the NightMode setting for the next film.</summary>
    private void ToggleNightMode()
    {
        if (_player is null) return;
        bool on = !_player.NightMode;
        if (_player.SetNightMode(on))
        {
            Preferences = Preferences with { NightMode = on };
            SaveNightMode?.Invoke(on);
            _log.Line($"player page: night mode {(on ? "on" : "off")}");
        }
        else Sound?.Invoke(UiSound.Error);
        RefreshItems(keepFocus: true);
    }

    private Couch.Media.Playback.SubtitleLift _subtitlesLifted;

    private void Raise()
    {
        // Subtitles stand above the bar, or the menu, while it shows (PlayerOptions.LiftSubtitlesOverBar).
        var lift = !_options.LiftSubtitlesOverBar || Phase != PlayerPhase.Playing || Overlay == OverlayMode.Hidden ? Couch.Media.Playback.SubtitleLift.None
            : Overlay == OverlayMode.Panel ? Couch.Media.Playback.SubtitleLift.OverMenu : Couch.Media.Playback.SubtitleLift.OverBar;
        if (lift != _subtitlesLifted && _player is { } p)
        {
            _subtitlesLifted = lift;
            p.LiftSubtitles(lift);
        }
        Changed?.Invoke();
    }
}
