using System;

namespace Couch.Shell.Input;

/// <summary>What the router drives: the focused page. The Avalonia version is Host.NavigationFrame.</summary>
public interface INavigationSurface
{
    /// <summary>Moves focus one step; false when nothing lies that way.</summary>
    bool MoveFocus(NavAction direction);

    /// <summary>Presses the focused control; false when nothing is focused or it cannot be pressed.</summary>
    bool ActivateFocused();

    /// <summary>Goes back one page (or closes the open menu); false on the first page.</summary>
    bool GoBack();

    /// <summary>
    /// Offers the action to the page (or open menu) on top first (see <see cref="INavActionHandler"/>);
    /// true when it used it. The router asks exactly once per action; nothing else asks.
    /// </summary>
    bool OfferToPage(NavAction action) => false;

    /// <summary>LT/RT: about a screen's worth up or down in the list or grid; false at the edge.</summary>
    bool PageFocus(NavAction direction) => false;

    /// <summary>Right stick: scrolls long text without moving focus; false when there is nothing to scroll.</summary>
    bool ScrollText(NavAction direction) => false;

    /// <summary>A move went nowhere (an edge): the bump look, sound and optional rumble.</summary>
    void Bump(NavAction direction) { }
}

/// <summary>
/// The single place where an action becomes behaviour, so the controller and the keyboard can
/// never disagree. The page on top always has the first say; what it leaves follows the one
/// button model. The host fills in the hooks.
/// </summary>
public sealed class InputRouter(INavigationSurface surface)
{
    /// <summary>A tap of Menu (Start): the quick menu, as View.</summary>
    public event Action? MenuRequested;

    /// <summary>Guide: not reported by XInput; nothing yet.</summary>
    public event Action? GuideRequested;

    /// <summary>Y: Search.</summary>
    public event Action? SearchRequested;

    /// <summary>A tap of View: the quick menu.</summary>
    public event Action? ViewRequested;

    /// <summary>X: the options for the focused item; false when it has none.</summary>
    public Func<bool>? Options { get; set; }

    /// <summary>LB (-1) and RB (+1): the next top tab; false when there is none that way.</summary>
    public Func<int, bool>? Tab { get; set; }

    /// <summary>B on the first page (Home): "Back to the desk?".</summary>
    public Func<bool>? BackOnFirstPage { get; set; }

    /// <summary>
    /// B on the first page with focus away from where the page starts: back to its start first
    /// (tvOS: Menu deep in the rows returns to the top), so only B at the top asks to leave.
    /// True when focus moved.
    /// </summary>
    public Func<bool>? BackToStart { get; set; }

    /// <summary>When the last press went through any router (Environment.TickCount64): the scrub thumbnail maker's idle clock.</summary>
    public static long LastInputTick { get; private set; } = Environment.TickCount64;

    /// <summary>True when the action did something (the caller marks the key handled).</summary>
    public bool Handle(NavAction action)
    {
        LastInputTick = Environment.TickCount64;
        // Focus ticks (Move) only while a press that moves it is handled: focus the shell puts
        // somewhere itself (a page's first focus, a list filled again) is silent, however late it
        // lands. LB/RB has its own one click, A its Select.
        using var _ = Design.Controls.CouchSounds.ForPress(moves: action.IsDirection() || action is NavAction.PageUp or NavAction.PageDown or NavAction.Back);
        return Act(action);
    }

    private bool Act(NavAction action)
    {
        if (surface.OfferToPage(action)) return true;
        switch (action)
        {
            case NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right:
                if (surface.MoveFocus(action)) return true;
                surface.Bump(action);
                return false;
            case NavAction.Activate:
                return surface.ActivateFocused();
            case NavAction.Back:
                return surface.GoBack() || (BackToStart?.Invoke() ?? false) || (BackOnFirstPage?.Invoke() ?? false);
            case NavAction.Menu:
                return Raise(MenuRequested);
            case NavAction.Guide:
                return Raise(GuideRequested);
            case NavAction.X:
                return Options?.Invoke() ?? false;
            case NavAction.Y:
                return Raise(SearchRequested);
            case NavAction.PreviousTab or NavAction.NextTab:
                return Tab?.Invoke(action == NavAction.NextTab ? 1 : -1) ?? false;
            case NavAction.PageUp or NavAction.PageDown:
                if (surface.PageFocus(action)) return true;
                surface.Bump(action == NavAction.PageUp ? NavAction.Up : NavAction.Down);
                return false;
            case NavAction.View:
                return Raise(ViewRequested);
            case NavAction.ScrollUp or NavAction.ScrollDown:
                return surface.ScrollText(action);
            default:
                return false;
        }
    }

    private static bool Raise(Action? handler)
    {
        handler?.Invoke();
        return handler is not null;
    }
}
