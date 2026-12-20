namespace Couch.Shell.Input;

/// <summary>
/// What the user asked for, whatever the device: controller, keyboard or (later) remote.
/// The one button model: the page on top gets the first
/// say through INavActionHandler; what it leaves is done the same way on every screen.
/// </summary>
public enum NavAction
{
    Up,
    Down,
    Left,
    Right,

    /// <summary>A on the controller, Enter on the keyboard: select or confirm.</summary>
    Activate,

    /// <summary>B on the controller, Escape on the keyboard: back or close. On Home it asks "Back to the desk?".</summary>
    Back,

    /// <summary>Start (Menu): the main menu overlay. In the player: its controls. On the keyboard page: Done.</summary>
    Menu,

    /// <summary>The Guide (Xbox) button. Placeholder: XInput does not report it.</summary>
    Guide,

    /// <summary>X: the options menu for the focused item. On the keyboard: space. In the player: audio and subtitles.</summary>
    X,

    /// <summary>Y: Search. On the keyboard: close it. On an episode: mark watched. In the player: "What did they say?".</summary>
    Y,

    /// <summary>LB: the previous top tab (Home, Games, Watch, Search, Settings).</summary>
    PreviousTab,

    /// <summary>RB: the next top tab.</summary>
    NextTab,

    /// <summary>LT: a page up in grids and long lists. On the keyboard: caret left.</summary>
    PageUp,

    /// <summary>RT: a page down. On the keyboard: caret right.</summary>
    PageDown,

    /// <summary>A tap of View (the two-squares button): the quick menu.</summary>
    View,

    /// <summary>Right stick up: scroll long text (details, descriptions) without moving focus.</summary>
    ScrollUp,

    /// <summary>Right stick down.</summary>
    ScrollDown,
}

/// <summary>
/// A page where LB and RB repeat while held (GamepadNavigator.ShouldersRepeat): the player,
/// where they are the TV's volume down and up.
/// </summary>
public interface IRepeatsShoulders { }

public static class NavActions
{
    public static bool IsDirection(this NavAction a) => a is NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right;

    /// <summary>Actions that repeat while held (directions, the triggers, the right stick).</summary>
    public static bool Repeats(this NavAction a) => a.IsDirection() || a is NavAction.PageUp or NavAction.PageDown or NavAction.ScrollUp or NavAction.ScrollDown;
}
