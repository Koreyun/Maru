namespace Couch.Core.Audio;

/// <summary>Spotify's own app on this PC: the player Music controls (Windows' side in Platform.Windows, a fake in tests).</summary>
public interface ISpotifyApp
{
    bool Installed { get; }
    bool Running { get; }

    /// <summary>Starts it minimized, so it never comes over the screen; false when it could not be started.</summary>
    bool Start();
}
