using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Media.Spotify;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Music;

/// <summary>What the Music pages share: the music itself, the covers, and the way to the other pages.</summary>
public sealed class MusicContext
{
    public required MusicSession Session { get; init; }
    public required ArtworkLoader Artwork { get; init; }
    public Action<string, object?> Navigate { get; init; } = (_, _) => { };

    /// <summary>Rendering offscreen for screenshots: no clock, nothing read again, no focus moves.</summary>
    public bool Capture { get; init; }

    /// <summary>A square cover for something to play: A plays it.</summary>
    public CouchTile Cover(SpotifyTile item, Action play)
    {
        var tile = new CouchTile { Title = item.Title, Subtitle = item.Subtitle, Tag = item.Uri };
        Artwork.Now(item.Art, T.Floor.Square.FocusWidth, img => tile.Source = img);
        HintText.SetActivate(tile, "Play");
        tile.Click += (_, _) => play();
        return tile;
    }

    /// <summary>X on something to play.</summary>
    public (string Title, IReadOnlyList<MenuChoice> Choices) Options(SpotifyTile item, Action play)
    {
        var choices = new List<MenuChoice> { new("Play", "IconPlay", play) };
        if (item.Kind is SpotifyKind.Album or SpotifyKind.Playlist)
        {
            choices.Add(new("Shuffle", "IconShuffle", () => _ = Session.PlayAsync(item, shuffle: true)));
            choices.Add(new("See songs", "IconMenu", () => Navigate(MusicRoute.SongsKey, item)));
        }
        return (item.Title, choices);
    }
}

