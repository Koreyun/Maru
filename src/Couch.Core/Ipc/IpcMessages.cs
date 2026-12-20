namespace Couch.Core.Ipc;

// What the agent and the shell say to each other over the local pipe (ROADMAP: "the agent
// says 'show yourself', the shell says 'a game started' or 'the user chose Exit'").
//
// On the wire every message is one JSON object with a "type" field naming the record below,
// for example {"type":"GameStarted","gameId":"steam:1145360"}. Adding a message or a field
// does not need a new protocol version: a side that does not know a type ignores it (and logs
// it), and unknown fields are skipped. Bump IpcProtocol.Version only when a message changes
// meaning or a field is removed or renamed.

/// <summary>Every message on the pipe.</summary>
public abstract record IpcMessage;

// ---- the handshake (always first, client to agent) ----

/// <summary>
/// The shell's first message: who it is and which protocol it speaks. Query: only asking (an
/// update asks whether a session is on and how the tray was started); the agent answers
/// Welcome and Status and closes the link, and the shell's own link is left as it is.
/// </summary>
public sealed record Hello(int Version, string App, int ProcessId, bool Query = false) : IpcMessage;

/// <summary>The agent accepted the connection.</summary>
public sealed record Welcome(int Version, string AgentVersion) : IpcMessage;

/// <summary>The agent refused the connection (for example a different protocol version) and closes it.</summary>
public sealed record Reject(string Reason) : IpcMessage;

// ---- keeping the link alive (either side) ----

public sealed record Ping(long Id) : IpcMessage;

public sealed record Pong(long Id) : IpcMessage;

// ---- agent to shell ----

/// <summary>Come to the front: couch mode started or the user asked for the shell.</summary>
public sealed record ShowYourself : IpcMessage;

/// <summary>Get out of the way (stay running).</summary>
public sealed record Hide : IpcMessage;

/// <summary>
/// What the agent is doing. Sent after Welcome and in answer to StatusRequest. Args: the
/// command line the agent was started with (["tray", "--live"]), so an update can start it
/// again the same way; null from an agent older than 0.1.1.
/// </summary>
public sealed record Status(bool InCouch, bool Live, string Frontend, IReadOnlyList<string>? Args = null) : IpcMessage;

/// <summary>
/// The quick menu chord (or Guide) was pressed: show the quick menu over whatever is in front,
/// or close it when it is open. The agent watches the controller in the background, so this
/// works while a game has the focus (see Couch.Core.QuickMenu.QuickMenuChord).
/// </summary>
public sealed record ShowQuickMenu : IpcMessage;

/// <summary>Come to the front on this page (a ShellRoutes name, such as "settings"): the tray's Settings item.</summary>
public sealed record ShowPage(string Route) : IpcMessage;

/// <summary>
/// Agent to shell: open this game or film straight away (Ondol, the TV's home screen, asked: Core
/// Link/OndolLink). Kind is game, film or episode; Id is the game's id or the media file's id.
/// </summary>
public sealed record OpenItem(string Kind, string Id) : IpcMessage;

/// <summary>Mouse mode turned on or off (the shortcut, the quick menu, or by itself): the quick menu says which.</summary>
public sealed record MouseModeChanged(bool On) : IpcMessage;

/// <summary>The FPS counter on or off, chosen in the quick menu (Couch.Core.Performance); Why is for the log.</summary>
public sealed record ToggleFpsCounter(string Why) : IpcMessage;

/// <summary>The FPS counter turned on or off: the quick menu says which.</summary>
public sealed record FpsCounterChanged(bool On) : IpcMessage;

/// <summary>
/// The answer to <see cref="NowPlayingRequest"/> (and after a <see cref="MediaControl"/>): what
/// plays on the PC, or null when nothing does (the quick menu then shows no Now playing).
/// </summary>
public sealed record NowPlayingStatus(Couch.Core.Audio.NowPlaying? Now) : IpcMessage;

/// <summary>The answer to <see cref="CoverForGame"/>: the loading screen is on screen (Shown), or there is none (not in couch mode).</summary>
public sealed record GameCovered(string GameId, bool Shown) : IpcMessage;

// ---- shell to agent ----

public sealed record StatusRequest : IpcMessage;

/// <summary>
/// The shell launched a game. Again: it runs already and this tells a new link about it (the
/// agent then leaves the music alone for a web app: what plays by now is the app's own sound).
/// </summary>
public sealed record GameStarted(string GameId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Again = false) : IpcMessage;

/// <summary>The game the shell launched has ended (its process, not its window).</summary>
public sealed record GameEnded(string GameId) : IpcMessage;

/// <summary>
/// The shell's video player opened or closed. The agent's desk-return rule (keyboard or mouse
/// with the controller off) waits while it is open and a little after (PlayerActivity).
/// </summary>
public sealed record PlayerChanged(bool Open) : IpcMessage;

/// <summary>
/// The shell is about to step aside for a game that has not come to the front: bring the
/// loading screen up over it first (this wording over the game's frosted art and logo; either
/// file may be null), then answer <see cref="GameCovered"/>. The shell steps aside only after
/// the answer, so the desk never shows in between.
/// </summary>
public sealed record CoverForGame(string GameId, string Text, string? ArtFile, string? LogoFile) : IpcMessage;

