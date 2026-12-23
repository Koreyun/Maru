using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Core.Ipc;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.QuickMenu;
using Serilog;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The shell as the controller sees it, without a screen: a NavigationFrame in a headless
/// window, the one InputRouter, and the ShellController's shell-wide buttons, on a fake host.
/// Every press runs the queued work and a few frames afterwards, as the real shell would.
/// </summary>
internal sealed class ShellUi : IShellNavigator, IDisposable
{
    private readonly Dictionary<string, Func<Control>> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<Control, string> _routeOf = new();
    private readonly Window _window;

    public ShellUi(double width = 1920, double height = 1080)
    {
        Frame = new NavigationFrame();
        Frame.Hints.FadeWhenIdle = false;
        // No page change motion: it runs on the wall clock, so a page was still fading in (or not)
        // when a test looked, depending on how busy the PC was. A check that skips words it cannot
        // see then passed or failed by speed (VisibleWordingTests, error-LibMpvMissing). The motion
        // itself is tested on PageFadeTransition directly (AccessibilityShellTests).
        Frame.PageTransition = null;
        Router = new InputRouter(Frame);
        Controller = new ShellController(this);
        // As ShellHost wires them: one menu on both of the small buttons.
        Router.MenuRequested += OpenMenu;
        Router.ViewRequested += OpenMenu;
        Router.SearchRequested += Controller.OpenSearch;
        Router.Options = Controller.OpenOptions;
        Router.Tab = Controller.SwitchTab;
        Router.BackOnFirstPage = Controller.AskBackToDesk;
        // As ShellHost wires it: B deep in the first page goes back to its start before asking.
        Router.BackToStart = () => !Frame.HasOverlay && Frame.CurrentPage is { } first && FocusController.BackToStart(first);
        Frame.EdgeBumped += d => Bumps.Add(d);
        _window = Headless.Show(Frame, width, height);
        CouchSounds.Player = Sounds;
    }

    public NavigationFrame Frame { get; }
    public InputRouter Router { get; }
    public ShellController Controller { get; }
    public List<NavAction> Bumps { get; } = [];
    public List<IpcMessage> Sent { get; } = [];
    public RecordingSounds Sounds { get; } = new();
    public ILogger Log => Serilog.Core.Logger.None;

    /// <summary>The Power menu, when a test gives the shell one.</summary>
    public ShellPower? Power { get; set; }

    /// <summary>A Kids profile in use (FEATURE-RESEARCH item 20): no Settings in Go to, no Settings tab.</summary>
    public bool SettingsHidden { get; set; }

    /// <summary>A Kids profile has no Music either.</summary>
    public bool MusicHidden { get; set; }

    public bool IsHidden(string route) => route == ShellRoutes.Settings && SettingsHidden || route == ShellRoutes.Music && MusicHidden;

    /// <summary>Power's Switch profile, when a test gives the shell profiles.</summary>
    public (string Current, Action Open)? Profiles { get; set; }

    public ShellUi Route(string route, Func<Control> page)
    {
        _routes[route] = page;
        return this;
    }

    public void Navigate(string route, object? argument = null)
    {
        var page = _routes.TryGetValue(route, out var make) ? make() : new Border { Child = new Button { Content = route } };
        _routeOf.AddOrUpdate(page, route);
        Frame.Push(page);
        Headless.Settle();
    }

    public void Replace(string route, object? argument = null)
    {
        var page = _routes.TryGetValue(route, out var make) ? make() : new Border { Child = new Button { Content = route } };
        _routeOf.AddOrUpdate(page, route);
        Frame.Replace(page);
        Headless.Settle();
    }

    public string? RouteOf(Control? page) => page is not null && _routeOf.TryGetValue(page, out var r) ? r : null;

    public Task<bool> SendToAgent(IpcMessage message)
    {
        Sent.Add(message);
        return Task.FromResult(true);
    }

    /// <summary>Opens the first page (Home in most tests).</summary>
    public Control Show(Control page, string route = ShellRoutes.Home)
    {
        _routeOf.AddOrUpdate(page, route);
        Frame.Push(page);
        Headless.Settle();
        return page;
    }

    /// <summary>One press through the router, then the frame's after-press rule (something is always focused).</summary>
    public bool Press(NavAction action)
    {
        bool handled = Router.Handle(action);
        if (Menu is not { IsOpen: true }) Frame.EnsureFocus(); // the menu's own window has the focus
        Headless.Settle();
        return handled;
    }

    public void Press(params NavAction[] actions)
    {
        foreach (var a in actions) Press(a);
    }

    public InputElement? Focused => Frame.FocusScope is { } s ? FocusController.Focused(s) : null;

    /// <summary>The focused control's layout box on the page (no lift, no scroll glide in between: it is laid out).</summary>
    public FocusRect Box(Visual v) => FocusController.LayoutBox(v, Frame.CurrentPage!)!.Value;

    public IReadOnlyList<ButtonHint> Hints => Frame.CurrentHints(Controller.CanSearchFromHere, Frame.Pages.Count <= 1);

    /// <summary>The quick menu as last opened with Menu or View (QuickMenuHost builds it the same way), in its own window.</summary>
    public QuickMenuModel? Menu { get; private set; }
    public QuickMenuPanel? Panel { get; private set; }
    private Window? _menuWindow;

    private void OpenMenu()
    {
        _menuWindow?.Close();
        Menu = new QuickMenuModel(new VolumeControl(new Silent(), Log), NoRunningGame.Instance, () => SendToAgent(new UserChoseDesk()), Log, Power?.Model)
        {
            Places = Controller.Places(),
            Profile = Profiles is { } p ? new ProfileChoice(p.Current, p.Open) : null,
            Said = text => Frame.ShowToast(text),
        };
        Menu.Open("test");
        Panel = new QuickMenuPanel(Menu);
        _menuWindow = Headless.Show(Panel, Couch.Core.Design.DesignTokens.ReferenceWidth, Couch.Core.Design.DesignTokens.ReferenceHeight);
        Panel.FocusFirst();
        Headless.Settle();
    }

    /// <summary>Presses the menu's card or row with this title, as A does.</summary>
    public void Choose(string title)
    {
        var row = Panel!.Pressables.OfType<CouchListRow>().Single(r => r.Title == title);
        row.Focus(NavigationMethod.Directional);
        FocusController.Activate(Panel);
        Headless.Settle();
    }

    public IReadOnlyList<string> MenuRows => [.. Panel!.Pressables.OfType<CouchListRow>().Select(r => r.Title!)];

    /// <summary>What has the focus in the menu.</summary>
    public string? MenuFocus => (FocusController.Focused(Panel!) as CouchListRow)?.Title;

    private sealed class Silent : ISystemVolume
    {
        public VolumeLevel? Read() => new(0.5f, false);
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }

    public void Dispose()
    {
        _menuWindow?.Close();
        CouchSounds.Player = SilentSoundPlayer.Instance;
        _window.Close();
    }

    /// <summary>The horizontal row (scroller) a control is in, or null.</summary>
    public static ScrollViewer? RowOf(Visual v) =>
        v.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s => s.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled);

    internal sealed class RecordingSounds : ISoundPlayer
    {
        public List<UiSound> Played { get; } = [];
        public void Play(UiSound sound) => Played.Add(sound);
        public void StartAmbient() { }
        public void StopAmbient() { }
    }
}
