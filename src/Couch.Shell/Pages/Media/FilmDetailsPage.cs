using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Design.Controls;
using Couch.Shell.Gallery;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// A film: its fanart full-bleed, the poster, the certification's badge and the meta line (year,
/// genres, length, rating), the overview when it was matched online, the leading cast and its
/// collection, and Play, or Resume from mm:ss and Play from start.
/// </summary>
public sealed class FilmDetailsPage : MediaPage
{
    private readonly FilmDetailsViewModel _vm;
    private readonly Backdrop _backdrop = new();

    public FilmDetailsPage(MediaShell shell, long filmId) : base(shell) => _vm = new FilmDetailsViewModel(shell.Library, filmId, shell.Rules);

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

    // "Ends at" (ShowEndTime) moves on with the clock while the page is open: the text that carries
    // it and how it is worded, and a cheap timer that runs only while the page shows one.
    private (TextBlock Text, System.Func<string, string> Words)? _endsAtLine;
    private Avalonia.Threading.DispatcherTimer? _endsAtClock;

    private TextBlock LeftLine(string? endsAt)
    {
        string? left = MediaText.Left(_vm.Film!.State);
        var t = G.Text(string.Join(" · ", new[] { left, endsAt }.Where(x => x is not null)), "caption secondary");
        if (endsAt is not null) _endsAtLine = (t, e => left is null ? e : $"{left} · {e}");
        return t;
    }

    private static void InTextColumn(TextBlock t)
    {
        t.MaxWidth = T.Size.TopShelfTextWidth;
        t.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private Avalonia.Threading.DispatcherTimer EndsAtClock()
    {
        if (_endsAtClock is null)
        {
            _endsAtClock = new Avalonia.Threading.DispatcherTimer { Interval = System.TimeSpan.FromSeconds(15) };
            _endsAtClock.Tick += (_, _) => RefreshEndsAt(System.DateTime.Now);
            AttachedToVisualTree += (_, _) => { if (_endsAtLine is not null) { RefreshEndsAt(System.DateTime.Now); _endsAtClock.Start(); } };
            DetachedFromVisualTree += (_, _) => _endsAtClock.Stop();
        }
        return _endsAtClock;
    }

    /// <summary>Says "Ends at" again for <paramref name="localNow"/> (the timer; tests). Nothing when the page shows none.</summary>
    public void RefreshEndsAt(System.DateTime localNow)
    {
        if (_endsAtLine is not { } line || _vm.EndsAt(localNow) is not { } e) return;
        string text = line.Words(e);
        if (line.Text.Text != text) line.Text.Text = text;
    }

    /// <summary>How long "Ends at" keeps its place unseen for a server to say where the credits start, before the whole length is shown.</summary>
    private static readonly System.TimeSpan CreditsWait = System.TimeSpan.FromSeconds(1);

    // A Plex film ends where its credits start, when the server knows: the time waits for the
    // answer (a moment) rather than being shown and then changing.
    private void AskCredits()
    {
        if (_endsAtLine is not { } line || Shell.Streams is not { } streams || _vm.Film is not { } film) return;
        if ((film.CurrentFile ?? film.Files.FirstOrDefault()) is not { } file || !PlayRequest.IsRemotePath(file.Path)) return;
        var asked = streams.CreditsStartAsync(file.Id);
        if (asked.IsCompleted) { Apply(); return; }
        line.Text.Opacity = 0;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => line.Text.Opacity = 1, CreditsWait);
        var ui = Avalonia.Threading.Dispatcher.UIThread;
        asked.ContinueWith(_ => ui.Post(Apply), System.Threading.Tasks.TaskScheduler.Default);

        void Apply()
        {
            if (asked.IsCompletedSuccessfully) _vm.CreditsStart = asked.Result;
            if (_endsAtLine?.Text == line.Text) RefreshEndsAt(System.DateTime.Now);
            line.Text.Opacity = 1;
        }
    }

    /// <summary>The text that carries "Ends at", or null (tests).</summary>
    public TextBlock? EndsAtText => _endsAtLine?.Text;

    protected override void Build()

    {
        _vm.Load();
        Canvas.Children.Clear();
        Canvas.Children.Add(_backdrop);
        _backdrop.Show(Shell.Artwork, _vm.Backdrop);
        if (_vm.Film is null)
        {
            Canvas.Children.Add(EmptyNotice(FilmDetailsViewModel.Missing));
            return;
        }

        // Five lines of synopsis, or fewer when bigger text would make them taller than five standard lines.
        var (text, details, title, overview) = HeroText(lines: Design.ShellAccessibility.Current.Lines(5, 5 * T.Type.Body.LineHeight, T.Type.Body));
        // Setting ShowEndTime: when it would end if played now; on its own line above the buttons, beside "42 min left" on a started film.
        // In the meta line it was the first thing cut ("Ends at …", seen on a TV 2026-12-15).
        string? endsAt = Shell.PlayerPreferences().ShowEndTime ? _vm.EndsAt(System.DateTime.Now) : null;
        SetText(details, _vm.Details);
        _endsAtLine = null;
        // The meta line (badges, year, genres, length, score) may run on to the safe margin; what is
        // read as a paragraph keeps the text column's width.
        text.MaxWidth = T.ReferenceWidth - 2 * T.SafeArea.Horizontal;
        foreach (var t in new[] { title, overview }) InTextColumn(t);
        // The certification as the badge before the meta line.
        int at = text.Children.IndexOf(details);
        text.Children.RemoveAt(at);
        text.Children.Insert(at, MetaLine(details, _vm.Rating, _vm.Quality));
        title.Text = _vm.Title;
        TitleLogo(title, _vm.Logo);
        SetText(overview, _vm.Overview);
        // Who is in it, and the series it belongs to: one quiet line each, after the synopsis.
        foreach (var line in new[] { _vm.Cast, _vm.Collection })
        {
            if (line is null) continue;
            var t = G.Text(line, "body tertiary");
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            InTextColumn(t);
            text.Children.Add(t);
        }

        if (_vm.Progress is { } p)
        {
            text.Children.Add(new StackPanel
            {
                Spacing = T.Space.Xs,
                Margin = new Thickness(0, T.Space.M, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    new CouchProgressBar { Value = p, Width = T.Size.TileWideWidth },
                    LeftLine(endsAt),
                },
            });
        }
        else if (endsAt is not null)
        {
            var ends = LeftLine(endsAt);
            ends.Margin = new Thickness(0, T.Space.M, 0, 0);
            text.Children.Add(ends);
        }
        AskCredits();
        if (_endsAtLine is not null) EndsAtClock().Start();
        else _endsAtClock?.Stop();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Margin = new Thickness(0, T.Space.Xl, 0, 0) };
        foreach (var a in _vm.PageActions) actions.Children.Add(Button(a.Icon, a.Label, a.IsPrimary, () => Go(a.Target), a.Target));
        text.Children.Add(actions);
        text.VerticalAlignment = VerticalAlignment.Bottom;

        // Full bleed (visual upgrade 4): the backdrop is the page and the words stand bottom left
        // over its scrims, as the Apple TV app's product page; no poster beside them.
        text.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical + T.Space.Huge, T.SafeArea.Horizontal, T.Size.HintBarReserve); // the actions end above the hint bar
        Canvas.Children.Add(text);
    }
}
