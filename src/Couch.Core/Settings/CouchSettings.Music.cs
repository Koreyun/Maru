namespace Couch.Core.Settings;

// Music follows you, the part that needs no
// account: what plays on the PC pauses for a game or a film and plays again after (Core
// Audio/MusicPause). Read when the pause happens, so a change applies at once.
public sealed partial class CouchSettings
{
    /// <summary>
    /// Pause music (Spotify, a browser, any app in Windows' media list) while a game or a film
    /// started from Maru plays, and play exactly that again afterwards. Never starts anything that
    /// was not playing. On by default.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Pause music while you play", "Music playing on the PC pauses when a game or film starts and carries on after. Nothing else is started.")]
    public bool PauseMusicForPlay { get; init; } = true;
}
