using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// A show: its picture over the page, its logo and one line of
/// facts, the next episode to play and "+" for the options, then the seasons by name and the chosen
/// season's episodes standing on the floor as their stills, each with its name under it. The episode
/// with focus says its own facts and story where the show says its own.
///
/// The page starts on the episode to go on with. Left and Right go along the episodes; Up goes to
/// the seasons (moving onto one stands its episodes on the floor, no press needed) and Up again to
/// the buttons. LB and RB step to the season before or after from anywhere on the page (seen on a TV,
/// 2026-12-14: a show of 16 seasons). The season on show stays primary when focus leaves the names,
/// so chosen never looks like focus. A plays an episode from where it was stopped; X offers the
/// watched marks, the episode's and the whole season's.
/// </summary>
public sealed class ShowPage : TitlePage, INavActionHandler, IInitialFocus
{
    private const int SynopsisLines = 3;

    private readonly ShowViewModel _vm;
    private readonly HeroButtons _buttons;
    private readonly FloorShelf _shelf = new(T.Floor.Still, T.Floor.ShowLineY, line: false, keepsCurrent: true, namesAll: true);
    // Room in the row for a chip's lift and shadow; the right side runs on past the safe margin to the screen's edge.
    private readonly StackPanel _seasons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(T.SafeArea.Horizontal - T.Space.M, T.Space.Xxxl, T.SafeArea.Horizontal, T.Space.Xxxl) };
    private TextBlock _details = new(), _overview = new();
    private int _shownSeason = int.MinValue;
    private long _lastEpisode;

    public ShowPage(MediaShell shell, long showId) : base(shell, T.Floor.ShowLineY)
    {
        _vm = new ShowViewModel(shell.Library, showId, shell.Rules) { HideSpoilers = shell.HideSpoilers(), ShuffleShows = shell.ShuffleShows() };
        _buttons = new HeroButtons { SameAs = cover => cover.DataContext is EpisodeRowItem row && row.Episode.Id == _vm.Next?.Id };
        _buttons.Follow(this);
        _buttons.Main.Tag = "Play";
        _buttons.MorePressed += () =>
        {
            if (OptionsFor(_buttons.More) is { Choices.Count: > 0 } options) Sheets.Open(_buttons.More, "Options", options.Title, options.Choices);
        };
        _shelf.CoverFocused += cover => { if (cover.DataContext is EpisodeRowItem row) _lastEpisode = row.Episode.Id; };
    }

    /// <summary>The episodes on the floor (tests and screenshots).</summary>
    public FloorShelf Shelf => _shelf;

    /// <summary>The next episode's button and "+" (tests).</summary>
    public HeroButtons Buttons => _buttons;

    /// <summary>What the page says it is about now: the show, or the episode with focus (tests).</summary>
    public string? Overview => _overview.Text;

    InputElement? IInitialFocus.InitialFocus => CurrentEpisode();

    protected override void Build()
    {
        _vm.Load();
        ShowPicture(_vm.Backdrop);
        if (_vm.Show is null) { Clear(ShowViewModel.Missing); return; }
        Clear();

        double names = T.Floor.ShowMetaY - T.Floor.ShowMetaGap - T.Floor.HomeHeroY;
        var name = NameText(_vm.Title, Design.ShellAccessibility.Current.Lines(2, 2 * T.Type.Headline.LineHeight, T.Type.Headline));
        var nameBox = At(new Panel { Height = names, Children = { name } }, T.Floor.HomeHeroY);
        TitleLogo(name, _vm.Show.Extras.Logo, T.Floor.ShowLogoWidth, T.Floor.ShowLogoHeight);
        _details = MetaText(_vm.Details);
        _overview = SynopsisText(_vm.Overview, SynopsisLines);

        // Built again after a change (a mark): the parts that stay leave their old places first.
        (_buttons.View.Parent as Panel)?.Children.Remove(_buttons.View);
        _seasons.Children.Clear();
        if (_seasons.Parent is ScrollViewer old) old.Content = null;
        foreach (var season in _vm.Seasons)
        {
            int number = season.Number;
            var chip = new CouchChip { Content = MediaText.SeasonName(number), Tag = ("season", number), Classes = { "view", "name" } };
            chip.GotFocus += (_, _) => ShowSeason(number);
            // A does what moving onto it did: the floor already has that season.
            chip.Click += (_, _) => ShowSeason(number);
            _seasons.Children.Add(chip);
        }
        var row = Scroller(_seasons, horizontal: true);
        row.VerticalAlignment = VerticalAlignment.Top;
        row.Margin = new Thickness(0, T.Floor.ShowSeasonsY - T.Space.Xxxl, 0, 0);

        Body.Children.AddRange([nameBox, At(MetaLine(_details, _vm.Rating), T.Floor.ShowMetaY), At(_overview, T.Floor.ShowWordsY), _shelf, row, At(_buttons.View, T.Floor.ShowButtonsY)]);
        _shownSeason = int.MinValue;
        ShowSeason(_vm.SelectedSeason?.Number ?? -1);
    }

    /// <summary>On the safe edge, this far down the page.</summary>
    private static Panel At(Control part, double y) => new()
    {
        Margin = new Thickness(T.SafeArea.Horizontal, y, T.SafeArea.Horizontal, 0), VerticalAlignment = VerticalAlignment.Top, Children = { part },
    };

    protected override void OnFocused(Control focused)
    {
        // The episode's own words while it has focus, else the show's; one kept from spoiling says only its facts.
        var row = focused is CouchEpisodeTile { DataContext: EpisodeRowItem item } ? item : null;
        SetText(_details, row?.Details ?? _vm.Details);
        SetText(_overview, row is null || row.SpoilerHidden || row.Overview is not { Length: > 0 } ? row is { SpoilerHidden: true } ? null : _vm.Overview : row.Overview);
    }

    private void ShowSeason(int number)
    {
        if (number == _shownSeason) return;
        bool moves = _shownSeason != int.MinValue && !Shell.Capture && IsLoaded;
        _shownSeason = number;
        _vm.SelectSeason(number);
        foreach (var chip in _seasons.Children.OfType<CouchChip>())
            chip.IsSelected = chip.Tag is (string, int n) && n == number;
        var next = _vm.UpNext;
        _buttons.Set(_vm.NextLabel ?? HeroButtons.Play, HintFor(next?.Target), next is null ? null : () => Go(next.Target), details: null, icon: "IconPlay");

        // The one that had focus stays risen, else the one to go on with, else the season's first.
        var episodes = _vm.Episodes.ToList();
        int at = episodes.FindIndex(e => e.Episode.Id == _lastEpisode && e.Target is not null);
        if (at < 0) at = episodes.FindIndex(e => e.Episode.Id == _vm.Next?.Id);
        if (at < 0) at = episodes.FindIndex(e => e.Target is not null);
        _shelf.SetCovers(episodes.Select(Still), at);
        if (moves) Design.CouchMotion.Arrive(_shelf);
    }

    private CouchEpisodeTile Still(EpisodeRowItem row)
    {
        var tile = new CouchEpisodeTile
        {
            Title = row.Title,
            Progress = row.Progress,
            IsWatched = row.IsWatched,
            HidesSpoilers = row.SpoilerHidden,
            IsEnabled = row.Target is not null,
            Tag = ("episode", row.Episode.Id),
            DataContext = row,
        };
        if (row.Progress is not null) tile.Classes.Add("progress");
        Shell.Artwork.Lazy(tile, row.Thumb, (int)T.Floor.Still.FocusWidth, img => tile.Source = img);
        if (row.Target is { } target)
        {
            tile.Click += (_, _) => Go(target);
            // The A hint names what A does, as on a film's or an episode's tile ("Play", not "Select").
            HintText.SetActivate(tile, HintFor(target));
        }
        return tile;
    }

    /// <summary>LB and RB, and Up and Down between the buttons, the seasons and the episodes (see the class summary).</summary>
    public bool HandleAction(NavAction action)
    {
        var focused = FocusController.Focused(this);
        return action switch
        {
            NavAction.PreviousTab or NavAction.NextTab when _seasons.Children.Count > 0 => StepSeason(action == NavAction.NextTab ? 1 : -1, focused),
            NavAction.Up when focused is CouchEpisodeTile => To(SelectedChip()),
            NavAction.Up when focused is CouchChip => To(_buttons.Main.IsVisible ? _buttons.Main : _buttons.More),
            NavAction.Down when focused is CouchButton => To(SelectedChip()),
            NavAction.Down when focused is CouchChip => To(CurrentEpisode()),
            _ => false,
        };
    }

    private static bool To(InputElement? control) => control?.Focus(NavigationMethod.Directional) == true;

    private CouchChip? SelectedChip() => _seasons.Children.OfType<CouchChip>().FirstOrDefault(c => c.IsSelected);

    /// <summary>The risen episode, when it can be played.</summary>
    private Control? CurrentEpisode() => _shelf.CurrentCover is { IsEnabled: true } cover ? cover : null;

    /// <summary>
    /// The season before or after. On the names focus moves along them (which shows that season); from
    /// an episode it lands on the new season's risen one, and from the buttons it stays. A bump at either end.
    /// </summary>
    private bool StepSeason(int direction, InputElement? focused)
    {
        var chips = _seasons.Children.OfType<CouchChip>().ToList();
        int to = chips.FindIndex(c => c.IsSelected) + direction;
        if (to < 0 || to >= chips.Count)
        {
            Sheets.FrameOf(this)?.Bump(direction > 0 ? NavAction.Right : NavAction.Left);
            return true;
        }
        var chip = chips[to];
        if (focused is CouchChip || chip.Tag is not (string, int number)) return To(chip);
        ShowSeason(number);
        FocusScroller.ScrollTo(chip);
        if (focused is not CouchEpisodeTile) return true;
        // Focus moves in this same press, never left for later: the frame puts focus somewhere after
        // every press, and landing on a name would show that season instead.
        UpdateLayout();
        return To(CurrentEpisode() ?? chip);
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
        else if (focused is CouchEpisodeTile { DataContext: EpisodeRowItem row })
        {
            title = row.Title;
            if (row.Target is { } play) list.Add(new(play is Play p ? MediaText.PlayLabel(p.Request) : "Play", "IconPlay", () => Go(play)));
            if (_vm.FromStart(row) is { } restart) list.Add(new(restart.Label, restart.Icon, () => Go(restart.Target)));
            if (SubtitleSearchPage.Choice(Shell, row.Target, _vm.Backdrop) is { } subs) list.Add(subs);
            if (ShowViewModel.ToggleWatched(row) is { } toggle)
                list.Add(new(row.IsWatched ? "Mark as unwatched" : "Mark as watched", row.IsWatched ? "IconClose" : "IconCheck", () => Mark(toggle)));
        }
        else if (_vm.Show is { } shown) // the buttons: the show itself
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
