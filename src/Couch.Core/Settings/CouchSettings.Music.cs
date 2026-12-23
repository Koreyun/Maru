namespace Couch.Core.Settings;

// Music follows you, the part that needs no
// account: what plays on the PC pauses for a game or a film and plays again after (Core
// Audio/MusicPause). Read when the pause happens, so a change applies at once.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The Music tab, Spotify's playlists and albums (Pages/Music), and Spotify's page in Settings. Off
    /// unless switched on; SettingsLoader keeps it for someone who used it before it was a setting.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Music tab", "Your Spotify playlists, albums and search in a tab of their own. It needs Spotify Premium: once this is on, sign in under Spotify, further down in Settings.")]
    public bool MusicTab { get; init; }

    /// <summary>
    /// Pause music (Spotify, a browser, any app in Windows' media list) while a game or a film
    /// started from Maru plays, and play exactly that again afterwards. Never starts anything that
    /// was not playing. On by default.
    /// </summary>
    [SettingInfo(SettingGroup.Sound, "Pause music while you play", "Music playing on the PC pauses when a game or film starts and carries on after. Nothing else is started.")]
    public bool PauseMusicForPlay { get; init; } = true;
}
