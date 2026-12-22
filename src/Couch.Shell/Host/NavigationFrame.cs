using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>A page that says what the buttons do on it (the hint bar); null for the frame's
/// defaults.</summary>
/// <summary>
/// A page with its own on-screen controls (the player, the loading screen, first-run setup):
/// the frame shows no hint bar over it.
/// </summary>
public interface IHidesHintBar;

public interface IButtonHints
{
    IReadOnlyList<ButtonHint>? Hints(InputElement? focused);
}

/// <summary>
/// A page whose foot is dark already (Home and Music under their floor; films and shows, whose picture
/// goes to ink there; settings, plain down to the edge): the hints need no ink of their own, which would
/// dim the cards, names and help lines standing just above.
/// </summary>
public interface IInkFoot;

/// <summary>
/// A page with words of its own at the foot of the screen (the cover's name under Home's floor):
/// the hint bar goes to the left when they are where it would stand, so neither is ever over the other.
/// </summary>
public interface IWordsByHintBar
{
    /// <summary>Where the words are on the page's 1920 x 1080, or null when there are none.</summary>
    Rect? WordsByHintBar { get; }
}

/// <summary>A page whose focused item has options (X): a title and the choices; null when it has
/// none.</summary>
public interface IOptionsSource
{
    (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused);

    /// <summary>
    /// Whether <see cref="OptionsFor"/> would give options, for the hint bar's "X Options" on every
    /// focus move. A page may answer without building the choices (some read the databases); it
    /// must answer exactly as OptionsFor would.
    /// </summary>
    bool HasOptions(InputElement focused) => OptionsFor(focused) is not null;
}

/// <summary>What A does on a control, for the hint bar ("Play", "Open"); "Select" when not set, no hint when empty (A does nothing there).</summary>
public static class HintText
{
    public static readonly AttachedProperty<string?> ActivateProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Activate", typeof(HintText));

    public static void SetActivate(Control c, string? text) => c.SetValue(ActivateProperty, text);
    public static string? GetActivate(Control c) => c.GetValue(ActivateProperty);
}

