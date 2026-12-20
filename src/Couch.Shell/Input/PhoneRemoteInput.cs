using Couch.Core.Remote;

namespace Couch.Shell.Input;

/// <summary>What one phone-remote press becomes in the shell.</summary>
public enum RemoteStepKind
{
    /// <summary>Nothing here (play/pause outside the player): ignored, as a controller has no such button.</summary>
    Nothing,

    /// <summary>A controller press: the NavAction, through the same path as the pad (the quick menu or the router).</summary>
    Press,

    /// <summary>Backspace in the search or keyboard field on screen (the on-screen keyboard's own delete).</summary>
    Erase,

    /// <summary>"Back to the desk?": the main menu's own question; nothing happens until it is answered.</summary>
    AskDesk,

    /// <summary>The TV's own volume (RemoteStep.Volume): the quick menu's TvVolumeRequest path, only when it applies.</summary>
    TvVolume,
}

public readonly record struct RemoteStep(RemoteStepKind Kind, NavAction Action = default, Couch.Core.Audio.TvVolumeKey Volume = default)
{
    public static readonly RemoteStep Nothing = new(RemoteStepKind.Nothing);
}

/// <summary>
/// The phone remote's buttons in the shell. Every press is a
/// controller press: the same NavAction GamepadNavigator makes for the same button, sent down the
/// same path (ShellHost.PressFromRemote), so the remote can do exactly what the controller does
/// and nothing more. The player's buttons (play or pause, 10 s back and ahead) are A, Left and
/// Right while a film is on screen, where those are what the pad's buttons do; elsewhere they
/// do nothing rather than move focus by surprise.
/// </summary>
public static class PhoneRemoteInput
{
    /// <summary>The step for a button; <paramref name="inPlayer"/>: the player is the page on top.</summary>
    public static RemoteStep Map(RemoteButton button, bool inPlayer) => button switch
    {
        RemoteButton.Up => Press(NavAction.Up),
        RemoteButton.Down => Press(NavAction.Down),
        RemoteButton.Left => Press(NavAction.Left),
        RemoteButton.Right => Press(NavAction.Right),
        RemoteButton.A => Press(NavAction.Activate),
        RemoteButton.B => Press(NavAction.Back),
        RemoteButton.X => Press(NavAction.X),
        RemoteButton.Y => Press(NavAction.Y),
        RemoteButton.Menu => Press(NavAction.Menu),
        RemoteButton.View => Press(NavAction.View),
        RemoteButton.PlayPause => inPlayer ? Press(NavAction.Activate) : RemoteStep.Nothing,
        RemoteButton.Back10 => inPlayer ? Press(NavAction.Left) : RemoteStep.Nothing,
        RemoteButton.Forward10 => inPlayer ? Press(NavAction.Right) : RemoteStep.Nothing,
        RemoteButton.Erase => new RemoteStep(RemoteStepKind.Erase),
        RemoteButton.Desk => new RemoteStep(RemoteStepKind.AskDesk),
        RemoteButton.VolumeUp => new RemoteStep(RemoteStepKind.TvVolume, Volume: Couch.Core.Audio.TvVolumeKey.Up),
        RemoteButton.VolumeDown => new RemoteStep(RemoteStepKind.TvVolume, Volume: Couch.Core.Audio.TvVolumeKey.Down),
        RemoteButton.Mute => new RemoteStep(RemoteStepKind.TvVolume, Volume: Couch.Core.Audio.TvVolumeKey.Mute),
        _ => RemoteStep.Nothing,
    };

    /// <summary>The step for a button's name from the pipe; Nothing for a name this shell does not know.</summary>
    public static RemoteStep Map(string name, bool inPlayer) =>
        RemoteButtons.Parse(name) is { } b ? Map(b, inPlayer) : RemoteStep.Nothing;

    private static RemoteStep Press(NavAction a) => new(RemoteStepKind.Press, a);
}
