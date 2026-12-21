using Avalonia.Input;
using Couch.Shell.Host;
using Couch.Shell.Input;

namespace Couch.Tests.Shell;

public class PageStackTests
{
    [Fact]
    public void Back_returns_to_the_previous_page_with_its_focus()
    {
        var stack = new PageStack<string>();
        var changes = new List<(string Page, bool Forward, object? Focus)>();
        stack.Changed += (p, f, focus) => changes.Add((p, f, focus));

        stack.Push("home");
        stack.RememberFocus("tile 3");
        stack.Push("details");
        Assert.Equal("details", stack.Current);
        Assert.True(stack.Back());

        Assert.Equal("home", stack.Current);
        Assert.Equal([("home", true, null), ("details", true, null), ("home", false, (object?)"tile 3")], changes);
    }

    [Fact]
    public void Back_on_the_first_page_does_nothing()
    {
        var stack = new PageStack<string>();
        Assert.False(stack.Back());
        stack.Push("home");
        Assert.False(stack.CanGoBack);
        Assert.False(stack.Back());
        Assert.Equal("home", stack.Current);
    }

    [Fact]
    public void BackToRoot_skips_every_page_in_between()
    {
        var stack = new PageStack<string>();
        stack.Push("home");
        stack.Push("a");
        stack.Push("b");
        Assert.True(stack.BackToRoot());
        Assert.Equal("home", stack.Current);
        Assert.Equal(1, stack.Count);
    }
}

public class PageStackRemoveTests
{
    [Fact]
    public void A_starting_page_left_under_another_page_is_taken_out_and_Back_skips_it()
    {
        // Bug hunt 2026-11-17: the tray's Settings opened over "Starting X" while a game ran; when
        // the game ended the starting page stayed in the stack, and B from Settings landed on it.
        var stack = new PageStack<string>();
        stack.Push("home");
        stack.Push("starting");
        stack.Push("settings");
        int changes = 0;
        stack.Changed += (_, _, _) => changes++;

        Assert.True(stack.RemoveBelowTop("starting"));
        Assert.Equal(0, changes); // the top stays as it is
        Assert.Equal("settings", stack.Current);
        Assert.True(stack.Back());
        Assert.Equal("home", stack.Current);
    }

    [Fact]
    public void The_top_and_the_first_page_are_not_removed_from_under()
    {
        var stack = new PageStack<string>();
        stack.Push("home");
        stack.Push("starting");
        Assert.False(stack.RemoveBelowTop("starting"));
        Assert.False(stack.RemoveBelowTop("home"));
        Assert.False(stack.RemoveBelowTop("nowhere"));
        Assert.Equal(["home", "starting"], stack.All);
    }
}

public class InputRouterTests
{
    private sealed class FakeSurface : INavigationSurface
    {
        public List<string> Calls { get; } = [];
        public bool Result { get; set; } = true;
        public bool MoveFocus(NavAction d) { Calls.Add("move " + d); return Result; }
        public bool ActivateFocused() { Calls.Add("activate"); return Result; }
        public bool GoBack() { Calls.Add("back"); return Result; }
    }

    [Fact]
    public void Each_action_reaches_the_right_place()
    {
        var surface = new FakeSurface();
        var router = new InputRouter(surface);
        int menu = 0, guide = 0;
        router.MenuRequested += () => menu++;
        router.GuideRequested += () => guide++;

        foreach (var a in Enum.GetValues<NavAction>()) router.Handle(a);

        Assert.Equal(["move Up", "move Down", "move Left", "move Right", "activate", "back"], surface.Calls);
        Assert.Equal(1, menu);
        Assert.Equal(1, guide);
    }

    [Fact]
    public void The_result_says_whether_anything_happened()
    {
        var surface = new FakeSurface { Result = false };
        var router = new InputRouter(surface);
        Assert.False(router.Handle(NavAction.Back));
        Assert.False(router.Handle(NavAction.Menu)); // nobody listening yet
    }
}