/// <summary>
/// The page area: a stack of pages with back, shown through a page transition; the overlay
/// layer (menus slide in, dialogs open) that traps focus while open and gives it back when it
/// closes; the button hints; and the frame's own toasts. This is the INavigationSurface the
/// InputRouter drives: moves, presses and back go to the open menu if there is one, else to
/// the page on top. After every press, something is focused (nothing is ever left unfocused).
/// </summary>
public sealed class NavigationFrame : UserControl, INavigationSurface
{
    private readonly PageLayers _pages = new();
    private readonly Panel _overlayCanvas = new() { Width = T.ReferenceWidth, Height = T.ReferenceHeight };
    private readonly Viewbox _overlayLayer;
    private readonly Border _scrim = new() { IsHitTestVisible = true, Opacity = 0 };
    private readonly Panel _chromeCanvas = new() { Width = T.ReferenceWidth, Height = T.ReferenceHeight, IsHitTestVisible = false };
    // Top right, inside the safe area: its own surface, never next to or over the hint bar.
    private readonly CouchToast _toast = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    // A tab's one-time hints, in the toasts' place; a toast takes it (FirstVisitTips).
    private readonly CouchToast _tips = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Classes = { "tips" } };
    private readonly DispatcherTimer _toastTimer = new() { Interval = T.Motion.ToastHold };
    private readonly List<Overlay> _overlays = [];
    private bool _backSounded;
    private readonly ConditionalWeakTable<Control, LastFocus> _lastFocus = new();

    /// <summary>The control last focused on a page, and its Tag: the page may have made it again since.</summary>
    private sealed record LastFocus(WeakReference<InputElement> Control, object? Tag);

    private sealed record Overlay(Control View, Control Page, InputElement? ReturnTo, NavAction? Toggle, Action? OnBack, Action? Closed);

    public NavigationFrame()
    {
        Pages.Changed += OnChanged;
        // The PageChange motion token: the new page fades in over the old one, in place.
        _pages.PageTransition = Design.CouchMotion.PageTransition();
        _scrim.Background = Brush("Scrim");
        _overlayCanvas.Children.Add(_scrim);
        _overlayLayer = new Viewbox { Stretch = Stretch.Uniform, Child = _overlayCanvas, IsVisible = false };
        var safe = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical);
        Hints.Margin = safe;
        _toast.Margin = safe;
        _tips.Margin = safe;
        _chromeCanvas.Children.Add(Hints);
        _chromeCanvas.Children.Add(_tips);
        _chromeCanvas.Children.Add(_toast);
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.IsOpen = false; };
        Content = new Panel
        {
            Children = { _pages, _overlayLayer, new Viewbox { Stretch = Stretch.Uniform, Child = _chromeCanvas, IsHitTestVisible = false } },
        };
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public PageStack<Control> Pages { get; } = new();

    /// <summary>
    /// Draws a page under everything, behind a sheet of the window's own colour: the graphics card
    /// gets its pictures and effects, nobody sees it and nothing in it takes focus or presses
    /// (TabWarmUp). Disposing takes both away.
    /// </summary>
    public IDisposable DrawUnder(Control page)
    {
        var root = (Panel)Content!;
        // Not enabled: a page that builds itself again (Steam answered) puts focus back in itself, and the pad looks for the nearest control.
        var slot = new Panel { Children = { page }, IsHitTestVisible = false, IsEnabled = false };
        var sheet = new Border { IsHitTestVisible = false };
        sheet[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BgBase");
        root.Children.Insert(0, slot);
        root.Children.Insert(1, sheet);
        return new Under(() => { root.Children.Remove(sheet); root.Children.Remove(slot); slot.Children.Clear(); });
    }

    private sealed class Under(Action away) : IDisposable
    {
        private Action? _away = away;
        public void Dispose() { _away?.Invoke(); _away = null; }
    }

    /// <summary>
    /// Puts a layer over everything the frame draws (pages, menus, the hint bar, toasts): the
    /// screensaver. It never takes focus or presses (the host asks it first), so the page under it
    /// stays exactly as it was.
    /// </summary>
    public void AddTopLayer(Control layer)
    {
        if (Content is Panel root && !root.Children.Contains(layer)) root.Children.Add(layer);
    }

    /// <summary>The page change animation; the design system may replace it.</summary>
    public IPageTransition? PageTransition
    {
        get => _pages.PageTransition;
        set => _pages.PageTransition = value;
    }

    public Control? CurrentPage => Pages.Current;

    /// <summary>The button hints (bottom right, inside the safe area).</summary>
    public CouchHintBar Hints { get; } = new();

    /// <summary>Where focus moves now: the open menu or dialog, else the page on top.</summary>
    public Visual? FocusScope => _overlays.Count > 0 ? _overlays[^1].View : CurrentPage;

    public bool HasOverlay => _overlays.Count > 0;

    /// <summary>
    /// What typed keys go to: the page, only while nothing is open over it. With a menu over the
    /// search, Backspace and Space belong to the menu.
    /// </summary>
    public ITextInputTarget? TextTarget => HasOverlay ? null : CurrentPage as ITextInputTarget;

    /// <summary>The menu or dialog on top, if any.</summary>
    public Control? TopOverlay => _overlays.Count > 0 ? _overlays[^1].View : null;

    /// <summary>A move went nowhere (the host adds the optional rumble).</summary>
    public event Action<NavAction>? EdgeBumped;

    /// <summary>Raised after a press was handled (the host refreshes the hints).</summary>
    public event Action? Changed;

    /// <summary>Opens a page on top, remembering where focus was on the one below.</summary>
    public void Push(Control page)
    {
        CloseAllOverlays();
        // A page not on screen (left under others by a tab switch) cannot say what is focused:
        // it keeps what it remembered when it was left.
        if (CurrentPage is { } current && TopLevel.GetTopLevel(current) is not null) Pages.RememberFocus(FocusController.Focused(current));
        Pages.Push(page);
    }

    /// <summary>Drops the pages above the first <paramref name="keep"/>, showing nothing yet (the tab
    /// switch shows the next page).</summary>
    public void TrimTo(int keep)
    {
        CloseAllOverlays();
        Pages.TrimTo(keep);
    }

    /// <summary>Puts a page in place of the top one (switching top tabs).</summary>
    public void Replace(Control page)
    {
        CloseAllOverlays();
        Pages.Replace(page);
    }

    private void OnChanged(Control page, bool forward, object? focus)
    {
        _pages.Show(page, forward, Pages.All);
        // Focus once the page is laid out (its controls need a size to be found).
        Dispatcher.UIThread.Post(() =>
        {
            // The press that changed the page has sounded: its first focus lands silently.
            Quietly(() => { if (!TakeBack(page)) FocusController.FocusInitial(page, focus); });
            Changed?.Invoke();
        }, DispatcherPriority.Loaded);
    }

    private static bool TakeBack(Visual scope) => (scope as IKeepsPlace)?.TakeFocusBack() == true;

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is InputElement el && CurrentPage is { } page && page.IsVisualAncestorOf(el))
            _lastFocus.AddOrUpdate(page, new LastFocus(new WeakReference<InputElement>(el), (el as Control)?.Tag));
    }

    /// <summary>
    /// Nothing is ever left unfocused: if the scope (menu or page) has no focus, it goes back to
    /// what was last focused there, else to the page's first focus.
    /// </summary>
    public void EnsureFocus()
    {
        if (FocusScope is not Visual scope || FocusController.Focused(scope) is not null) return;
        bool back = false;
        Quietly(() => back = TakeBack(scope)); // the press has sounded
        if (back) return;
        var last = scope is Control c && _lastFocus.TryGetValue(c, out var l) ? l : null;
        FocusController.FocusInitial(scope, last is not null && last.Control.TryGetTarget(out var el) ? el : null, last?.Tag);
    }

    // ---- overlays ----

    /// <summary>
    /// Shows a menu or dialog over the page. Focus moves into it (to <paramref name="focus"/>,
    /// else its first control) and stays inside until it closes; then it returns to where it was.
    /// </summary>
    /// <param name="toggle">A button that closes it again (Start for the main menu).</param>
    /// <param name="onBack">What B does (a dialog's safe choice); closing when null.</param>
    public void OpenOverlay(Control view, InputElement? focus = null, NavAction? toggle = null, Action? onBack = null, Action? closed = null)
    {
        var page = CurrentPage;
        var scope = FocusScope;
        var returnTo = scope is null ? null : FocusController.Focused(scope);
        _overlays.Add(new Overlay(view, page!, returnTo, toggle, onBack, closed));
        _overlayCanvas.Children.Add(view);
        // The layer shows with the scrim at nothing and the scrim fades in from there, frame by
        // frame (FadeScrim): never a frame of the whole scrim before its fade (rc.4 on the TV,
        // "Back to the desk?" flashed black each time it opened).
        if (!_overlayLayer.IsVisible) _scrim.Opacity = 0;
        _overlayLayer.IsVisible = true;
        // Its own gentle curve (ScrimIn): with the Open spring the dim was nearly all there within
        // two frames, which on the TV read as a black flash.
        FadeScrim(1, Design.CouchMotion.ScrimInTime, Design.CouchMotion.ScrimInEasing);
        // One Select per opening: a button that opens it has already clicked (CouchSounds.Pressing).
        if (!CouchSounds.Pressing) CouchSounds.Player.Play(UiSound.Select);
        switch (view)
        {
            case CouchSheet sheet: Dispatcher.UIThread.Post(sheet.Open, DispatcherPriority.Render); break;
            case CouchConfirm confirm: Dispatcher.UIThread.Post(() => confirm.Dialog.IsOpen = true, DispatcherPriority.Render); break;
        }
        Dispatcher.UIThread.Post(() =>
        {
            // Opening has played Select: the focus landing inside is silent (one sound per press).
            Quietly(() =>
            {
                if (focus is null || !focus.Focus(NavigationMethod.Directional)) FocusController.FocusInitial(view, null);
            });
            Changed?.Invoke();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Closes the menu or dialog on top, putting focus back where it was. False when none is
    /// open.</summary>
    public bool CloseOverlay(bool sound = true)
    {
        if (_overlays.Count == 0) return false;
        var top = _overlays[^1];
        _overlays.RemoveAt(_overlays.Count - 1);
        // One sound per press: B on a dialog has already played Back (OfferToPage), and a pressed
        // button (Cancel, Done, OK) its Select, so the closing itself is silent then.
        if (sound && !_backSounded && !CouchSounds.Pressing) CouchSounds.Player.Play(UiSound.Back);
        var view = top.View;
        view.IsHitTestVisible = false;
        switch (view)
        {
            case CouchSheet sheet: sheet.Close(); break;
            case CouchConfirm confirm: confirm.Dialog.IsOpen = false; break;
        }
        if (_overlays.Count == 0) FadeScrim(0, Design.CouchMotion.CloseTime, Design.CouchMotion.CloseEasing);
        // The view goes once it has faded; until then it cannot take focus (it is not the scope).
        view.Focusable = false;
        // Its own fade and the scrim's both end first: hidden by the clock alone, the dim went in one step.
        Visual fading = view is CouchConfirm asked ? asked.Dialog : view;
        Design.MotionEnd.Then(this, Design.CouchMotion.CloseTime, () => fading.Opacity <= 0 && (!_scrimRunning || _overlays.Count > 0), () =>
        {
            _overlayCanvas.Children.Remove(view);
            if (_overlays.Count == 0) _overlayLayer.IsVisible = false;
        });
        if (ReferenceEquals(top.Page, CurrentPage))
        {
            var scope = FocusScope!;
            // Closing has sounded (Back, or the pressed button's Select): focus goes back silently.
            Quietly(() =>
            {
                if (top.ReturnTo is { } back && scope.IsVisualAncestorOf(back) && back.Focus(NavigationMethod.Directional)) { }
                else EnsureFocusAfterClose(scope, top.ReturnTo);
            });
        }
        top.Closed?.Invoke();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Focus moved by the frame itself, after the press's own sound: no Move of its own.</summary>
    private static void Quietly(Action move)
    {
        bool outer = CouchSounds.Quiet;
        CouchSounds.Quiet = true;
        try { move(); }
        finally { CouchSounds.Quiet = outer; }
    }

    private void EnsureFocusAfterClose(Visual scope, InputElement? was)
    {
        // Focus may still sit in the closing view; move it out.
        if (FocusController.Focused(scope) is null) FocusController.FocusInitial(scope, was);
    }

    // ---- the scrim's fade ----

    private double _scrimFrom, _scrimTo;
    private TimeSpan _scrimLength;
    private Avalonia.Animation.Easings.Easing _scrimEasing = new Avalonia.Animation.Easings.LinearEasing();
    private long? _scrimStart;
    private long _scrimLast;
    private TimeSpan _scrimElapsed;
    /// <summary>The most a scrim fade advances in one frame (two frames at 60 Hz).</summary>
    private static readonly TimeSpan MaxScrimStep = TimeSpan.FromMilliseconds(34);
    private bool _scrimRunning, _scrimPrimed;

    /// <summary>The scrim behind menus and dialogs (for tests: its opacity on the first frame).</summary>
    public Border Scrim => _scrim;

    /// <summary>
    /// Fades the scrim by setting its opacity on each frame, from where it is now: the first
    /// frame drawn is the starting value. (A transition started as the layer appears could draw
    /// one frame at the end value first.) Without a window, or with no time, it lands at once.
    /// </summary>
    private void FadeScrim(double to, TimeSpan length, Avalonia.Animation.Easings.Easing easing)
    {
        _scrimFrom = _scrim.Opacity;
        _scrimTo = to;
        _scrimLength = length;
        _scrimEasing = easing;
        _scrimStart = null;
        if (length <= TimeSpan.Zero || TopLevel.GetTopLevel(this) is not { } top)
        {
            _scrim.Opacity = to;
            return;
        }
        if (_scrimRunning) return;
        _scrimRunning = true;
        top.RequestAnimationFrame(ScrimFrame);
    }

    // The first frame (the one that lays the new menu out, often slow) is drawn at the start
    // value; the fade's clock starts on the next, so that frame's time is not a jump. Timed by the
    // clock, not the frame's time stamp.
    private void ScrimFrame(TimeSpan _)
    {
        if (_scrimStart is null && !_scrimPrimed)
        {
            _scrimPrimed = true;
            if (TopLevel.GetTopLevel(this) is { } first) { first.RequestAnimationFrame(ScrimFrame); return; }
        }
        _scrimPrimed = false;
        // The fade's own clock moves at most MaxScrimStep a frame: a slow frame (the dialog laid out
        // and drawn the first time took about 80 ms on the TV) holds the fade rather than skipping it.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_scrimStart is null) _scrimElapsed = TimeSpan.Zero;
        else _scrimElapsed += TimeSpan.FromTicks(Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(_scrimLast, now).Ticks, MaxScrimStep.Ticks));
        _scrimStart ??= now;
        _scrimLast = now;
        double p = _scrimLength <= TimeSpan.Zero ? 1 : Math.Clamp(_scrimElapsed / _scrimLength, 0, 1);
        // An easing that overshoots (the Open spring) never takes the scrim past its own strength.
        // It only ever moves towards where it is going (a spring's settle back is not a flicker).
        double v = Math.Clamp(_scrimFrom + (_scrimTo - _scrimFrom) * _scrimEasing.Ease(p), 0, 1);
        _scrim.Opacity = _scrimTo >= _scrimFrom ? Math.Max(v, _scrim.Opacity) : Math.Min(v, _scrim.Opacity);
        if (p >= 1 || TopLevel.GetTopLevel(this) is not { } top)
        {
            _scrim.Opacity = _scrimTo;
            _scrimRunning = false;
            return;
        }
        top.RequestAnimationFrame(ScrimFrame);
    }

    public void CloseAllOverlays()
    {
        while (_overlays.Count > 0) CloseOverlay(sound: false);
    }

    // ---- toasts ----

    /// <summary>
    /// A question before something is undone: the one dialog pattern (CouchConfirm), Cancel first
    /// and focused, the action second. B is Cancel.
    /// </summary>
    public void Ask(string title, string body, string confirm, Action onConfirm)
    {
        if (HasOverlay) return;
        var dialog = new CouchConfirm(title, body, confirm, () => { CloseOverlay(sound: false); onConfirm(); }, "Cancel", () => CloseOverlay());
        OpenOverlay(dialog, dialog.Safe, onBack: () => CloseOverlay(sound: false));
    }

    /// <summary>A toast from the shell itself (a controller connected or left), top right for
    /// ToastHold.</summary>
    public void ShowToast(string text, ToastKind kind = ToastKind.Info)
    {
        // A page that covers the frame with something the frame cannot draw over shows the toast
        // itself as well (PlayerPage, PlayerViewModel.ShowToast).
        ToastShown?.Invoke(text, kind);
        _toast.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        _toast.Kind = kind;
        _tips.IsOpen = false; // they come back once the toast has gone
        _toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>A tab's one-time hints; none takes them away (their words stay while they fade).</summary>
    public void ShowTips(IReadOnlyList<FirstVisitTip> tips)
    {
        if (tips.Count > 0) _tips.Content = FirstVisitTips.View(tips);
        _tips.IsOpen = tips.Count > 0;
    }

    /// <summary>The one-time hints are on screen.</summary>
    public bool TipsShown => _tips.IsOpen;

    public string? ToastText => _toast.IsOpen ? (_toast.Content as TextBlock)?.Text : null;

    /// <summary>Every toast as it is shown (the player draws it again inside the video).</summary>
    public event Action<string, ToastKind>? ToastShown;

    // ---- the surface ----

    public bool MoveFocus(NavAction direction) => FocusScope is { } s && FocusController.Move(s, direction);

    public bool ActivateFocused() => FocusScope is { } s && FocusController.Activate(s);

    /// <summary>Back one page, silently (pages and the host closing something on their own).</summary>
    public bool GoBack()
    {
        if (CloseOverlay(sound: false)) return true;
        return Pages.Back();
    }

    /// <summary>Back pressed by the user: closes the open menu, else back one page with the Back
    /// sound.</summary>
    bool INavigationSurface.GoBack()
    {
        if (CloseOverlay()) return true;
        if (!Pages.Back()) return false;
        CouchSounds.Player.Play(UiSound.Back);
        return true;
    }

    public bool OfferToPage(NavAction action)
    {
        if (_overlays.Count > 0)
        {
            var top = _overlays[^1];
            if (top.View is INavActionHandler h && h.HandleAction(action)) return true;
            if (action == NavAction.Back)
            {
                if (top.OnBack is { } onBack)
                {
                    // One Back per press: the dialog's safe choice may close it with CloseOverlay(),
                    // which would play Back a second time (twice as loud as B on a sheet).
                    CouchSounds.Player.Play(UiSound.Back);
                    _backSounded = true;
                    try { onBack(); }
                    finally { _backSounded = false; }
                }
                else CloseOverlay();
                return true;
            }
            if (top.Toggle == action) { CloseOverlay(); return true; }
            // Moves and presses stay inside the menu; nothing behind it reacts to anything else.
            return !(action.IsDirection() || action is NavAction.Activate or NavAction.PageUp or NavAction.PageDown or NavAction.ScrollUp or NavAction.ScrollDown);
        }
        return CurrentPage is INavActionHandler page && page.HandleAction(action);
    }

    public bool PageFocus(NavAction direction) => FocusScope is { } s && FocusController.Page(s, direction);

    public bool ScrollText(NavAction direction) => FocusScope is { } s && FocusController.Scroll(s, direction, T.Space.Huge);

    public void Bump(NavAction direction)
    {
        if (FocusScope is { } s && FocusController.Focused(s) is Control c) FocusFeedback.Bump(c, direction);
        CouchSounds.Player.Play(UiSound.Bump);
        EdgeBumped?.Invoke(direction);
    }

    // ---- hints ----

    /// <summary>What the buttons do right now: the open menu's, the page's own, or the defaults.</summary>
    public IReadOnlyList<ButtonHint> CurrentHints(bool canSearch, bool onFirstPage)
    {
        if (_overlays.Count > 0)
        {
            var view = _overlays[^1].View;
            if (view is IButtonHints oh && oh.Hints(FocusController.Focused(view)) is { } own) return own;
            // A question's B is its safe button, so the bar names that button ("Stay", not "Cancel").
            return [new(HintButton.A, "Select"), new(HintButton.B, view is CouchConfirm c ? c.Safe.Content as string ?? "Cancel" : "Close")];
        }
        if (CurrentPage is not { } page) return [];
        return PageHints(page, FocusController.Focused(page), canSearch, onFirstPage);
    }

    /// <summary>
    /// The hints for a page with this focus and no menu open: the page's own, or the defaults. The
    /// review's pad shots draw their stand-in bar from it, so it says what the real frame says
    /// (overnight check, follow-up 3: the shot said "A Play" where the frame said "A Details").
    /// </summary>
    public static IReadOnlyList<ButtonHint> PageHints(Control page, InputElement? focused, bool canSearch, bool onFirstPage)
    {
        // The player, the loading screen and setup show their own controls: no bar over them.
        if (page is IHidesHintBar) return [];
        if (page is IButtonHints ph && ph.Hints(focused) is { } hints) return hints;
        var list = new List<ButtonHint>();
        if (focused is Control c && c.IsEffectivelyEnabled && HintText.GetActivate(c) != "") list.Add(new(HintButton.A, HintText.GetActivate(c) ?? "Select"));
        // On the first page B goes back to the top before it asks to leave (FocusController.BackToStart).
        list.Add(new(HintButton.B, !onFirstPage ? "Back" : FocusController.AwayFromStart(page) ? "Back to top" : Couch.Core.Support.PlainWords.ReturnHome));
        if (focused is not null && page is IOptionsSource os && os.HasOptions(focused)) list.Add(new(HintButton.X, "Options"));
        if (canSearch) list.Add(new(HintButton.Y, "Search"));
        list.Add(new(HintButton.Menu, "Menu"));
        return list;
    }

    /// <summary>
    /// Shows these hints, on the side of the screen that is clear of the page's own words. Words in
    /// the middle leave no side for a long bar: it then leaves out Search, which is one of the tabs,
    /// and after that B.
    /// </summary>
    public void ShowHints(IReadOnlyList<ButtonHint> hints)
    {
        Hints.Hints = hints;
        Hints.Ink = CurrentPage is not IInkFoot;
        var side = HorizontalAlignment.Right;
        if (!HasOverlay && Hints.IsLoaded && CurrentPage is IWordsByHintBar { WordsByHintBar: { } words })
        {
            double from = T.SafeArea.Horizontal, to = T.ReferenceWidth - T.SafeArea.Horizontal;
            foreach (var leaveOut in new HintButton[][] { [], [HintButton.Y], [HintButton.Y, HintButton.B] })
            {
                if (leaveOut.Length > 0) Hints.Hints = [.. hints.Where(h => !leaveOut.Contains(h.Button))];
                Hints.Measure(Size.Infinity);
                double width = Hints.DesiredSize.Width - Hints.Margin.Left - Hints.Margin.Right;
                if (words.Right + T.Space.M <= to - width) break;
                if (words.Left - T.Space.M >= from + width) { side = HorizontalAlignment.Left; break; }
            }
        }
        Hints.HorizontalAlignment = side;
    }

    private static IBrush? Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) == true ? v as IBrush : null;
}