/// <summary>The shell has stepped aside: the loading screen goes back to covering by itself (it stays up while the desk would show).</summary>
public sealed record ReleaseGameCover(string GameId) : IpcMessage;

/// <summary>Mouse mode on or off, chosen in the quick menu (Couch.Core.Input.MouseModeState); Why is for the log.</summary>
public sealed record ToggleMouseMode(string Why) : IpcMessage;

/// <summary>
/// The quick menu is open: what plays on the PC (the agent reads Windows' media sessions and
/// answers <see cref="NowPlayingStatus"/>). Shown is the session the menu shows already: it stays,
/// paused or not, while it exists. Why is for the log.
/// </summary>
public sealed record NowPlayingRequest(string Why, string? Shown = null) : IpcMessage;

/// <summary>A music button in the quick menu: Action is a Couch.Core.Audio.MediaActions name, for the session the shell was shown.</summary>
public sealed record MediaControl(string SessionId, string Action) : IpcMessage;

/// <summary>The person pressed a button on the Music page: App's music ("Spotify") is theirs, so the music pause leaves it as they choose.</summary>
public sealed record MusicTaken(string App) : IpcMessage;

/// <summary>The user chose Exit in the shell's menu: leave couch mode and close the shell.</summary>
public sealed record UserChoseExit : IpcMessage;

/// <summary>The user chose "Exit to desk": leave couch mode and put the desk back.</summary>
public sealed record UserChoseDesk : IpcMessage;

/// <summary>
/// Install and restart chosen on the TV, the update downloaded: the agent leaves couch mode, applies
/// it, and the new version comes back to the TV (Couch.Core.Install.CouchAfterUpdate).
/// </summary>
public sealed record UpdateFromCouch : IpcMessage;

/// <summary>
/// The power menu or the sleep timer (Couch.Core.Power): Action is a PowerActions name ("sleep",
/// "shutdown", "restart", "tv-off", "everything-off"); Why is for the log. The agent puts the desk
/// back first (PowerControl), so the shell may close on the way.
/// </summary>
public sealed record PowerRequest(string Action, string Why) : IpcMessage;

/// <summary>
/// A volume button for the TV's own volume: Key is "up", "down"
/// or "mute" (Couch.Core.Audio.TvVolumeKeys); one message per press, held buttons included. The
/// agent throttles and coalesces them (TvVolumeThrottle) and presses the TV's keys, or only logs
/// them in a dry run. The shell sends it only when TvVolumeRule says the sound goes to the TV.
/// </summary>
public sealed record TvVolumeRequest(string Key, string Why) : IpcMessage;

/// <summary>
/// The shell caught a crash: what went wrong in one line, and the
/// crash report's file. Fatal: it is ending now (the agent's ShellExitRule decides what follows
/// once its process has gone); otherwise it shows its crash screen and the person chooses.
/// </summary>
public sealed record ShellCrashed(string Summary, string? ReportFile, bool Fatal) : IpcMessage;

// ---- the phone remote ----

/// <summary>
/// Agent to shell: the phone remote pressed a button (a Couch.Core.Remote.RemoteButtons name,
/// "up", "play-pause"). The shell turns it into the controller's own NavAction
/// (Couch.Shell.Input.PhoneRemoteInput); a name it does not know is ignored.
/// </summary>
public sealed record RemotePress(string Button) : IpcMessage;

/// <summary>
/// Agent to shell: the TV left the PC's input for something of its own (the remote's Home button
/// brought Ondol up, Ondol's link said so). A film playing pauses: nobody is watching it.
/// </summary>
public sealed record TvLeftPc(string Why) : IpcMessage;

/// <summary>Agent to shell: text from the phone, typed into the search or keyboard field on screen (nothing else takes it).</summary>
public sealed record RemoteText(string Text) : IpcMessage;

/// <summary>Agent to shell: a phone has paired (its short name, never its token): the pairing dialog closes and says so.</summary>
public sealed record RemotePaired(string PhoneName) : IpcMessage;

/// <summary>Shell to agent: Pair a phone was chosen; answer <see cref="RemotePairingCode"/> with a new one-time code.</summary>
public sealed record RemotePairingRequest : IpcMessage;

/// <summary>
/// Agent to shell: the page's address and a new six-digit code that works until ExpiresUtc; or,
/// when the remote cannot pair now (it is off, no network, the port is taken), Problem in plain words.
/// </summary>
public sealed record RemotePairingCode(string? Url, string? Code, DateTime? ExpiresUtc, string? Problem = null) : IpcMessage;

/// <summary>Shell to agent: the pairing dialog closed; its code stops working at once.</summary>
public sealed record RemotePairingEnd : IpcMessage;

/// <summary>
/// Shell to agent: whether the TV's own volume applies now (ShellTvVolume: ControlTvVolume on,
/// couch mode, sound straight to the TV), so the phone remote shows its volume buttons only then,
/// as the quick menu does. Sent when couch mode changes and whenever the answer changes.
/// </summary>
public sealed record RemoteVolumeAvailable(bool OnTv) : IpcMessage;

/// <summary>A message whose type this build does not know. Never sent; only received.</summary>
public sealed record UnknownMessage(string Type) : IpcMessage;

public static class IpcProtocol
{
    /// <summary>The protocol version both sides must speak. See the note at the top of this file.</summary>
    public const int Version = 1;
}
