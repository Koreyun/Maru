using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Library.Launching;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// One game: its banner under ink with the logo, one meta line (genres,
/// developer, year, time played) and Play, Achievements and "+" (the options, where favourites and
/// hide are); then a wood floor line with the facts on it (last played, size, controller, HDR,
/// store) and the synopsis. Further down: news, achievements, captures, screenshots (A opens them
/// full screen), the other facts and where it is installed. It is one sheet: it moves when focus
/// goes down to a row, or with the right stick, and Up to the buttons brings the banner back whole.
/// </summary>
public sealed class GameDetailsPage : KeptPage, IOptionsSource, IWordsByHintBar
{
    private readonly GamesContext _ctx;
    private readonly GameDetailsViewModel _vm;
    private readonly TopShelf _shelf = new();
    private readonly HeroButtons _buttons = new();
    private readonly ScrollViewer _scroll;
    // Fixed columns (Floor.FactWidth): every game's facts start at the same places.
    private readonly StackPanel _facts = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _moreFacts = new() { Orientation = Orientation.Horizontal, LineSpacing = T.Space.L };
    private readonly TextBlock _whole = Ui.Text("", "body secondary");
    private readonly StackPanel _about = new() { Spacing = T.Space.M, IsVisible = false };
    private Couch.Library.Games.AchievementSummary? _summary;
    private (Couch.Library.Games.Achievement Achievement, double Percent)? _rarest;
    private readonly TextBlock _folder = Ui.Text("", "caption tertiary");
    private readonly TextBlock _synopsis = Ui.Text("", "body secondary");
    private readonly StackPanel _shots = new() { Spacing = T.Space.M };
    // Your own screenshots (Steam, Xbox Game Bar, NVIDIA), found on the PC after the page opens.
    private readonly StackPanel _captures = new() { Spacing = T.Space.M, IsVisible = false };
    private IReadOnlyDictionary<string, DateTime>? _captureTimes; // when each capture was taken, read with the list
    // Your Steam achievements (Steam's own files on the PC), under the facts.
    private readonly StackPanel _achievements = new() { Spacing = T.Space.M, IsVisible = false };
    // What's new (Steam's news for the game), filled in when it arrives; hidden until then.
    private readonly StackPanel _news = new() { Spacing = T.Space.M, IsVisible = false };
    private readonly System.Threading.CancellationTokenSource _newsCancel = new();
    // Your completion status and stars (P7), above the synopsis; empty when you set neither.
    private readonly ContentControl _marks = new();
    private string? _heroArt;
    private readonly PageToast _toast = new();
    private int _builtVersion = -1;

