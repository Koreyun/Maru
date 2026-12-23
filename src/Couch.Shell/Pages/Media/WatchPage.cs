using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>The three places in Watch.</summary>
public enum WatchView { UpNext, Films, Shows }

/// <summary>
/// The Watch space (route <see cref="MediaRoute.Key"/>, the Watch tab): Up next
/// (<see cref="MediaHomePage"/>), every film and every show (<see cref="MediaGridPage"/>), by name in one
/// line under the tabs (<see cref="PlaceLine"/>). Moving along the line changes the place at once, no
/// press needed; Down goes into it, onto the sort and the filters of a full list; A goes straight to its
/// first cover. B from Films or Shows comes back to Up next, and from there leaves Watch.
///
/// Each place is made the first time it is entered and then kept, hidden, so going back to it costs
/// nothing; it catches up with the library as it is shown (IStaysUnder). A place with nothing in it is
/// not in the line, and with no films and no shows there is no line. A Plex server's own page is the
/// same page over that server's library.
/// </summary>
public sealed class WatchPage : UserControl, IKeepsPlace, IOptionsSource, IInkFoot, IWordsByHintBar, IStaysUnder, IInitialFocus, INavActionHandler
{
    public const string UpNextName = "Up next", FilmsName = "Films", ShowsName = "Shows";

    private readonly MediaShell _shell;
    private readonly Panel _places = new();
    private readonly PlaceLine _line = new();
    private readonly Dictionary<WatchView, MediaPage> _views = [];
    private DispatcherOperation? _entering;
    private WatchView _toEnter;

    public WatchPage(MediaShell shell, WatchView start = WatchView.UpNext)
    {
        _shell = shell;
        _line.Entered += name => Enter(ViewOf(name));
        _line.Pressed += name =>
        {
            Show(ViewOf(name));
            Current.UpdateLayout(); // a place just made has no sizes yet, and focus needs them
            (FocusController.StartOf(Current) as Control)?.Focus(NavigationMethod.Directional);
        };
        var row = PageParts.ChipRow(_line, 0);
        row.VerticalAlignment = VerticalAlignment.Top;
        row.Margin = new Thickness(0, T.Floor.PlacesY - T.Focus.GlowRoomTop, 0, 0);
        var over = new Panel { Width = T.ReferenceWidth, Height = T.ReferenceHeight, Children = { row } };
        Content = new Panel { Children = { _places, new Viewbox { Stretch = Stretch.Uniform, Child = over } } };
        View = start;
        Refresh();
        Show(View);
    }

    /// <summary>The place on show.</summary>
    public WatchView View { get; private set; }

    /// <summary>The page of the place on show.</summary>
    public MediaPage Current => _views[View];

    /// <summary>The line of places (tests).</summary>
    public PlaceLine Line => _line;

    /// <summary>Up next's page (tests and screenshots).</summary>
    public MediaHomePage UpNext => (MediaHomePage)Page(WatchView.UpNext);

    public InputElement? InitialFocus => FocusController.StartOf(Current);

