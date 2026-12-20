namespace Couch.Core.Settings;

// Package P3: the player's language defaults,
// night mode, Skip intro and the per-file memory. Read each time a film opens, so a change
// applies to the next film without a restart.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The sound language a film opens in when nothing was chosen for it before; "auto" keeps the
    /// file's own default track. ISO 639-2 codes, as mpv reports tracks.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Sound language", "The language films and shows start in, when they have it.",
        Choices = ["auto|As the file says", "eng|English", "fra|French", "deu|German", "spa|Spanish", "ita|Italian", "jpn|Japanese", "kor|Korean"])]
    public string PreferredAudioLanguage { get; init; } = "eng";

    /// <summary>
    /// The subtitles a film opens with when nothing was chosen for it before: a language, "none"
    /// (off, but a forced track in the sound's language still shows), or "auto" (the file's own
    /// default, as before this setting).
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Subtitle language", "The subtitles films and shows start with. Off still shows lines in another language.",
        Choices = ["auto|As the file says", "none|Off", "eng|English", "fra|French", "deu|German", "spa|Spanish", "ita|Italian", "jpn|Japanese", "kor|Korean"])]
    public string PreferredSubtitleLanguage { get; init; } = "auto";

    /// <summary>
    /// Night mode: loud moments quieter and quiet dialogue louder (an audio compressor in the
    /// player, MpvPlayerOptions.NightModeFilter). Also switched from the player's Audio tab,
    /// which saves it here. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Night mode", "Loud moments quieter and dialogue clearer, for late films. Also in the player's Audio tab.")]
    public bool NightMode { get; init; }

    /// <summary>
    /// Voice boost: dialogue louder against music and effects (Couch.Core.Audio.VoiceBoost: the
    /// centre channel lifted on surround tracks, the width narrowed on stereo ones, a presence
    /// lift on all). Also switched from the player's Audio tab, which saves it here. Works with
    /// Night mode. Off by default. Sound passed through to a receiver is not changed by it.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Voice boost", "Dialogue louder against music and effects. Also in the player's Audio tab.")]
    public bool VoiceBoost { get; init; }

    /// <summary>
    /// Stereo (and mono) films and episodes, local or from Plex, on every speaker through the
    /// surround router's upmix (SurroundUpmixStyle; Core SpectralUpmix), the sound played earlier by
    /// the upmix's delay so lips stay in step (2026-12-20). Also switched from the player's
    /// Audio tab, which saves it here. Does nothing while SurroundAuto is off; 5.1 tracks already
    /// play on every speaker as mixed.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Upmix stereo films", "Stereo films and shows on every speaker: voices from the centre, the room from the surrounds. Also in the player's Audio tab.", Tier = SettingTier.More)]
    public bool SurroundUpmixFilms { get; init; } = true;

    /// <summary>
    /// Intros, recaps and credits in chapters named so (IntroChapters): "off", "offer" (a Skip
    /// intro button, the default) or "auto" (an intro or recap is skipped as playing reaches it,
    /// with a quiet "Skipped intro" note, Couch.Media.Playback.AutoSkip, as Plex's "Skip intro
    /// automatically" does; credits are never skipped by themselves). Replaced the two switches
    /// SkipIntro and SkipIntroAutomatically (2026-12-20); SettingsLoader reads them from an older
    /// settings.json.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Skip intros", "Offer a button to skip openings, recaps and credits, or skip openings and recaps by themselves.",
        Choices = ["off|Off", "offer|Offer to skip", "auto|Skip automatically"])]
    public string SkipIntros { get; init; } = "offer";

    /// <summary>Offer "Skip intro" (SkipIntros is not "off").</summary>
    public bool SkipIntro => !string.Equals(SkipIntros, "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>Skip an intro or recap by itself (SkipIntros is "auto").</summary>
    public bool SkipIntroAutomatically => string.Equals(SkipIntros, "auto", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A film or episode stopped (or skipped on) in its end credits counts as watched, though it
    /// is short of 90 %. Only a credits chapter in the second
    /// half of the file counts. A bug fix, on by default; a named setting so it can be switched
    /// off if a file's chapters mark something wrongly as credits.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Credits count as watched", "Stopping or skipping on in the end credits marks it watched, as reaching the end does.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool CountCreditsAsWatched { get; init; } = true;

    /// <summary>
    /// Watch's rows, search and Home hold the films and shows of every Plex server the account is
    /// signed in to, beside the media folders' (Couch.Shell Pages/Plex/CombinedMediaLibrary). A
    /// title in both shows once, as the file on this PC. Off: Plex only behind its server tiles.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Plex in Watch", "Films and shows from your Plex servers appear in Watch beside your own.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool PlexInWatch { get; init; } = true;

    /// <summary>
    /// When an episode's chapters mark no intro, find its opening by the sound it shares with the
    /// other episodes of its season (Couch.Media.Intros). The start of each episode's sound is read
    /// once in the background by a second, silent video player (the season playing first, the rest
    /// while nothing happens, never during a game) and kept in the cache folder's "intros" folder.
    /// Off by default: a release that leaves an opening unmarked often does so on
    /// purpose (story over the song), so only the file's own chapters count unless this is on.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Find intros", "When an episode doesn't mark its opening, find it by comparing the sound of the season's episodes. Done in the background, never during a game.", Tier = SettingTier.More)]
    public bool FindIntros { get; init; }

    /// <summary>
    /// "Still watching?" (Couch.Media StillWatchingRule): after this many episodes in a row with no
    /// press (or 90 quiet minutes), the next one is offered instead of started, and playback
    /// stops after the episode playing unless someone answers. 0: episodes always run on.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Ask if you're still watching", "After this many episodes in a row without a press, ask before playing the next one. 0: never ask.", Min = 0, Max = 10, Unit = "episodes")]
    public int AskStillWatchingAfterEpisodes { get; init; } = 3;

    /// <summary>Remember the sound and subtitle tracks, sync, timing and speed chosen for each file
    /// (FileSettings).</summary>
    [SettingInfo(SettingGroup.Watching, "Remember player choices", "Keep the sound, subtitles, sync and speed you chose for each film and episode.", Tier = SettingTier.More)]
    public bool RememberTracksPerFile { get; init; } = true;

    /// <summary>
    /// The player's controls (the bar, the panel, Up next, Skip intro) drawn by the video player
    /// itself, inside the picture (mpv's overlay-add). Off: the old way, a see-through window over
    /// the video, which full-screen video on the TV covered. If drawing inside the video fails, the
    /// player falls back to the window by itself
    /// and logs it.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Player controls inside the video", "Workaround: the video player draws the bar and panel itself, so they show over full-screen and HDR video. Off: a window over the video.", Workaround = true, Tier = SettingTier.Tester)]
    public bool PlayerOverlayInVideo { get; init; } = true;

    /// <summary>
    /// The video's window waits out of sight at the screen's full size (VideoStage) instead of
    /// hidden. Hidden, Avalonia kept it at 1 x 1 pixel, and as each film started that one pixel
    /// was stretched over the screen until mpv drew at full size: a white flash of 20 to 130 ms.
    /// Off: hidden, as in rc.5.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Video ready at full size", "Workaround: the video waits out of sight at full size, so a film starts without a white flash. Off: the video's window is hidden until the film plays.", Workaround = true, Tier = SettingTier.Tester)]
    public bool PlayerVideoReadyAtFullSize { get; init; } = true;

    /// <summary>
    /// Scrub thumbnails ("trickplay"): a strip of small pictures per film, made by a second,
    /// silent video player in the background (the film playing first, the rest of the library
    /// while nothing happens, never during a game) and shown above the playhead while scrubbing.
    /// Kept in the cache folder's "trickplay" folder (%LOCALAPPDATA%, Maru, cache, trickplay).
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Scrub thumbnails", "Show a small picture of the film above the playhead while you scrub. Made in the background, never during a game.", Tier = SettingTier.More)]
    public bool Trickplay { get; init; } = true;

    /// <summary>One scrub thumbnail every this many seconds of film (a new value applies to strips
    /// made after it).</summary>
    [SettingInfo(SettingGroup.Watching, "Scrub thumbnail every", "How far apart the scrub thumbnails are. Closer is finer and takes more disk space.", Min = 2, Max = 60, Unit = "s", Tier = SettingTier.More)]
    public int TrickplayIntervalSeconds { get; init; } = 10;

    /// <summary>The scrub thumbnails' disk budget; past it the strips used longest ago are removed.</summary>
    [SettingInfo(SettingGroup.Watching, "Scrub thumbnails disk space", "The most disk space the scrub thumbnails may take. The films watched longest ago lose theirs first.", Min = 100, Max = 20000, Step = 100, Unit = "MB", Tier = SettingTier.More)]
    public int TrickplayDiskBudgetMb { get; init; } = 2000;

    /// <summary>
    /// The quick menu (View) over a playing film: the film pauses, its last picture is shown by
    /// the shell under the menu, and the video's own window steps out of sight, so the menu's
    /// window is composed over the shell's like anywhere else. Over full-screen video another
    /// window is not seen. Off: the menu opens over the video as it is.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Pause the film for the quick menu", "Workaround: the quick menu pauses a playing film and shows its last picture under the menu, so the menu is seen over full-screen video.", Workaround = true, Tier = SettingTier.Tester)]
    public bool PlayerPauseForQuickMenu { get; init; } = true;

    /// <summary>
    /// The film's own options (Down: Info, Audio, Subtitles, Speed) pause a playing film while they
    /// are open, and it plays on when they close. Off: it plays on under them.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Pause for the film's options", "A playing film pauses while its options (Info, Audio, Subtitles, Speed) are open, and plays on when they close.", Tier = SettingTier.More)]
    public bool PlayerPauseForOptions { get; init; } = true;

    /// <summary>
    /// An "Episodes" tab in the player's options (Down) while an episode plays: the season's
    /// episodes, A jumps to one from where it was stopped, as the Apple TV app's Down panel and
    /// Netflix's episode list do. Up next and Still watching? follow the jump. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Episodes in the player", "While an episode plays, its options (Down) get an Episodes tab with the season's episodes to jump to.", Tier = SettingTier.More)]
    public bool EpisodesInPlayerPanel { get; init; }

    /// <summary>
    /// After time away, the last line is heard again: a film or episode resumed from where it was
    /// stopped starts a few seconds earlier, and play after a long pause steps back first
    /// (Couch.Media.Playback.LeadIn), as Netflix and Prime Video do. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Pick up a few seconds earlier", "Resuming a film or episode, or playing after a pause of 5 minutes or more, goes back 5 seconds so the last line is heard again.", Tier = SettingTier.More)]
    public bool ResumeAFewSecondsEarlier { get; init; }

    /// <summary>
    /// On a show's page, an episode not watched or started yet shows a blurred still and no
    /// synopsis (Couch.Media.Browse.Spoilers), as Plex's Hide spoilers does. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Hide spoilers", "On a show's page, episodes you have not watched yet show a blurred picture and no summary.", Tier = SettingTier.More)]
    public bool HideSpoilers { get; init; }

    /// <summary>
    /// "Shuffle" in a show's options (X): a random episode, then another one not yet played in
    /// this run as Up next (Couch.Media.Playback.ShuffleEpisodes), as Plex's and Netflix's
    /// Shuffle Play do. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Shuffle a show", "A show's options (X) get Shuffle: episodes play in a random order, each once, from the start.", Tier = SettingTier.More)]
    public bool ShuffleShows { get; init; }

    /// <summary>
    /// While a film or episode plays, the processor does not boost and may idle down (the active
    /// power plan's boost mode off and its lowest state lowered, Couch.Core.Power.QuietPlayback),
    /// so the fans stay slower. Only ceilings in Windows' own plan: fans, BIOS and thermal
    /// protection are untouched. The plan's own values come back when the player closes, and on
    /// the next start after a crash.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Quiet playback", "While a film or show plays, the processor runs at its base speed instead of boosting, so the PC stays cooler and quieter. Your power plan comes back as it was when the film stops.", Tier = SettingTier.More)]
    public bool QuietPlayback { get; init; } = true;

    /// <summary>
    /// The processor's lowest state while quiet playback is on (PROCTHROTTLEMIN). A plan that
    /// already goes lower is left lower. 100: the lowest state is not changed.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Quiet playback lowest processor state", "While a film plays, how far the processor may slow down when it has little to do. Lower is quieter. 100 leaves your power plan's own value.", Min = 0, Max = 100, Step = 5, Unit = "%", Tier = SettingTier.More)]
    public int QuietPlaybackLowestProcessorPercent { get; init; } = 5;
}
