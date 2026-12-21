using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Media.Spotify;
using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Music;

/// <summary>
/// Search inside Music (Y there): the keyboard and the field as in Search, chips for songs, albums,
/// artists and playlists, and what Spotify found as a shelf of covers on the floor. A plays.
/// </summary>
public sealed class MusicSearchPage : UserControl, INavActionHandler, ITextInputTarget, IButtonHints, IOptionsSource, IWordsByHintBar, IInkFoot
{
    /// <summary>Spotify is asked once the typing rests this long, not for every letter.</summary>
    public static readonly TimeSpan TypingRest = TimeSpan.FromMilliseconds(350);

    private const string Placeholder = "Songs, albums and artists";
    private static readonly (SpotifyKind Kind, string Name)[] Kinds =
        [(SpotifyKind.Track, "Songs"), (SpotifyKind.Album, "Albums"), (SpotifyKind.Artist, "Artists"), (SpotifyKind.Playlist, "Playlists")];

    private readonly MusicContext _ctx;
    private readonly CouchTextField _field;
    private readonly TextBlock _words = Ui.Text("", "body secondary");
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.GamesChipGap };
    private readonly FloorShelf _shelf;
    private SpotifyFound _found = SpotifyFound.Nothing;
    private SpotifyKind _kind = SpotifyKind.Track;
    private bool _picked;
    private CancellationTokenSource? _asking;

    public MusicSearchPage(MusicContext ctx, string query = "")
    {
        _ctx = ctx;
        Keyboard = new OnScreenKeyboard(query, autoCapitalize: false);
        _field = new CouchTextField { Text = query, Placeholder = Placeholder, Icon = ScreenCanvas.Resource<Geometry>("IconSearch") };
        Keyboard.Edited += () => KeyboardHints.Show(_field, Keyboard, Placeholder);
        Keyboard.TextChanged += _ => Ask();
        Keyboard.Done += _ => FocusFound();
        foreach (var (kind, name) in Kinds)
        {
            var chip = new CouchChip { Content = name, Tag = kind, Classes = { "view" } };
            HintText.SetActivate(chip, "Show");
            chip.Click += (_, _) => { _kind = kind; _picked = true; Show(); };
            _chips.Children.Add(chip);
        }
        _shelf = new FloorShelf(T.Floor.Square, T.Floor.MusicShelfLineY);
        var beside = new StackPanel
        {
            Spacing = T.Space.L,
            Margin = new Thickness(T.Space.Xxl, 0, 0, 0),
            Children = { _field, _words },
        };
        var keys = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { Keyboard, beside } };
        Grid.SetColumn(beside, 1);
        Tabs = PageParts.TopTabs(ShellRoutes.Music);
        // As on Search: clear of the sill under the marked tab (bigger text needs the room itself), and the chips under the keyboard.
        var head = new StackPanel
        {
            Spacing = ShellAccessibility.Current.TextScale > 1 ? T.Space.M : T.Space.L,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0),
            Children = { Tabs, keys, PageParts.ChipRow(_chips, 0) },
        };
        Content = ScreenCanvas.Wrap(new Panel { Children = { _shelf, head } });
        FocusScroller.Attach(this);
        Show();
        if (query.Length > 0) Ask();
        if (!ctx.Capture) Dispatcher.UIThread.Post(() => Keyboard.FocusKey(), DispatcherPriority.Loaded);
    }

    public OnScreenKeyboard Keyboard { get; }
    public CouchTabBar Tabs { get; }

    /// <summary>The shelf of what was found (tests).</summary>
    public FloorShelf Shelf => _shelf;

    Rect? IWordsByHintBar.WordsByHintBar => _shelf.ShownName.Length > 0 ? _shelf.NameBox : null;

    public bool HandleAction(NavAction action)
    {
        _goToFound = false; // moved on meanwhile: focus stays with the person
        return Keyboard.HandleAction(action);
    }

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) => KeyboardHints.For(Keyboard);

    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Back: Keyboard.Erase(); return true;
            case Key.Space: Keyboard.Space(); return true;
            case Key.Enter: return Keyboard.EnterAfterTyping();
            default: return false;
        }
    }

    public void TypeText(string text) => Keyboard.TypeText(text);

    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) =>
        focused is CouchTile { Tag: string uri } && Of(_kind).FirstOrDefault(i => i.Uri == uri) is { } item ? _ctx.Options(item, () => Play(item)) : null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ctx.Session.Said += Say;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ctx.Session.Said -= Say;
        _asking?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void Say(string words) => Sheets.FrameOf(this)?.ShowToast(words, ToastKind.Error);

    private bool _answered = true, _goToFound;

    private async void Ask()
    {
        _answered = _goToFound = false;
        _asking?.Cancel();
        var asking = _asking = new CancellationTokenSource();
        string query = Keyboard.Text.Trim();
        if (query.Length == 0) { _answered = true; _found = SpotifyFound.Nothing; _picked = false; Show(); return; }
        try
        {
            if (!_ctx.Capture) await Task.Delay(TypingRest, asking.Token);
            var found = await _ctx.Session.Client.SearchAsync(query, asking.Token);
            if (asking.IsCancellationRequested) return;
            _found = found;
            // The first kind with anything in it, until the person picks one.
            if (!_picked) _kind = Kinds.Select(k => k.Kind).FirstOrDefault(k => Of(k).Count > 0);
            _answered = true;
            Show();
            // Once the covers are laid out: one just made visible takes no focus yet.
            if (_goToFound) Dispatcher.UIThread.Post(() => { if (_goToFound && Keyboard.HasFocus) FocusFound(); }, DispatcherPriority.Loaded);
        }
        catch (Exception ex) when (asking.IsCancellationRequested || MusicSession.Expected(ex))
        {
            if (asking.IsCancellationRequested) return;
            _answered = true;
            _found = SpotifyFound.Nothing;
            Show();
            _words.Text = MusicSession.Words(ex);
        }
    }

    private IReadOnlyList<SpotifyTile> Of(SpotifyKind kind) => kind switch
    {
        SpotifyKind.Track => _found.Tracks,
        SpotifyKind.Album => _found.Albums,
        SpotifyKind.Artist => _found.Artists,
        _ => _found.Playlists,
    };

    private void Show()
    {
        foreach (var chip in _chips.Children.OfType<CouchChip>()) chip.IsSelected = Equals(chip.Tag, _kind);
        var items = Of(_kind);
        _shelf.IsVisible = items.Count > 0;
        // The answer to the last letter, with the cursor already down on a cover: it stays there.
        var kept = KeptFocus.Of(_shelf);
        _shelf.SetCovers(items.Select(i => _ctx.Cover(i, () => Play(i))));
        if (kept is not null)
            Dispatcher.UIThread.Post(() => { if (FocusController.Focused(this) is null && !kept.Back(_shelf)) _shelf.Covers.FirstOrDefault()?.Focus(NavigationMethod.Directional); }, DispatcherPriority.Loaded);
        string query = Keyboard.Text.Trim();
        _words.Text = items.Count > 0 ? "" : query.Length == 0 ? "Type a name to search Spotify."
            : _found.IsEmpty ? $"Nothing found for “{query}” yet." : "None of these. Try another of the four above.";
    }

    // Done (or Enter) before the answer is there: the first cover gets the focus when it comes.
    private void FocusFound()
    {
        _goToFound = !_answered;
        if (_goToFound) return;
        if (_shelf.IsVisible) _shelf.Covers.FirstOrDefault()?.Focus(NavigationMethod.Directional);
    }

    // A song goes on to the others found after it.
    private void Play(SpotifyTile item)
    {
        Sheets.FrameOf(this)?.ShowToast("Playing " + item.Title);
        _ = item.Kind == SpotifyKind.Track ? _ctx.Session.PlaySongsAsync(_found.Tracks, item) : _ctx.Session.PlayAsync(item);
    }
}