    /// <summary>X anywhere on the page: the game's options (no Details: this is it).</summary>
    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) =>
        _vm.Game is { } g ? (g.Name, GameOptions.Choices(_ctx, g, details: false, origin: this, phone: true)) : null;

    public GameDetailsPage(GamesContext ctx, string gameId)
    {
        _ctx = ctx;
        // Open on your phone (X) is offered here: its QR maker warms up on a worker meanwhile.
        if (!ctx.Capture) Design.QrMatrix.Prewarm();
        _vm = new GameDetailsViewModel(ctx.Library, gameId);
        _vm.Hdr = ctx.TitleProfiles?.Get(Couch.Core.Profiles.TitleKeys.Game(gameId))?.Hdr;
        // With bigger text the hint bar beside it is wider, so the lines are as much shorter.
        _synopsis.MaxWidth = _whole.MaxWidth = T.Floor.DescriptionWidth / Design.ShellAccessibility.Current.TextScale;
        _synopsis.HorizontalAlignment = _whole.HorizontalAlignment = HorizontalAlignment.Left;
        // Two lines on the floor, beside the hint bar; a longer one is whole further down.
        _synopsis.MaxLines = SynopsisLines;
        _synopsis.TextTrimming = Avalonia.Media.TextTrimming.WordEllipsis;
        _synopsis.SizeChanged += (_, _) => _about.IsVisible = _synopsis.IsVisible && _synopsis.TextLayout.TextLines.Any(l => l.HasCollapsed);
        _about.Children.Add(PageParts.RowTitle("About"));
        _about.Children.Add(_whole);

        _shelf.Classes.Add("banner");
        _shelf.Floor = true;
        _shelf.VerticalAlignment = VerticalAlignment.Top;
        _shelf.Ambient = true;
        _shelf.Instant = ctx.Capture;
        _buttons.MorePressed += OpenOptions;
        _shelf.Content = _buttons.View;

        var onTheFloor = new StackPanel { Spacing = T.Floor.FactsGap, Children = { _facts, _synopsis } };
        var rest = new StackPanel
        {
            Spacing = T.Space.Xxl, // room between the parts
            Children = { _marks, _news, _achievements, _captures, _shots, _about, _moreFacts, _folder },
        };
        // The rest starts under the screen's edge, so the first screen is the banner, the floor and the
        // facts, with nothing cut by the hint bar.
        onTheFloor.MinHeight = T.ReferenceHeight - T.Floor.DetailsLineY - T.Floor.FactsGap - T.Space.Xxl;
        var below = new StackPanel
        {
            Spacing = T.Space.Xxl,
            Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.DetailsLineY + T.Floor.FactsGap, T.SafeArea.Horizontal, T.Size.HintBarReserve),
            Children = { onTheFloor, rest },
        };
        var line = new FloorLine { Margin = new Thickness(0, T.Floor.DetailsLineY, 0, 0) };
        // The top tabs, as on the space it came from: LB and RB keep showing where they go.
        var top = new TabBarRow(PageParts.TopTabs(ShellRoutes.Games), new StatusCorner(ctx.Capture, ctx.Log))
            { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0), VerticalAlignment = VerticalAlignment.Top, Ink = true };
        _scroll = Ui.Scroller(new Panel { Children = { _shelf, new ButtonLamp(this, T.Floor.DetailsLineY), line, below, top } }, horizontal: false);
        FocusScroller.SetManaged(_scroll, true);
        var root = new Panel { Children = { _scroll, _toast.View } };
        Design.Controls.Frost.SetSource(root, _shelf.Frost);
        Content = ScreenCanvas.Wrap(root);
        Ui.KeepFocusInView(this);
        AddHandler(GotFocusEvent, OnFocusMoved, Avalonia.Interactivity.RoutingStrategies.Bubble);
        _heroArt = _vm.Game is { } g ? GameArt.Shelf(g) : null;
        Ui.LoadShelf(_shelf, _heroArt, ctx, () => true);
        // The game's logo art in place of its name, as on Home.
        if (_vm.Game is { } lg && GameArt.Logo(lg) is { } logo) ctx.Images.LoadLogoInto(logo, T.Floor.BannerLogoWidth, _shelf.AwaitLogo());
        Build();
        LoadCaptures();
        LoadAchievements();
        LoadSize();
    }

    private bool _askedOnline;

    /// <summary>
    /// Steam's news and the rarest achievement, asked for as the page is first shown: one made ahead
    /// (ReadyPage) and never opened asks for nothing (GamePrefetch reads ahead, within its limits).
    /// </summary>
    private void LoadOnline()
    {
        if (_askedOnline) return;
        _askedOnline = true;
        if (_ctx.Capture || Couch.Shell.Host.ShellHost.Current is not { } host
            || !global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load().UseSteamStoreMetadata) return;
        LoadNews(true);
        LoadRarest();
    }

    /// <summary>The synopsis on the floor is this many lines; a longer one is whole under "About".</summary>
    private const int SynopsisLines = 2;

    /// <summary>The synopsis on the floor (tests).</summary>
    public TextBlock Synopsis => _synopsis;

    /// <summary>The page's own scroller (tests).</summary>
    public ScrollViewer Scroller => _scroll;

    /// <summary>Play, Achievements and "+" (tests).</summary>
    public HeroButtons Buttons => _buttons;

    /// <summary>The buttons show the banner whole; a row further down comes to the middle of the screen.</summary>
    private void OnFocusMoved(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Control c || _scroll.Content is not Visual sheet || !sheet.IsVisualAncestorOf(c)) return;
        if (_shelf.IsVisualAncestorOf(c)) { FocusScroller.GlideTo(_scroll, 0, 0); return; }
        if (FocusController.LayoutBox(c, sheet) is not { } box) return;
        FocusScroller.GlideTo(_scroll, 0, Couch.Core.Design.ScrollRule.Target(_scroll.Viewport.Height, _scroll.Extent.Height, box.CenterY, T.Motion.ScrollAnchorVertical));
    }

    /// <summary>The synopsis stands where the hint bar does while the banner is whole.</summary>
    Rect? IWordsByHintBar.WordsByHintBar
    {
        get
        {
            if (!_synopsis.IsVisible || FocusScroller.TargetOffset(_scroll).Y > 0.5 || _scroll.Content is not Visual sheet) return null;
            return _synopsis.TranslatePoint(default, sheet) is { } at
                ? new Rect(at, new Size(_synopsis.TextLayout.WidthIncludingTrailingWhitespace, _synopsis.Bounds.Height)) : null;
        }
    }

    private void OpenOptions()
    {
        if (OptionsFor(_buttons.More) is { Choices.Count: > 0 } options) Sheets.Open(_buttons.More, "Options", options.Title, options.Choices);
    }

    /// <summary>The game's size on the disk, from Steam's own file, on a worker.</summary>
    private void LoadSize()
    {
        if (_ctx.Capture || Couch.Shell.Host.ShellHost.Current is null || _vm.Game is not { } game) return;
        _ = Task.Run(() =>
        {
            if (Couch.Library.Games.SteamSize.OnDisk(game, new Couch.Library.Import.PhysicalLibraryFiles()) is { } size)
                Dispatcher.UIThread.Post(() => ShowSize(size), DispatcherPriority.Background);
        });
    }

    /// <summary>Adds the size to the facts (public for the page tests and screenshots).</summary>
    public void ShowSize(long bytes)
    {
        _vm.SizeBytes = bytes;
        FillFacts();
    }

    /// <summary>Your achievements for a Steam game, read from Steam's files on a worker (SteamAchievements; offline, no key).</summary>
    private void LoadAchievements()
    {
        if (_ctx.Capture || Couch.Shell.Host.ShellHost.Current is null || _vm.Game is not { Store: Couch.Library.Games.GameStore.Steam } game) return;
        if (GameCaptureFolders.Current.SteamPath is not { } steam) return;
        _achievementsRead = Task.Run(() =>
        {
            try
            {
                var summary = Couch.Library.Games.SteamAchievements.Read(steam, game.StoreId);
                if (summary is not null) Dispatcher.UIThread.Post(() => ShowAchievements(summary), DispatcherPriority.Background);
                return summary;
            }
            catch (Exception ex)
            {
                _ctx.Log.Warning("{Line:l}", $"game page: reading {game.Name}'s achievements failed ({ex.GetType().Name}: {ex.Message})");
                return null;
            }
        });
    }

    private Task<Couch.Library.Games.AchievementSummary?>? _achievementsRead;

    /// <summary>The rarest one you have, from Steam's public percentages (no key).</summary>
    private void LoadRarest()
    {
        if (_achievementsRead is not { } read || _vm.Game is not { } game) return;
        var ct = _newsCancel.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await read.ConfigureAwait(false) is not { Unlocked: > 0 } summary) return;
                var percent = await GameNews.RarityAsync(game.StoreId, ct).ConfigureAwait(false);
                if (Couch.Library.Games.SteamAchievementRarity.Rarest(summary, percent) is { } rare)
                    Dispatcher.UIThread.Post(() => ShowRarest(rare.Achievement, rare.Percent), DispatcherPriority.Background);
            }
            catch (Exception ex) { _ctx.Log.Warning("{Line:l}", $"game page: reading {game.Name}'s achievements failed ({ex.GetType().Name}: {ex.Message})"); }
        }, ct);
    }

    /// <summary>"Your rarest" under the count (public for the page tests).</summary>
    public void ShowRarest(Couch.Library.Games.Achievement a, double percent)
    {
        if (!_achievements.IsVisible || _achievements.Children.Count < 2) return;
        _rarest = (a, percent);
        _achievements.Children.Insert(2, RarestPart(a, percent));
    }

    /// <summary>
    /// "18 of 57" with a progress line, then the three you unlocked last (or, with none yet, three
    /// to aim for; hidden ones are never named). Public for the page tests.
    /// </summary>
    public void ShowAchievements(Couch.Library.Games.AchievementSummary summary)
    {
        _summary = summary;
        _rarest = null;
        _achievements.Children.Clear();
        _achievements.Children.Add(PageParts.RowTitle("Achievements"));
        foreach (var part in AchievementParts(summary)) _achievements.Children.Add(part);
        _achievements.IsVisible = true;
        SetButtons();
    }

    private static IEnumerable<Control> AchievementParts(Couch.Library.Games.AchievementSummary summary)
    {
        var count = Ui.Text($"{summary.Unlocked:N0} of {summary.Total:N0}", "subtitle numeric");
        var bar = new CouchProgressBar { Value = summary.Fraction, Width = T.Size.TileWideWidth, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        yield return new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { count, bar } };
        bool any = summary.Latest.Count > 0;
        var list = any ? summary.Latest : summary.Next;
        if (list.Count > 0) yield return Ui.Label(any ? "Unlocked last" : "To aim for");
        var now = DateTime.UtcNow;
        foreach (var a in list)
        {
            string when = a.UnlockedUtc is { } at ? GameText.LastPlayed(at, now) : "";
            var name = Ui.Text(when.Length > 0 ? $"{a.Name} · {when}" : a.Name, "body");
            var desc = Ui.Text(a.Description, "caption tertiary");
            desc.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            desc.MaxLines = 2;
            desc.IsVisible = a.Description.Length > 0;
            yield return new StackPanel { Spacing = T.Space.Xs, MaxWidth = T.Size.TopShelfTextWidth, HorizontalAlignment = HorizontalAlignment.Left, Children = { name, desc } };
        }
    }

    private static StackPanel RarestPart(Couch.Library.Games.Achievement a, double percent) =>
        new() { Spacing = T.Space.Xs, Children = { Ui.Label("Your rarest"), Ui.Text(GameNews.RarestLine(a, percent), "body") } };

    /// <summary>The Achievements button: the same as further down the page, at once, in a dialog.</summary>
    private void ReadAchievements()
    {
        if (_summary is not { } summary) return;
        var parts = new StackPanel { Spacing = T.Space.M, MaxWidth = T.Size.TopShelfTextWidth };
        foreach (var part in AchievementParts(summary)) parts.Children.Add(part);
        if (_rarest is { } r) parts.Children.Insert(1, RarestPart(r.Achievement, r.Percent));
        ShowDialog("Achievements", parts);
    }

    /// <summary>The design system's dialog with Done (or B) over the page.</summary>
    private void ShowDialog(string title, Control content)
    {
        if (Host.Sheets.FrameOf(this) is not { } frame) return;
        var done = new CouchButton { Content = "Done" };
        done.Classes.Add("primary");
        done.Click += (_, _) => frame.CloseOverlay();
        var dialog = new CouchDialog { Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve), Title = title, Content = content, Actions = done };
        var view = new ContentControl { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Content = dialog };
        frame.OpenOverlay(view, done, closed: () => dialog.IsOpen = false);
        Dispatcher.UIThread.Post(() => dialog.IsOpen = true, DispatcherPriority.Render);
    }

    private const int MaxPostLength = 900;

    /// <summary>A news post in full, in the design system's dialog: its title, what Steam sent, and Done (or B).</summary>
    private void ReadPost(Couch.Library.Metadata.SteamNewsItem item)
    {
        // Steam cuts posts at 600 characters; capped here too, so the dialog never outgrows the screen.
        string all = item.Body.Length > 0 ? item.Body : item.Excerpt;
        var text = Ui.Text(all.Length > MaxPostLength ? all[..MaxPostLength].TrimEnd() + "…" : all, "body");
        text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        ShowDialog(item.Title, new StackPanel { Spacing = T.Space.M, MaxWidth = T.Size.TopShelfTextWidth, Children = { Ui.Text(GameNews.When(item, _vm.Game?.LastPlayedUtc, DateTime.UtcNow), "caption tertiary"), text } });
    }

    /// <summary>Your captures of this game (GameCaptures), looked for on a worker once per page; the row shows only when there are some.</summary>
    private void LoadCaptures()
    {
        // Only in the running shell: pages built by tests and captures never read this PC's files.
        if (_ctx.Capture || Couch.Shell.Host.ShellHost.Current is null || _vm.Game is not { } game) return;
        var where = GameCaptureFolders.Current;
        _ = Task.Run(() =>
        {
            try
            {
                var found = Couch.Library.Games.GameCaptures.FindTaken(game, where);
                if (found.Count > 0)
                    Dispatcher.UIThread.Post(() => ShowCaptures([.. found.Select(f => f.Path)], found.ToDictionary(f => f.Path, f => f.TakenUtc, StringComparer.OrdinalIgnoreCase)), DispatcherPriority.Background);
            }
            catch (Exception ex) { _ctx.Log.Warning("{Line:l}", $"game page: looking for {game.Name}'s captures failed ({ex.GetType().Name}: {ex.Message})"); }
        });
    }

    /// <summary>Your captures as a row like the store's screenshots: A opens them full screen (public for the page tests).</summary>
    public void ShowCaptures(IReadOnlyList<string> files, IReadOnlyDictionary<string, DateTime>? taken = null)
    {
        _captureTimes = taken;
        _captures.Children.Clear();
        _captures.IsVisible = files.Count > 0;
        if (files.Count == 0) return;
        _captures.Children.Add(PageParts.RowTitle("Your captures"));
        _captures.Children.Add(ShotRow(files, "capture:"));
    }

    public string GameId => _vm.GameId;

    /// <summary>
    /// What's new: the game's latest Steam posts (GameNews), asked off the interface thread once
    /// per page and shown when they arrive, above the facts. Nothing is shown without them.
    /// </summary>
    private void LoadNews(bool on)
    {
        if (_ctx.Capture || _vm.Game is not { } game) return;
        if (!GameNews.Applies(game, on)) return;
        var ct = _newsCancel.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var items = await GameNews.LatestAsync(game, ct).ConfigureAwait(false);
                if (items.Count == 0 || ct.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() => ShowNews(items, game.LastPlayedUtc), DispatcherPriority.Background);
            }
            catch (Exception ex) { _ctx.Log.Warning("{Line:l}", $"game page: {game.Name}'s news failed ({ex.GetType().Name}: {ex.Message})"); }
        }, ct);
    }

    /// <summary>Shows these posts under "What's new" (public for the page tests; the page calls it when Steam answers).</summary>
    public void ShowNews(IReadOnlyList<Couch.Library.Metadata.SteamNewsItem> items, DateTime? lastPlayed)
    {
        _news.Children.Clear();
        _news.Children.Add(PageParts.RowTitle("What's new"));
        var now = DateTime.UtcNow;
        foreach (var item in items)
        {
            // A focusable row (the design system's list row): its first lines, and A reads it all.
            var row = new CouchListRow { Title = item.Title, Value = item.Excerpt.Length > 0 ? item.Excerpt : null, ValueBelow = true, ShowChevron = true, Tag = "news:" + item.Title };
            HintText.SetActivate(row, "Read");
            var post = item;
            row.Click += (_, _) => ReadPost(post);
            _news.Children.Add(new StackPanel
            {
                Spacing = T.Space.Xs,
                MaxWidth = T.Size.TopShelfTextWidth,
                HorizontalAlignment = HorizontalAlignment.Left,
                Children = { Ui.Text(GameNews.When(item, lastPlayed, now), "caption tertiary"), row },
            });
        }
        _news.IsVisible = true;
    }

    protected override void Wake()
    {
        _ctx.Library.Changed += OnLibraryChanged;
        if (_ctx.Play is { } play) play.Finished += OnGameFinished;
        if (_builtVersion != _ctx.Library.Version) Rebuild();
        LoadOnline();
    }

    protected override void Sleep()
    {
        _ctx.Library.Changed -= OnLibraryChanged;
        if (_ctx.Play is { } play) play.Finished -= OnGameFinished;
    }

    private void OnLibraryChanged() => Rebuild();

    private void OnGameFinished(Library.Games.Game game, GameRunResult result)
    {
        if (!string.Equals(game.Id, _vm.GameId, StringComparison.OrdinalIgnoreCase)) return;
        if (!result.Launched) _toast.Show($"{Couch.Core.Brand.AppName} could not start {game.Name}.", ToastKind.Error);
        else if (result.Reason == GameEndReason.NeverStarted) _toast.Show($"{game.Name} did not start.", ToastKind.Error);
    }

    /// <summary>P4: after Edit game (or Reset to automatic) the hero and logo may be other pictures now.</summary>
    private void ReloadEditedArt()
    {
        if (_vm.Game is not { } g) return;
        string? hero = GameArt.Shelf(g);
        if (hero != _heroArt && _shelf.ArtworkPath == _heroArt)
        {
            _heroArt = hero;
            Ui.LoadShelf(_shelf, hero, _ctx, () => true);
        }
        if (GameArt.Logo(g) is { } logo) _ctx.Images.LoadLogoInto(logo, T.Floor.BannerLogoWidth, _shelf.AwaitLogo());
        else _shelf.Logo = null;
    }

    private void Rebuild()
    {
        if (_vm.Game is null) { _ctx.GoBack(); return; }
        ReloadEditedArt();
        // The buttons stay the same controls, so focus stays where it is.
        Build();
    }

    private void SetButtons() => _buttons.Set(HeroButtons.Play, HeroButtons.Play, Play,
        _summary is null ? null : ReadAchievements, enabled: _vm.CanPlay && _ctx.Play?.IsPlaying != true, second: "Achievements");

    private void FillFacts()
    {
        Fill(_facts, _vm.Facts, "subtitle");
        Fill(_moreFacts, _vm.MoreFacts, "body");
        _moreFacts.IsVisible = _moreFacts.Children.Count > 0;
        static void Fill(Panel into, IReadOnlyList<GameFact> facts, string style)
        {
            into.Children.Clear();
            foreach (var fact in facts) into.Children.Add(PageParts.Fact(fact.Label, fact.Value, style, out _));
        }
    }

    private void Build()
    {
        _builtVersion = _ctx.Library.Version;
        _shelf.Title = _vm.Title;
        _shelf.Details = _vm.Details.Length > 0 ? _vm.Details : null;
        _marks.Content = _vm.Game is { } marked ? GameMarkText.Chips(_ctx.Marks.Of(marked.Id)) : null;
        _marks.IsVisible = _marks.Content is not null;
        _synopsis.Text = _vm.Game is { Installed: false } ? "Not installed. Install it in its store, then refresh the library." : _vm.Synopsis;
        _synopsis.IsVisible = _synopsis.Text is { Length: > 0 };
        _whole.Text = _vm.Synopsis;
        SetButtons();
        FillFacts();
        BuildScreenshots();
        _folder.Text = _vm.InstallFolder is { Length: > 0 } dir ? Couch.Core.Support.PlainWords.InstalledOn(dir) : null;
        _folder.IsVisible = _folder.Text is not null;
    }

    /// <summary>
    /// The store's screenshots as a row of 16:9 tiles (the same size as Home's): A shows one in
    /// the hero above, B (or A again on it) goes back to the game's own art.
    /// </summary>
    private void BuildScreenshots()
    {
        var shots = _vm.Screenshots;
        // The same pictures stay: made again on every library change, the cursor fell off them to the top.
        if (_shownShots is not null && _shownShots.SequenceEqual(shots)) return;
        _shownShots = [.. shots];
        _shots.Children.Clear();
        _shots.IsVisible = shots.Count > 0;
        if (shots.Count == 0) return;
        _shots.Children.Add(PageParts.RowTitle("Screenshots"));
        _shots.Children.Add(ShotRow(shots, "shot:"));
    }

    private System.Collections.Generic.List<string>? _shownShots;

    /// <summary>A row of 16:9 picture tiles: A opens them full screen at that one.</summary>
    private Control ShotRow(IReadOnlyList<string> pictures, string tag)
    {
        var row = PageParts.TileRow();
        foreach (var path in pictures)
        {
            // Big enough to see: two
            // across, as Watch's Up next cards, decoded at that size.
            var tile = new CouchTile { Tag = tag + path, Width = T.Size.TileFeatureWidth, Height = T.Size.TileFeatureHeight, Classes = { "feature" } };
            HintText.SetActivate(tile, "View");
            _ctx.Images.LoadInto(path, T.Size.TileFeatureWidth, bmp => tile.Source = bmp);
            int at = row.Children.Count;
            // A opens them full screen at this one: Left and Right through the rest, B back here.
            tile.Click += (_, _) => PictureViewer.Open(this, pictures, at, _ctx.Images,
                taken: tag == "capture:" ? p => _captureTimes is { } t && t.TryGetValue(p, out var when) ? when : null : null);
            row.Children.Add(tile);
        }
        // Room after the last tile so the row can stop with it in the first column's place.
        row.Margin = new Thickness(0, 0, T.Size.RowEndRoom, T.Space.L);
        var scroller = Ui.Scroller(row, horizontal: true);
        PageParts.FadeLeadingEdge(scroller);
        return scroller;
    }

    private void Play()
    {
        if (_ctx.Play is null || _vm.Game is not { } game) return;
        _ = _ctx.Play.PlayAsync(game);
    }
}