public class KeyMapTests
{
    [Theory]
    [InlineData(Key.Up, NavAction.Up)]
    [InlineData(Key.Down, NavAction.Down)]
    [InlineData(Key.Left, NavAction.Left)]
    [InlineData(Key.Right, NavAction.Right)]
    [InlineData(Key.Enter, NavAction.Activate)]
    [InlineData(Key.Escape, NavAction.Back)]
    [InlineData(Key.Apps, NavAction.Menu)]
    [InlineData(Key.F2, NavAction.X)]      // a keyboard on the couch reaches Options
    [InlineData(Key.F3, NavAction.View)]   // and the quick menu (TV checks 2026-11-19)
    [InlineData(Key.F1, NavAction.Menu)]   // and the main menu without a context-menu key
    [InlineData(Key.Tab, NavAction.NextTab)]
    public void Keys_map_to_the_same_actions_as_the_controller(Key key, NavAction action)
    {
        Assert.Equal(action, KeyMap.Map(key));
    }

    [Fact]
    public void Shift_and_Tab_goes_to_the_tab_before_and_other_held_keys_are_not_ours()
    {
        Assert.Equal(NavAction.PreviousTab, KeyMap.Map(Key.Tab, KeyModifiers.Shift));
        Assert.Equal(NavAction.NextTab, KeyMap.Map(Key.Tab, KeyModifiers.None));
        Assert.Null(KeyMap.Map(Key.Tab, KeyModifiers.Control));
        Assert.Null(KeyMap.Map(Key.Up, KeyModifiers.Shift));
    }

    [Fact]
    public void Other_keys_are_left_alone()
    {
        Assert.Null(KeyMap.Map(Key.A));
        Assert.Null(KeyMap.Map(Key.F5));
    }
}

public class PageFirstInputTests
{
    /// <summary>A page that takes some presses itself, counting every offer.</summary>
    private sealed class CountingPage(params NavAction[] takes) : INavActionHandler
    {
        public List<NavAction> Offers { get; } = [];
        public bool HandleAction(NavAction action) { Offers.Add(action); return takes.Contains(action); }
    }

    /// <summary>The surface as NavigationFrame is: the page on top is offered the action, then focus moves.</summary>
    private sealed class Surface(INavActionHandler page) : INavigationSurface
    {
        public List<string> Calls { get; } = [];
        public bool MoveFocus(NavAction d) { Calls.Add("move " + d); return true; }
        public bool ActivateFocused() { Calls.Add("activate"); return true; }
        public bool GoBack() { Calls.Add("back"); return true; }
        public bool OfferToPage(NavAction action) => page.HandleAction(action);
    }

    [Fact]
    public void The_page_is_asked_exactly_once_and_what_it_takes_goes_no_further()
    {
        // Like the player: the D-pad seeks, Back still leaves.
        var page = new CountingPage(NavAction.Left, NavAction.Right, NavAction.Activate);
        var surface = new Surface(page);
        var router = new InputRouter(surface);

        Assert.True(router.Handle(NavAction.Left));
        Assert.True(router.Handle(NavAction.Activate));
        Assert.True(router.Handle(NavAction.Back));

        Assert.Equal([NavAction.Left, NavAction.Activate, NavAction.Back], page.Offers);
        Assert.Equal(["back"], surface.Calls);
    }

    [Fact]
    public void Pages_that_took_presses_their_own_way_now_use_the_one_interface()
    {
        Type[] pages =
        [
            typeof(Couch.Shell.Pages.Media.PlayerPage), typeof(Couch.Shell.Controls.Keyboard.KeyboardPage),
            typeof(Couch.Shell.Pages.Search.SearchPage),
        ];
        // The show page no longer takes a button of its own: the watched mark moved to X options.
        Assert.All(pages, t => Assert.True(typeof(INavActionHandler).IsAssignableFrom(t), t.Name));
        Assert.Null(typeof(InputRouter).Assembly.GetType("Couch.Shell.Input.IPageActions"));
        Assert.True(typeof(INavigationSurface).IsAssignableFrom(typeof(NavigationFrame)));
    }
}