/// <summary>
/// The Music tab: the album that plays stands large on a floor with its lamp, the song and its
/// buttons beside it; under it one shelf of covers at a time, Recently played, Playlists and Liked
/// songs. A plays a cover on this PC's own Spotify app; X has Shuffle and See songs; Y searches
/// Spotify. Signed out, the page is the way to the sign-in.
/// </summary>
public sealed class MusicPage : UserControl, INavActionHandler, IOptionsSource, IInitialFocus, IWordsByHintBar, IInkFoot
{
    private readonly MusicContext _ctx;
    private readonly MusicSession _music;
    private readonly NowPlayingStand _stand = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.MusicLineY - T.Floor.MusicArt, 0, 0),
    };
    private readonly FloorDeck _deck;
    private readonly TextBlock _where = Line("caption tertiary"), _title = Line("headline"), _artist = Line("subtitle secondary");
    private readonly CouchSliderRow _seek = new() { Minimum = 0, Width = T.Floor.MusicSeekWidth, HorizontalAlignment = HorizontalAlignment.Left, Classes = { "bare" } };
    private readonly CouchButton _shuffle, _previous, _play, _next, _repeat, _speaker;
    private readonly Panel _player;
    // In the shelves' place while there are none: what will stand there, on the same floor.
    private readonly TextBlock _noShelves = Ui.Text("", "body secondary");
    private readonly Panel _bare;
    private readonly ContentControl _empty = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private SpotifyShelves? _built;
    private bool _builtRead;
    private string? _art;

    public MusicPage(MusicContext ctx)
    {
        _ctx = ctx;
        _music = ctx.Session;
        _deck = new FloorDeck(T.Floor.Square, T.Floor.MusicShelfLineY) { Instant = ctx.Capture };
        _shuffle = Round("IconShuffle", "Shuffle", _music.ToggleShuffle);
        _previous = Round("IconPrevious", "Previous", _music.Previous);
        _play = Round("IconPlay", "Play", _music.PlayPause);
        _play.Classes.Add("hero");
        _next = Round("IconNext", "Next", _music.Next);
        _repeat = Round("IconRepeat", "Repeat", _music.NextRepeat);
        _speaker = Round("IconSound", "Speakers", PickSpeaker);
        _seek.Formatter = _ => Time(_music.Now?.Duration ?? default);
        _seek.StepBy = _music.Seek;
        _seek.Click += (_, _) => _music.PlayPause();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.M, HorizontalAlignment = HorizontalAlignment.Left,
            Children = { _shuffle, _previous, _play, _next, _repeat, _speaker } };
        buttons.Classes.Add("hero-buttons");
        // At Larger text the name is one step down and the lines stand closer, so they end above the seek bar beside the same album.
        bool larger = Design.ShellAccessibility.Current.TextSize == Couch.Core.Design.TextSize.Larger;
        _title.Classes.Set("headline", !larger);
        _title.Classes.Set("title", larger);
        var words = new StackPanel { Spacing = larger ? T.Space.Xxs : T.Space.Xs, Children = { _where, _title, _artist } };
        // The words from the top, the buttons from the floor up, their sill clear of it: nothing moves when the seek bar comes or goes.
        var foot = new StackPanel { Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, T.Space.Xl), Children = { _seek, PageParts.Toolbar(buttons) } };
        foot.Classes.Add("hero-area");
        // The row's own padding hangs out to the left, so its bar starts under the title.
        _seek.Margin = new Thickness(-ScreenCanvas.Resource<Thickness>("PaddingSliderRow").Left, 0, 0, 0);
        var side = new Panel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Height = T.Floor.MusicLineY - T.Floor.MusicHeroY,
            Margin = new Thickness(T.SafeArea.Horizontal + T.Floor.MusicArt + T.Space.Xxxl, T.Floor.MusicHeroY, T.SafeArea.Horizontal, 0),
            Children = { words, foot },
        };
        var floor = new FloorLine(wood: true) { Margin = new Thickness(0, T.Floor.MusicLineY, 0, 0) };
        _noShelves.VerticalAlignment = VerticalAlignment.Bottom;
        _noShelves.Margin = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal, T.ReferenceHeight - T.Floor.MusicShelfLineY + T.Space.L);
        _bare = new Panel { IsVisible = false, IsHitTestVisible = false, Children = { _noShelves, new FloorLine(wood: true) { Margin = new Thickness(0, T.Floor.MusicShelfLineY, 0, 0) } } };
        _player = new Panel { Children = { _stand, floor, side, _bare, _deck } };
        Tabs = PageParts.TopTabs(ShellRoutes.Music);
        var top = new TabBarRow(Tabs, new StatusCorner(ctx.Capture, _music.Log)) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0) };
        Content = ScreenCanvas.Wrap(new Panel { Children = { _player, _empty, top } });
        Ui.KeepFocusInView(this);
        _clock.Tick += (_, _) => ShowPlace();
        Show();
        ShowShelves();
    }

    /// <summary>The top tabs (tests).</summary>
    public CouchTabBar Tabs { get; }

    /// <summary>The shelves (tests).</summary>
    public FloorDeck Deck => _deck;

    /// <summary>What stands in the shelves' place while there are none, or null (tests).</summary>
    public string? NoShelves => _bare.IsVisible ? _noShelves.Text : null;

    /// <summary>The song's name as shown (tests).</summary>
    public string Title => _title.Text ?? "";

    public CouchButton PlayButton => _play;
    public MusicSession Session => _music;
    public CouchSliderRow SeekBar => _seek;

    /// <summary>The notice in place of the page (signed out), or null (tests).</summary>
    public CouchNotice? Notice => _empty.IsVisible ? _empty.Content as CouchNotice : null;

    public InputElement? InitialFocus => _empty.IsVisible ? (_empty.Content as Control)?.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault() : _play;

    /// <summary>The seek bar with focus owns Left and Right; Up from the first shelf always comes to Play, wherever along it focus was.</summary>
    public bool HandleAction(NavAction action)
    {
        var focused = FocusController.Focused(this);
        if (focused is CouchSliderRow seek) return seek.HandleAction(action);
        if (action != NavAction.Up || _deck.ShownRow != 0 || focused is null || !_deck.IsVisualAncestorOf(focused)) return false;
        CouchSounds.Player.Play(Couch.Core.Design.UiSound.Move);
        return _play.Focus(NavigationMethod.Directional);
    }

    Rect? IWordsByHintBar.WordsByHintBar => _player.IsVisible ? _deck.NameBox : null;

    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) =>
        focused is CouchTile { Tag: string uri } && Find(uri) is { } item ? _ctx.Options(item, () => Play(item)) : null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _music.Changed += Show;
        _music.ShelvesChanged += ShowShelves;
        _music.Said += Say;
        Show();
        ShowShelves();
        if (_ctx.Capture) return;
        _music.Start();
        _clock.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _music.Changed -= Show;
        _music.ShelvesChanged -= ShowShelves;
        _music.Said -= Say;
        _music.Stop();
        _clock.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Say(string words) => Sheets.FrameOf(this)?.ShowToast(words, ToastKind.Error);

    // ---- what plays ----

    private void Show()
    {
        bool signedIn = _music.SignedIn;
        if (_empty.IsVisible == signedIn || _empty.Content is null && !signedIn)
        {
            _empty.IsVisible = !signedIn;
            _empty.Content = signedIn ? null : EmptyStateView.Build(
                new EmptyState("Music from Spotify", "Play your playlists from the sofa. Connect your Spotify Premium account once, at the desk.", NoticeKind.Info, EmptyAction.SignInToMusic),
                _ => _ctx.Navigate(MusicRoute.SignInKey, null));
            _player.IsVisible = signedIn;
            if (IsLoaded && !_ctx.Capture) Dispatcher.UIThread.Post(() => InitialFocus?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);
        }
        if (!signedIn) return;

        var now = _music.Now;
        string before = _title.Text ?? "";
        _title.Text = now?.Title ?? (_music.Starting ? "Starting…" : _music.Known || _music.Problem is not null ? "Nothing playing" : "");
        _artist.Text = now?.Artist ?? (_music.Starting ? "Opening Spotify on this PC." : _music.Known ? PickWords : "");
        // Another song's words fade in where the last one's stood, with its cover.
        if (before.Length > 0 && before != _title.Text && IsLoaded && !_ctx.Capture) foreach (var line in new[] { _title, _artist }) Design.CouchMotion.Arrive(line);
        string device = now?.Device is { } d ? "Playing on " + (_music.IsThisPc(d) ? "this PC" : d.Name) : "";
        _where.Text = _music.Problem ?? (_music.UpNext is { } next && device.Length > 0 ? device + " · Next: " + next : device);
        // Why Spotify is not answering is worth reading from the sofa; the device in use is not.
        _where.Classes.Set("tertiary", _music.Problem is null);
        _where.Classes.Set("secondary", _music.Problem is not null);
        ShowNoShelves();
        bool playing = now?.Playing == true;
        _stand.Playing = playing;
        SetIcon(_play, playing ? "IconPause" : "IconPlay", playing ? "Pause" : "Play");
        HintText.SetActivate(_seek, playing ? "Pause" : "Play");
        _shuffle.Classes.Set("on", now?.Shuffle == true);
        SetIcon(_shuffle, "IconShuffle", now?.Shuffle == true ? "Shuffle off" : "Shuffle");
        _repeat.Classes.Set("on", now is { Repeat: not SpotifyRepeat.Off });
        SetIcon(_repeat, now?.Repeat == SpotifyRepeat.Track ? "IconRepeatOne" : "IconRepeat",
            now?.Repeat switch { SpotifyRepeat.Context => "Repeat this song", SpotifyRepeat.Track => "Repeat off", _ => "Repeat" });
        var focused = FocusController.Focused(this);
        _seek.IsVisible = now is not null && now.Duration > TimeSpan.Zero;
        foreach (var b in new[] { _shuffle, _previous, _next, _repeat }) b.IsEnabled = now is not null;
        // The music ended under the cursor: on to Play, which always works.
        if (focused is not null && (!focused.IsEffectivelyEnabled || !focused.IsEffectivelyVisible)) _play.Focus(NavigationMethod.Directional);
        ShowPlace();
        if (_art == now?.Art && (_art is null || _stand.Source is not null)) return;
        string? art = _art = now?.Art;
        // The last cover stays until the next one is read, so a new song never flashes an empty stand.
        _ctx.Artwork.Now(art, T.Floor.MusicArt, img => { if (_art == art) _stand.Source = img; });
    }

    private void ShowPlace()
    {
        if (_music.Now is not { } now) return;
        var at = _music.Position;
        _seek.Maximum = Math.Max(1, (int)now.Duration.TotalSeconds);
        _seek.Number = (int)at.TotalSeconds;
        _seek.Title = Time(at);
        _seek.Value = Time(now.Duration); // also when the number stayed
    }

    /// <summary>"3:05", or "1:02:05" for an episode.</summary>
    internal static string Time(TimeSpan t) => t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", System.Globalization.CultureInfo.InvariantCulture);

    private async void PickSpeaker()
    {
        var devices = await _music.DevicesAsync();
        if (!IsLoaded) return;
        if (devices.Count == 0) { Say("No speakers found. Open Spotify on this PC or your phone first."); return; }
        Sheets.Pick(this, "Music", "Play on", [.. devices.Select(d => new SheetChoice(_music.IsThisPc(d) ? "This PC" : d.Name, d.Active, () => _ = _music.MoveToAsync(d)))]);
    }

    // ---- the shelves ----

    private void ShowShelves()
    {
        var s = _music.Shelves;
        if (_built is { } b && _builtRead == _music.ShelvesRead && b.Recent.SequenceEqual(s.Recent) && b.Playlists.SequenceEqual(s.Playlists) && b.Liked.SequenceEqual(s.Liked)) return;
        _built = s;
        _builtRead = _music.ShelvesRead;
        var focused = IsLoaded ? (FocusController.Focused(this) as CouchTile)?.Tag as string : null;
        var rows = new List<(string, IReadOnlyList<Control>)>();
        Add("Recently played", s.Recent);
        Add("Playlists", s.Playlists);
        Add("Liked songs", s.Liked);
        // Being read for the first time: placeholders where the covers will be, so nothing moves.
        if (rows.Count == 0 && !_music.ShelvesRead) rows.Add(("Recently played", EmptyStateView.FloorPlaceholders(T.Floor.Square)));
        _deck.SetRows(rows, focused);
        ShowNoShelves();
        if (focused is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            var row = _deck.ShownRow < _deck.RowBlocks.Count ? _deck.RowBlocks[_deck.ShownRow] : null;
            ((InputElement?)row?.CurrentCover ?? _play).Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Background);

        void Add(string title, IReadOnlyList<SpotifyTile> items)
        {
            if (items.Count > 0) rows.Add((title, [.. items.Select(i => (Control)_ctx.Cover(i, () => Play(i)))]));
        }
    }

    // Nothing is pointed at below while nothing stands there.
    private string PickWords => _deck.RowBlocks.Count > 0 ? "Pick something below, or search for it." : "Search for something to play.";

    private void ShowNoShelves()
    {
        _bare.IsVisible = _deck.RowBlocks.Count == 0;
        _noShelves.Text = _music.Problem is null ? "What you play on Spotify, your playlists and your liked songs show up here."
            : "Your music shows up here once Spotify answers.";
        if (_music is { Now: null, Starting: false, Known: true }) _artist.Text = PickWords;
    }

    private SpotifyTile? Find(string uri)
    {
        var s = _music.Shelves;
        return s.Recent.Concat(s.Playlists).Concat(s.Liked).FirstOrDefault(i => i.Uri == uri);
    }

    // A liked song goes on to the liked songs after it; anything else plays as it is.
    private void Play(SpotifyTile item) =>
        _ = item.Kind == SpotifyKind.Track && _music.Shelves.Liked.Contains(item) ? _music.PlaySongsAsync(_music.Shelves.Liked, item) : _music.PlayAsync(item);

    // ---- parts ----

    private static TextBlock Line(string classes)
    {
        var t = Ui.Text("", classes);
        t.TextWrapping = TextWrapping.NoWrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    private static CouchButton Round(string icon, string name, Action press)
    {
        var b = Ui.Button(new PathIcon { Width = T.Size.IconSize, Height = T.Size.IconSize }, press);
        b.Classes.Add("round");
        SetIcon(b, icon, name);
        return b;
    }

    private static void SetIcon(CouchButton b, string icon, string name)
    {
        ((PathIcon)b.Content!).Data = Ui.Icon(icon);
        Avalonia.Automation.AutomationProperties.SetName(b, name);
        HintText.SetActivate(b, name);
    }
}