    Rect? IWordsByHintBar.WordsByHintBar => (Current as IWordsByHintBar)?.WordsByHintBar;

    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) => OnLine(focused) ? null : Current.OptionsFor(focused);

    public bool HasOptions(InputElement focused) => !OnLine(focused) && Current.HasOptions(focused);

    private bool OnLine(InputElement? e) => e is not null && _line.IsVisualAncestorOf(e);

    private static string NameOf(WatchView view) => view switch { WatchView.Films => FilmsName, WatchView.Shows => ShowsName, _ => UpNextName };

    private static WatchView ViewOf(string name) => name switch { FilmsName => WatchView.Films, ShowsName => WatchView.Shows, _ => WatchView.UpNext };

    /// <summary>The line says what there is now; a place that has emptied (another profile) gives way to Up next.</summary>
    private void Refresh()
    {
        int films = _shell.Library.Films().Count, shows = _shell.Library.Shows().Count;
        var places = new List<Place> { new(UpNextName) };
        if (films > 0) places.Add(new(FilmsName, films));
        if (shows > 0) places.Add(new(ShowsName, shows));
        if (places.All(p => p.Name != NameOf(View))) View = WatchView.UpNext;
        _line.IsVisible = places.Count > 1;
        _line.Set(places, NameOf(View));
    }

    private MediaPage Page(WatchView view)
    {
        if (_views.TryGetValue(view, out var page)) return page;
        page = view == WatchView.UpNext ? new MediaHomePage(_shell) : new MediaGridPage(_shell, view == WatchView.Films ? MediaGridKind.Films : MediaGridKind.Shows);
        page.IsVisible = false;
        _views[view] = page;
        _places.Children.Add(page);
        return page;
    }

    /// <summary>
    /// Focus came to a place's name: the name is marked in this frame, the place follows once the press
    /// is drawn, and only the last one of a quick run along the line is made.
    /// </summary>
    private void Enter(WatchView view)
    {
        _entering?.Abort();
        _entering = null;
        _line.Choose(NameOf(view));
        if (view == View) return;
        if (_shell.Capture) { Show(view); return; }
        _toEnter = view;
        _entering = Dispatcher.UIThread.InvokeAsync(() => { _entering = null; Show(view); }, DispatcherPriority.Background);
    }

    private void Show(WatchView view)
    {
        _entering?.Abort();
        _entering = null;
        _line.Choose(NameOf(view));
        bool known = _views.ContainsKey(view);
        var page = Page(view);
        if (page.IsVisible) return;
        if (_views.TryGetValue(View, out var old) && old != page && old.IsVisible)
        {
            (old as IStaysUnder)?.Covered();
            old.IsVisible = false;
        }
        View = view;
        page.IsVisible = true; // first: rows still to come wait while the page is hidden
        if (known) (page as IStaysUnder)?.ShownAgain();
        if (IsLoaded && !_shell.Capture) page.Arrive();
    }

    bool IKeepsPlace.TakeFocusBack() => Current.TakeFocusBack();

    void IStaysUnder.Covered() => (Current as IStaysUnder)?.Covered();

    void IStaysUnder.ShownAgain()
    {
        CatchUp();
        (Current as IStaysUnder)?.ShownAgain();
    }

    private void CatchUp()
    {
        Refresh();
        if (!Page(View).IsVisible) Show(View);
    }

    private void OnScanFinished()
    {
        if (TopLevel.GetTopLevel(this) is null) return;
        var was = View;
        Refresh();
        if (was == View) return;
        _views[was].IsVisible = false;
        Show(View);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shell.Scan.Finished += OnScanFinished;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _shell.Scan.Finished -= OnScanFinished;
    }

    /// <summary>
    /// B in Films or Shows: back to Up next. Up into the line comes to the place you are in, never the
    /// name that happens to be over the control (that would change the place); Down from it goes to the
    /// first control of the place's own top line: the sort, or Up next's Play.
    /// </summary>
    public bool HandleAction(NavAction action)
    {
        var focused = FocusController.Focused(this);
        if (Current is MediaHomePage upNext && !OnLine(focused) && upNext.HandleAction(action)) return true;
        switch (action)
        {
            case NavAction.Back when View != WatchView.UpNext:
                CouchSounds.Player.Play(UiSound.Back);
                Show(WatchView.UpNext);
                Current.UpdateLayout();
                bool outer = CouchSounds.Quiet;
                CouchSounds.Quiet = true; // the press has sounded
                try { FocusController.FocusInitial(this, null); }
                finally { CouchSounds.Quiet = outer; }
                return true;
            case NavAction.Up when _line.IsVisible && focused is CouchChip or CouchButton && !OnLine(focused)
                && (FocusController.Target(this, focused, NavAction.Up) is not { } to || OnLine(to)):
                return _line.Current?.Focus(NavigationMethod.Directional) == true;
            case NavAction.Down when OnLine(focused):
                if (_entering is not null) Show(_toEnter);
                Current.UpdateLayout();
                return (Current.Top as Control)?.Focus(NavigationMethod.Directional) == true;
            default:
                return false;
        }
    }
}
