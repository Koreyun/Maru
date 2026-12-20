using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// A show: a pinned header (name, details, overview, then Up next and the seasons) and that
/// season's episodes in their own viewport under it, ending above the hint bar's band and
/// fading at an end that has more episodes past it. The
/// seasons are chips, not buttons: they pick what the list shows (moving onto one shows its
/// episodes, no press needed), sit well apart from Up next, and the season on show keeps its
/// selected look when focus goes down into the episodes, so selected never looks like focus.
/// Pressing an episode plays it from where it was stopped; X on an episode or a season offers
/// the watched marks (the episode's, and the whole season's).
///
/// Getting between seasons and episodes (seen on a TV, 2026-12-14: 16 seasons ran off the screen,
/// and changing season deep in a season meant pressing Up all the way back): the chips are a row
/// that scrolls like every other row, keeping the focused season in view; LB and RB step to the
/// season before or after from anywhere on the page (focus stays on the chips, or lands on the
/// new season's first episode), and so do Left and Right on an episode, which has nothing beside
/// it; Up from the first episode goes to the season on show, not to whichever chip happens to
/// sit above it; Left from the first season goes back to Up next.
/// </summary>
public sealed class ShowPage : MediaPage, INavActionHandler
{
    private readonly ShowViewModel _vm;
    private readonly Backdrop _backdrop = new();
    private readonly StackPanel _episodes = new() { Spacing = T.Space.S, Margin = new Thickness(T.Space.L) };
    private readonly StackPanel _seasons = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
    private int _shownSeason = int.MinValue;
    private CouchButton? _upNext;

    public ShowPage(MediaShell shell, long showId) : base(shell) =>
        _vm = new ShowViewModel(shell.Library, showId, shell.Rules) { HideSpoilers = shell.HideSpoilers(), ShuffleShows = shell.ShuffleShows() };

    /// <summary>The episodes' own viewport (for tests and screenshots).</summary>
    public ScrollViewer? EpisodeList { get; private set; }

    protected override void Build()
    {
        _vm.Load();
        Canvas.Children.Clear();
        Canvas.Children.Add(_backdrop);
        _backdrop.Show(Shell.Artwork, _vm.Backdrop);
        if (_vm.Show is null)
        {
            Canvas.Children.Add(EmptyNotice(ShowViewModel.Missing));
            return;
        }

        // Two lines of overview, or one when bigger text would make two taller than two standard lines.
        var (hero, details, title, overview) = HeroText(lines: Design.ShellAccessibility.Current.Lines(2, 2 * T.Type.Body.LineHeight, T.Type.Body));
        SetText(details, _vm.Details);
        title.Text = _vm.Title;
        TitleLogo(title, _vm.Show.Extras.Logo, T.Size.ShowLogoHeight); // visual upgrade 3
        SetText(overview, _vm.Overview);
        hero.MaxWidth = double.PositiveInfinity;

        // Up next (the one main action), then the season chips a clear gap away, in a row of their
        // own that scrolls to keep the focused season on screen (a long-running show has more
        // seasons than fit). The row runs on to the screen's right edge, as every row does, so
        // seasons slide off it; FocusScroller keeps the focused chip where the first one starts.
        var actions = new DockPanel { LastChildFill = true, Margin = new Thickness(0, T.Space.L, 0, 0) };
        _upNext = null;
        if (_vm.UpNext is { } up)
        {
            _upNext = Button(up.Icon, up.Label, true, () => Go(up.Target), up.Target);
            _upNext.Margin = new Thickness(0, 0, T.Space.Xxl, 0);
            DockPanel.SetDock(_upNext, Dock.Left);
            actions.Children.Add(_upNext);
        }
        _seasons.Children.Clear();
        if (_seasons.Parent is ScrollViewer oldRow) oldRow.Content = null;
        foreach (var season in _vm.Seasons)
        {
            int number = season.Number;
            var chip = new CouchChip { Content = MediaText.SeasonName(number), Tag = ("season", number) };
            chip.GotFocus += (_, _) => ShowSeason(number);
            // A does what moving onto it did: the list below already shows that season.
            chip.Click += (_, _) => ShowSeason(number);
            _seasons.Children.Add(chip);
        }
        // Room inside the row for a chip's lift and shadow (the shadow falls Focus.ShadowOffsetY
        // plus its blur below the chip), given back by the row's negative margin so the chips sit
        // where they did; the right side runs past the safe margin to the screen's edge.
        _seasons.Margin = new Thickness(T.Space.Xxl, T.Space.Xxxl, T.SafeArea.Horizontal, T.Space.Xxxl);
        var row = Scroller(_seasons, horizontal: true);
        row.Margin = new Thickness(-T.Space.Xxl, -T.Space.Xxxl, -T.SafeArea.Horizontal, -T.Space.Xxxl);
        actions.Children.Add(row);
        hero.Children.Add(actions);

        // The episodes scroll on their own, under the pinned header and above the hint bar's band.
        // Room inside the scroller for the lift; the negative margin keeps the rows on the safe edge.
        if (_episodes.Parent is ScrollViewer old) old.Content = null;
        var list = Scroller(_episodes, horizontal: false);
        list.Margin = new Thickness(-T.Space.L, 0);
        Design.ScrollEdgeFade.AttachPeek(list);
        // Three whole episodes and the next one running off the foot (seen on a TV, 2026-12-15: a show
        // with a logo had room for one whole episode, and the one after it was hidden as cut). It
        // stops on whole rows, so the top one always sits whole under the seasons; the room under
        // the last row lets it do so to the end.
        FocusScroller.SetRowSnap(list, true);
        void Foot()
        {
            double pitch = FocusScroller.RowPitch(list), viewport = list.Viewport.Height;
            if (pitch <= 0 || viewport <= 0 || !ReferenceEquals(list.Content, _episodes)) return;
            double foot = Couch.Core.Design.ScrollRule.GridFoot(viewport, _episodes.Margin.Top + _episodes.Bounds.Height, pitch, FocusScroller.FootReserve(list));
            if (System.Math.Abs(_episodes.Margin.Bottom - foot) > 0.5) _episodes.Margin = new Thickness(_episodes.Margin.Left, _episodes.Margin.Top, _episodes.Margin.Right, foot);
        }
        list.SizeChanged += (_, _) => Foot();
        list.LayoutUpdated += (_, _) => Foot();
        EpisodeList = list;
        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = T.Space.S,
            Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints"),
        };
        layout.Children.Add(hero);
        Grid.SetRow(list, 1);
        layout.Children.Add(list);
        Canvas.Children.Add(layout);

