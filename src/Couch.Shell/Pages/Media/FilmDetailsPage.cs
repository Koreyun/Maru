using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// A film: its picture over the page, its logo, year and genres,
/// what it is about, and Resume and Play from start (or Play) with "+" for its options. On the
/// floor under them, where a game has its own: how much is left to watch, when it would end, its
/// score, its picture and sound; then who is in it.
/// </summary>
public sealed class FilmDetailsPage : TitlePage
{
    private readonly FilmDetailsViewModel _vm;

    public FilmDetailsPage(MediaShell shell, long filmId) : base(shell, T.Floor.DetailsLineY) => _vm = new FilmDetailsViewModel(shell.Library, filmId, shell.Rules);

    /// <summary>
    /// X anywhere on the page: the play choices, then Choose version (a film with several versions),
    /// then the other actions, Mark as watched included (it is not a button on a started film), then
    /// Identify… (P4, and Undo identify when pinned), then Find subtitles (P6). The sheet holds
    /// Sheets.MaxRows (7): a started film with a trailer, versions and a pin by hand loses Find
    /// subtitles from X (the player's Subtitles tab still has it).
    /// </summary>
    public override (string Title, System.Collections.Generic.IReadOnlyList<MenuChoice> Choices)? OptionsFor(Avalonia.Input.InputElement focused)
    {
        if (_vm.Film is not { } film) return null;
        var list = _vm.Actions.Select(a => new MenuChoice(a.Label, a.Icon, () => Go(a.Target))).ToList();
        if (film.HasVersions) list.Insert(_vm.Actions.Count(a => a.Target is Play { Request.IsExtra: false }), ChooseVersion(film));
        if (PictureAndSound(WatchRows.ProfileKey(film), _vm.Title) is { } picture) list.Add(picture);
        list.AddRange(IdentifyChoices(Couch.Media.Metadata.IdentifyKind.Film, film.Id));
        if (SubtitleSearchPage.Choice(Shell, _vm.Actions.FirstOrDefault(a => a.Target is Play)?.Target, _vm.Backdrop) is { } subs) list.Add(subs);
        return (_vm.Title, list);
    }

    // "Ends at" (ShowEndTime) moves on with the clock while the page is open: the time as shown, and
    // a cheap timer that runs only while the page shows one.
    private TextBlock? _endsAt;
    private Avalonia.Threading.DispatcherTimer? _endsAtClock;

    private Avalonia.Threading.DispatcherTimer EndsAtClock()
    {
        if (_endsAtClock is null)
        {
            _endsAtClock = new Avalonia.Threading.DispatcherTimer { Interval = System.TimeSpan.FromSeconds(15) };
            _endsAtClock.Tick += (_, _) => RefreshEndsAt(System.DateTime.Now);
            AttachedToVisualTree += (_, _) => { if (_endsAt is not null) { RefreshEndsAt(System.DateTime.Now); _endsAtClock.Start(); } };
            DetachedFromVisualTree += (_, _) => _endsAtClock.Stop();
        }
        return _endsAtClock;
    }

    /// <summary>Works out "Ends at" again for <paramref name="localNow"/> (the timer; tests). Nothing when the page shows none.</summary>
    public void RefreshEndsAt(System.DateTime localNow)
    {
        if (_endsAt is { } text && _vm.EndsAt(localNow) is { } at && text.Text != at) text.Text = at;
    }

    /// <summary>How long "Ends at" keeps its place unseen for a server to say where the credits start, before the whole length is shown.</summary>
    private static readonly System.TimeSpan CreditsWait = System.TimeSpan.FromSeconds(1);

    // A Plex film ends where its credits start, when the server knows: the time waits for the
    // answer (a moment) rather than being shown and then changing.
    private void AskCredits()
    {
        if (_endsAt is not { } line || Shell.Streams is not { } streams || _vm.Film is not { } film) return;
        if ((film.CurrentFile ?? film.Files.FirstOrDefault()) is not { } file || !PlayRequest.IsRemotePath(file.Path)) return;
        var asked = streams.CreditsStartAsync(file.Id);
        if (asked.IsCompleted) { Apply(); return; }
        line.Opacity = 0;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => line.Opacity = 1, CreditsWait);
        var ui = Avalonia.Threading.Dispatcher.UIThread;
        asked.ContinueWith(_ => ui.Post(Apply), System.Threading.Tasks.TaskScheduler.Default);

        void Apply()
        {
            if (asked.IsCompletedSuccessfully) _vm.CreditsStart = asked.Result;
            if (ReferenceEquals(_endsAt, line)) RefreshEndsAt(System.DateTime.Now);
            line.Opacity = 1;
        }
    }

    /// <summary>The time under "Ends at", or null when the page shows none (tests).</summary>
    public TextBlock? EndsAtText => _endsAt;

    private const int SynopsisLines = 4;

    protected override void Build()
    {
        _vm.Load();
        _endsAt = null;
        ShowPicture(_vm.Backdrop);
        if (_vm.Film is null) { Clear(FilmDetailsViewModel.Missing); return; }
        Clear();

        var name = NameText(_vm.Title, lines: 2);
        var actions = Games.HeroButtons.RowOf([.. _vm.PageActions.Select(a => Button(a.Icon, a.Label, false, () => Go(a.Target), a.Target)), Games.HeroButtons.Plus(OpenOptions)]);
        var buttons = Host.PageParts.Toolbar(actions);
        // From the buttons up: a short synopsis leaves no gap over them, a long one takes the room above.
        var words = new StackPanel
        {
            Spacing = T.Space.M,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal, T.ReferenceHeight - T.Floor.FilmButtonsY + T.Floor.HeroButtonsGap),
            Children = { name, MetaLine(MetaText(_vm.Details), _vm.Rating), SynopsisText(_vm.Overview, SynopsisLines) },
        };
        TitleLogo(name, _vm.Logo, T.Floor.FilmLogoWidth, T.Floor.FilmLogoHeight);
        var row = new Panel { Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.FilmButtonsY, T.SafeArea.Horizontal, 0), VerticalAlignment = VerticalAlignment.Top, Children = { buttons } };
        Body.Children.AddRange([new Host.ButtonLamp(this, T.Floor.DetailsLineY), words, row, OnTheFloor()]);
        AskCredits();
        if (_endsAt is not null) EndsAtClock().Start();
        else _endsAtClock?.Stop();
    }

    /// <summary>The facts, then who is in it and the series it belongs to on one quiet line.</summary>
    private StackPanel OnTheFloor()
    {
        var facts = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, value) in _vm.Facts) facts.Children.Add(Host.PageParts.Fact(label, value, "subtitle", out _));
        // Setting ShowEndTime: when it would end if played now, after how much is left of it.
        if (Shell.PlayerPreferences().ShowEndTime && _vm.EndsAt(System.DateTime.Now) is { } ends)
            facts.Children.Insert(1, Host.PageParts.Fact("Ends at", ends, "subtitle", out _endsAt));
        var floor = new StackPanel
        {
            Spacing = T.Space.M,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.DetailsLineY + T.Floor.FactsGap, T.SafeArea.Horizontal, 0),
            Children = { facts },
        };
        string people = string.Join(" · ", new[] { _vm.Cast, _vm.Collection }.Where(x => x is not null));
        if (people.Length > 0) floor.Children.Add(MetaText(people));
        return floor;
    }

    private void OpenOptions()
    {
        if (Host.FocusController.Focused(this) is Control from && OptionsFor(from) is { Choices.Count: > 0 } options) Host.Sheets.Open(from, "Options", options.Title, options.Choices);
    }
}
