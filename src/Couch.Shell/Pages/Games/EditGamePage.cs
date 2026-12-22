using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Library.Artwork;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Edit game on the TV (X on a game, Edit or hide, Edit name and artwork; P4): the page header
/// with the game's name; a button row with Rename (the on-screen keyboard) and Reset to
/// automatic once something was changed; the three kinds of picture as chips on a row of their
/// own (Cover, Background, Logo);
/// under it, every picture of the chosen kind as tiles the size that kind is shown at (covers
/// 2:3, backgrounds and logos 16:9), the one in use first, then the game's own folder, then the
/// online sources. A sets the picture. The program is chosen from the game's folder with Change
/// launch file (GameOptions); any program and its arguments are changed at the desk (the tray's
/// Settings, Games), where a file picker makes sense.
/// </summary>
public sealed class EditGamePage : UserControl
{
    private readonly GamesContext _ctx;
    private readonly EditGameModel _model;
    private readonly TextBlock _line = PageParts.Subtitle("");
    private readonly StackPanel _header;
    // Two rows: the buttons (Rename, Reset to automatic) on a button row,
    // spaced as every button row; the kinds of picture as chips on their own row under them,
    // so full-size buttons and small chips never share a line.
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.L, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _grid = PageParts.TileGrid();
    private readonly PageToast _toast = new();
    private readonly Media.ArtworkLoader _previews;
    private ArtworkKind _kind = ArtworkKind.Cover;
    private int _loading;

    public const string Title = "Edit game";
    public const string RenameLabel = "Rename", ResetLabel = "Reset to automatic";
    public const string LookingText = "Looking for pictures…";
    public const string NothingText = $"No other pictures were found. To use one from this PC, right-click the icon by the clock and choose Settings, then {Desk.DeskGamesModel.SectionTitle}.";

    /// <param name="online">The online sources' choices; null = GameScanFactory.Choices (none until the first scan was built).</param>
    public EditGamePage(GamesContext ctx, string gameId, IArtworkChoices? online = null,
        Func<Library.Games.Game, ArtworkKind, string, System.Threading.CancellationToken, Task<string?>>? keep = null)
    {
        _ctx = ctx;
        _model = new EditGameModel(ctx.Library, gameId, online ?? GameScanFactory.Choices, keep ?? DefaultKeeper(), ctx.Log) { Synchronous = ctx.Capture };
        _previews = new Media.ArtworkLoader(ctx.Log, EditGameModel.PreviewHttp);
        _line.MaxLines = 1;
        _line.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        _line.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        _header = Ui.PageHeader(Title, _line);
        var header = PageParts.GridHeader(_header, _buttons, _chips);
        _grid.Margin = PageParts.GridMargin;
        var scroll = Ui.Scroller(_grid, horizontal: false);
        PageParts.GridAboveHints(scroll);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(header);
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        Content = ScreenCanvas.Wrap(new Panel { Children = { layout, _toast.View } });
        Ui.KeepFocusInView(this);
        BuildToolbar();
        _ = Show(_kind);
    }

    /// <summary>The kind of picture on show (tests).</summary>
    public ArtworkKind Kind => _kind;

    /// <summary>The picture tiles on show (tests).</summary>
    public IReadOnlyList<CouchTile> Tiles => [.. _grid.Children.OfType<CouchTile>()];

    /// <summary>The model behind the page (tests).</summary>
    public EditGameModel Model => _model;

    /// <summary>Finished loading the kind on show (tests wait on it).</summary>
    public Task PicturesLoaded { get; private set; } = Task.CompletedTask;

