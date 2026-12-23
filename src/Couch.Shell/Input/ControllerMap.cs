using System.Collections.Generic;
using Couch.Shell.Design.Controls;

namespace Couch.Shell.Input;

/// <summary>One line of the button model: a button and what it does, everywhere and where it differs.</summary>
public sealed record ControllerLine(string Button, HintButton? Glyph, string Everywhere, string Exceptions = "");

/// <summary>
/// The controller's one button model, as people read it: the gallery's Controller page, the
/// About page's Controls section and docs/DESIGN-SYSTEM.md all show this list, so they agree
/// with each other and with GamepadNavigator and InputRouter (a test checks the list).
/// </summary>
public static class ControllerMap
{
    public static readonly IReadOnlyList<ControllerLine> All =
    [
        new("Left stick, D-pad", null, "Move. Hold to repeat, faster on a long hold. At an edge: a small bump, no wrap",
            "Keyboard: wraps within a row. Player: left/right skip 10 s, held they scrub; down opens Info, Audio, Subtitles, Speed"),
        new("A", HintButton.A, "Select or confirm", "Keyboard: type the key. Player: play/pause"),
        new("B", HintButton.B, "Back, or close the menu. Home: asks “Exit to desktop?” (Stay is focused)",
            "Keyboard: delete. Player: close what is open, then leave (where it stopped is kept)"),
        new("X", HintButton.X, "Options for the focused item: Play, Details, Add to favourites, Hide, Mark as watched",
            "Keyboard: space. Player: subtitles"),
        new("Y", HintButton.Y, "Search", "Player: “What did they say?” (back 10 s with subtitles)"),
        new("Menu (Start)", HintButton.Menu, "The main menu: Home, Games, Surprise me, Watch, Music, Settings, Power, Exit to desktop",
            "Keyboard: Done. Player: Info, Audio, Subtitles, Speed"),
        new("View", HintButton.View, "Tap: the quick menu", "Hold View + Start: the quick menu over a game"),
        new("LB, RB", HintButton.LB, "The top tabs: Home, Games, Watch, Music (when it is on), Search, Settings",
            "Player: the TV's volume down and up, held to repeat (with Control the TV's volume on)"),
        new("LT, RT", HintButton.LT, "A page up or down in grids and long lists", "Keyboard: move the caret. Player: the chapter before or after (a tenth without chapters)"),

        new("Right stick", null, "Scroll long text and details"),
    ];
}