        _shownSeason = int.MinValue;
        ShowSeason(_vm.SelectedSeason?.Number ?? -1);
    }

    private void ShowSeason(int number)
    {
        if (number == _shownSeason) return;
        _shownSeason = number;
        _vm.SelectSeason(number);
        foreach (var chip in _seasons.Children.OfType<CouchChip>())
            chip.IsSelected = chip.Tag is (string, int n) && n == number;

        _episodes.Children.Clear();
        foreach (var row in _vm.Episodes)
        {
            var r = new CouchEpisodeRow
            {
                Title = row.Title,
                Details = row.Details,
                // At Larger text the row has room for the name and the facts; the summary's line ran into its edge.
                Overview = Design.ShellAccessibility.Current.TextScale > 1 ? "" : row.Overview,
                Progress = row.Progress,
                IsWatched = row.IsWatched,
                HidesSpoilers = row.SpoilerHidden,
                IsEnabled = row.Target is not null,
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = T.Size.EpisodeRowMaxWidth,
                Tag = ("episode", row.Episode.Id),
                DataContext = row,
            };
            Shell.Artwork.Lazy(r, row.Thumb, T.Size.EpisodeThumbWidth, img => r.Source = img);
            if (row.Target is { } target)
            {
                r.Click += (_, _) => Go(target);
                // The A hint names what A does, as on a film's or an episode's tile ("Play", not "Select").
                Host.HintText.SetActivate(r, HintFor(target));
            }
            _episodes.Children.Add(r);
        }
    }

    /// <summary>LB/RB, Left/Right on an episode, and Up from the first episode (see the class summary).</summary>
    public bool HandleAction(NavAction action)
    {
        var focused = Host.FocusController.Focused(this);
        switch (action)
        {
            case NavAction.PreviousTab or NavAction.NextTab when _seasons.Children.Count > 0:
                return StepSeason(action == NavAction.NextTab ? 1 : -1, focused);
            case NavAction.Up when focused is CouchEpisodeRow first && ReferenceEquals(first, FirstEpisode()) && SelectedChip() is { } chip:
                return chip.Focus(NavigationMethod.Directional);
            case NavAction.Left or NavAction.Right when focused is CouchEpisodeRow:
                return StepSeason(action == NavAction.Right ? 1 : -1, focused);
            case NavAction.Left when focused is CouchChip c && _seasons.Children.IndexOf(c) == 0 && _upNext is { IsEffectivelyVisible: true } upNext:
                return upNext.Focus(NavigationMethod.Directional);
            default:
                return false;
        }
    }

    private CouchChip? SelectedChip() => _seasons.Children.OfType<CouchChip>().FirstOrDefault(c => c.IsSelected);

    private CouchEpisodeRow? FirstEpisode() => _episodes.Children.OfType<CouchEpisodeRow>().FirstOrDefault(r => r.IsEffectivelyEnabled);

    /// <summary>
    /// LB, or Left on an episode (-1), RB or Right (+1): the season before or after. On the chips focus moves along them (which
    /// shows that season); on an episode the new season's list replaces it and focus lands on its
    /// first episode, the chips scrolling to keep the season on show in view. A bump at either end.
    /// </summary>
    private bool StepSeason(int direction, InputElement? focused)
    {
        var chips = _seasons.Children.OfType<CouchChip>().ToList();
        int to = chips.FindIndex(c => c.IsSelected) + direction;
        if (to < 0 || to >= chips.Count)
        {
            Host.Sheets.FrameOf(this)?.Bump(direction > 0 ? NavAction.Right : NavAction.Left);
            return true;
        }
        var chip = chips[to];
        if (focused is not CouchEpisodeRow || chip.Tag is not (string, int number)) return chip.Focus(NavigationMethod.Directional);
        ShowSeason(number);
        Host.FocusScroller.ScrollTo(chip);
        // Focus moves in this same press, never left for later: the frame puts focus somewhere after
        // every press, and landing on a chip would show that chip's season instead. Laid out first,
        // so the list glides to the new first row from where it is.
        UpdateLayout();
        return FirstEpisode() is { } episode ? episode.Focus(NavigationMethod.Directional) : chip.Focus(NavigationMethod.Directional);
    }

    /// <summary>Add to watchlist, or Remove from watchlist, for this show.</summary>
    private MenuChoice WatchlistChoice(long showId)
    {
        bool on = Shell.Library.Watchlist().Any(e => e.Kind == Couch.Media.Data.MediaDatabase.WatchlistShow && e.Id == showId);
        var w = SetOnWatchlist.For(Couch.Media.Data.MediaDatabase.WatchlistShow, showId, on);
        return new(w.Label, w.Icon, () => Go(w.Target));
    }

    /// <summary>
    /// X on an episode: Play, Mark as watched or unwatched, and the season's mark; X on a season:
    /// its mark. (Y is Search on every page, so the watched marks live with the other choices.)
    /// </summary>
    public override (string Title, System.Collections.Generic.IReadOnlyList<MenuChoice> Choices)? OptionsFor(Avalonia.Input.InputElement focused)
    {
        var list = new System.Collections.Generic.List<MenuChoice>();
        string title;
        if (focused is CouchChip { Tag: (string, int season) }) title = MediaText.SeasonName(season);
        else if (focused is CouchEpisodeRow { DataContext: EpisodeRowItem row })
        {
            title = row.Title;
            if (row.Target is { } play) list.Add(new(play is Play p ? MediaText.PlayLabel(p.Request) : "Play", "IconPlay", () => Go(play)));
            if (_vm.FromStart(row) is { } restart) list.Add(new(restart.Label, restart.Icon, () => Go(restart.Target)));
            if (SubtitleSearchPage.Choice(Shell, row.Target, _vm.Backdrop) is { } subs) list.Add(subs);
            if (ShowViewModel.ToggleWatched(row) is { } toggle)
                list.Add(new(row.IsWatched ? "Mark as unwatched" : "Mark as watched", row.IsWatched ? "IconClose" : "IconCheck", () => Mark(toggle)));
        }
        else if (_vm.Show is { } shown) // P4: the show itself (Up next); item 10: its own picture and sound
            return (_vm.Title, [.. ShuffleChoice(), WatchlistChoice(shown.Id), .. PictureAndSound(Couch.Core.Profiles.TitleKeys.Show(shown.Id), _vm.Title) is { } p ? new[] { p } : [], .. IdentifyChoices(Couch.Media.Metadata.IdentifyKind.Show, shown.Id)]);
        else return base.OptionsFor(focused);

        if (_vm.SeasonWatchedAction is { Target: SetWatched all } sw) list.Add(new(sw.Label, sw.Icon, () => Mark(all)));
        list.AddRange(ShuffleChoice());
        if (_vm.Show is { } listed) list.Add(WatchlistChoice(listed.Id));
        // P4: the show is identified from any of its rows too.
        if (_vm.Show is { } show) list.AddRange(IdentifyChoices(Couch.Media.Metadata.IdentifyKind.Show, show.Id));
        return list.Count > 0 ? (title, list) : null;
    }

    /// <summary>Shuffle (ShuffleShows): a random episode, then Up next keeps picking; none with the setting off.</summary>
    private MenuChoice[] ShuffleChoice() =>
        _vm.Shuffle() is { } s ? [new(s.Label, s.Icon, () => Go(s.Target))] : [];

    private void Mark(SetWatched target)
    {
        _shownSeason = int.MinValue;
        Go(target);
    }
}