    private static Func<Library.Games.Game, ArtworkKind, string, System.Threading.CancellationToken, Task<string?>>? DefaultKeeper()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        try { return EditGameModel.Keeper(ArtworkCache.DefaultDirectory(Couch.Platform.Windows.WindowsAppPaths.Create())); }
        catch (Exception) { return null; }
    }

    private void BuildToolbar()
    {
        // The cursor stays on the same control (by its tag); on Reset, gone now, it goes to Rename.
        var focused = FocusController.Focused(this) as Control;
        object? was = focused is not null && (_buttons.Children.Contains(focused) || _chips.Children.Contains(focused)) ? focused.Tag : null;
        _buttons.Children.Clear();
        _chips.Children.Clear();
        var rename = Ui.Button(Ui.IconAndText("IconSettings", RenameLabel), () => _ = AskName());
        rename.Tag = "rename";
        _buttons.Children.Add(rename);
        if (_model.IsEdited)
        {
            var reset = Ui.Button(Ui.IconAndText("IconRestart", ResetLabel), Reset);
            reset.Tag = "reset";
            _buttons.Children.Add(reset);
        }
        foreach (var kind in EditGameModel.Kinds)
        {
            var chip = new CouchChip { Content = EditGameModel.KindName(kind), IsSelected = kind == _kind, Tag = "kind:" + kind };
            HintText.SetActivate(chip, "Show");
            chip.Click += (_, _) => _ = Show(kind);
            _chips.Children.Add(chip);
        }
        if (was is not null && !_ctx.Capture)
            Dispatcher.UIThread.Post(() => (_buttons.Children.Concat(_chips.Children).FirstOrDefault(c => Equals(c.Tag, was)) ?? rename).Focus(NavigationMethod.Directional), DispatcherPriority.Background);
    }

    private Task Show(ArtworkKind kind)
    {
        _kind = kind;
        foreach (var chip in _chips.Children.OfType<CouchChip>()) chip.IsSelected = chip.Tag is string t && t == "kind:" + kind;
        int ticket = ++_loading;
        _grid.Children.Clear();
        _line.Text = LookingText;
        PicturesLoaded = Load(kind, ticket);
        return PicturesLoaded;
    }

    /// <summary>
    /// "Choose a cover for Tidewater: Definitive Edition." The name last: "Tidewater: Definitive
    /// Edition: choose a cover." read as two colons in a row.
    /// </summary>
    public static string ChooseText(ArtworkKind kind, string name)
    {
        string what = EditGameModel.KindName(kind).ToLowerInvariant();
        string choose = ("aeiou".Contains(what[0]) ? "Choose an " : "Choose a ") + what;
        return name.Length == 0 ? choose + "." : $"{choose} for {name}.";
    }

    private async Task Load(ArtworkKind kind, int ticket)
    {
        var options = _model.Found(kind) ?? await _model.FindAsync(kind).ConfigureAwait(true);
        if (ticket != _loading) return;
        _grid.Children.Clear();
        var game = _model.Game;
        string name = game?.Name ?? "";
        _line.Text = options.Count(o => !o.InUse) == 0
            ? NothingText
            : ChooseText(kind, name);
        bool wide = kind != ArtworkKind.Cover;
        foreach (var option in options)
        {
            var tile = new CouchTile { Title = option.InUse ? EditGameModel.InUseText : option.From, Tag = option.Source };
            if (wide)
            {
                tile.Classes.Add("wide");
                tile.Width = T.Size.TileWideWidth;
                tile.Height = T.Size.TileWideHeight;
            }
            else PageParts.GridTile(tile);
            HintText.SetActivate(tile, option.InUse ? "In use" : "Use this");
            var chosen = option;
            tile.Click += (_, _) => _ = Choose(chosen);
            _previews.Lazy(tile, option.Source, wide ? T.Size.TileWideWidth : T.Size.GridTileWidth, img => tile.Source = img);
            _grid.Children.Add(tile);
        }
    }

    private async Task Choose(ArtOption option)
    {
        if (option.InUse) return;
        var kind = _kind;
        _line.Text = "Saving…";
        if (await _model.ChooseAsync(kind, option).ConfigureAwait(true) is not { } ok) return; // chosen again meanwhile
        _toast.Show(ok ? $"{EditGameModel.KindName(kind)} changed" : "That picture could not be fetched. Try another.", ok ? ToastKind.Success : ToastKind.Error);
        BuildToolbar();
        if (_kind != kind) return; // another kind of picture is open by now: it and the cursor stay
        await Show(kind).ConfigureAwait(true);
        // Not fetched: the pictures were made again, and the cursor stays on the one tried, beside the next.
        if (!_ctx.Capture) Dispatcher.UIThread.Post(() => ((ok ? null : _grid.Children.FirstOrDefault(c => Equals(c.Tag, option.Source))) ?? _grid.Children.FirstOrDefault())?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);
    }

    private void Reset()
    {
        bool ok = _model.Reset();
        _toast.Show(ok ? "Back to automatic" : "Could not reset this game.", ok ? ToastKind.Success : ToastKind.Error);
        BuildToolbar();
        _ = Show(_kind);
        if (!_ctx.Capture) Dispatcher.UIThread.Post(() => _buttons.Children.FirstOrDefault()?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);
    }

    private async Task AskName()
    {
        if (Sheets.FrameOf(this) is not { } frame || _model.Game is not { } game) return;
        var page = new Couch.Shell.Controls.Keyboard.KeyboardPage("Name this game", game.Name, placeholder: "The store's name", goBack: () => frame.GoBack());
        frame.Push(page);
        Dispatcher.UIThread.Post(() => page.Keyboard.FocusKey(), DispatcherPriority.Loaded);
        if (await page.Result is not { } name) return;
        bool ok = _model.Rename(name);
        _toast.Show(ok ? "Name saved" : "The name could not be saved.", ok ? ToastKind.Success : ToastKind.Error);
        BuildToolbar();
        _ = Show(_kind);
    }
}
