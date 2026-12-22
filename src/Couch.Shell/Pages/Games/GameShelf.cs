using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The top shelf showing a game (Home): a screenshot of it (else its hero art, else its cover
/// blurred), its logo or name, one line of when and how much it was played, and its buttons.
/// Name, details, logo and art change together once the art and logo are decoded, so the text
/// never names one game over another's picture; while the stick is held the swap waits for focus
/// to rest (ShelfSettler, Motion.ShelfSettle), so a long glide asks the decoder for one picture,
/// not one per tile, and the cross-fade never stacks past TopShelf.MaxArtLayers.
/// </summary>
public sealed class GameShelf
{
    private readonly GamesContext _ctx;
    private readonly TopShelf _shelf;
    private readonly ShelfSettler _settle;
    private string? _art;
    private int _request;

    internal GameShelf(GamesContext ctx, TopShelf shelf)
    {
        _ctx = ctx;
        _shelf = shelf;
        _settle = new ShelfSettler { Instant = ctx.Capture };
    }

    /// <summary>The game the shelf shows (or is about to: the swap may be waiting).</summary>
    public string? GameId { get; private set; }

    /// <summary>The shelf's swaps (tests drive its clock).</summary>
    public ShelfSettler Settle => _settle;

    /// <summary>Focus came to a game: show it, at once or once focus rests.</summary>
    public void Show(Game game)
    {
        GameId = game.Id;
        _settle.Show(() => Apply(game));
        Preview?.Focus(Host.ShelfPreviews.Current?.Game(game));
    }

    /// <summary>Show it now (the first build, coming back from a game).</summary>
    public void ShowNow(Game game)
    {
        GameId = game.Id;
        _settle.Cancel(); // a swap still waiting would put another game over this one
        Apply(game);
        Preview?.Focus(Host.ShelfPreviews.Current?.Game(game));
    }

    /// <summary>Something else takes the shelf (a film on Home, a message): any waiting game swap is dropped.</summary>
    public void Release()
    {
        // The swap still waiting for focus to rest goes too: it used to run after a quick move
        // from a game to a film or an app, and the shelf showed the game under the film's or
        // app's tile (HomeAppsTests failed now and then on exactly this).
        _settle.Cancel();
        _request++;
        Preview?.Focus(null);
    }

    /// <summary>The shelf's ambient preview; null where previews are not installed (tests, screenshots).</summary>
    public Host.ShelfPreview? Preview => Host.ShelfPreviews.Current?.For(_shelf);

    /// <summary>The same art as before stays without a new cross-fade (another item's text over the same picture).</summary>
    public string? ShownArt { get => _art; set => _art = value; }

    private void Apply(Game game)
    {
        int request = ++_request;
        var (art, soft) = GameArt.Backdrop(game);
        string? logo = GameArt.Logo(game);
        // A cover or a small store header is no full-screen picture: its blur is.
        var artTask = soft && art is not null
            ? Design.Glass.BlurCache.Shared.FromFile(art, T.ReferenceWidth, T.ReferenceHeight, new Core.Design.DesignRect(0, 0, T.ReferenceWidth, T.ReferenceHeight))
            : _ctx.Images.Load(art, T.ReferenceWidth);
        var logoTask = _ctx.Images.LoadLogo(logo, T.Floor.HomeLogoWidth); // judged for the dark shelf off the interface thread
        void Done()
        {
            if (request != _request) return; // focus has moved on
            Fill(game, art, artTask.IsCompletedSuccessfully ? artTask.Result : null, logoTask.IsCompletedSuccessfully ? logoTask.Result : null);
        }
        if (artTask.IsCompleted && logoTask.IsCompleted) Done();
        else
        {
            var ui = Dispatcher.UIThread; // read on the interface thread, not the decoder's (ArtworkLoader.Now)
            Task.WhenAll(artTask, logoTask).ContinueWith(_ => ui.Post(Done), TaskScheduler.Default);
        }
    }

    private void Fill(Game game, string? art, Avalonia.Media.Imaging.Bitmap? artImage, Avalonia.Media.Imaging.Bitmap? logoImage)
    {
        _shelf.Title = game.Name;
        _shelf.Details = GameText.Details(game, _ctx.Library.UtcNow);
        _shelf.Rating = game.Info.AgeRating?.Badge;
        _shelf.Description = game.Info.Description;
        // The game's logo art in place of its name, when the store gave one that reads on the dark shelf.
        _shelf.Logo = logoImage;
        if (art != _art)
        {
            // The new art cross-fades in over the old (ArtworkChange), together with the new name.
            _art = art;
            _shelf.ArtworkPath = art;
            _shelf.Source = artImage;
        }
        // A Steam game you own and have not installed: Install in Play's place.
        bool install = Installable(game);
        Buttons.Set(install ? HeroButtons.Install : HeroButtons.Play, install ? SteamTiles.InstallHint : "Play", () => Play(game),
            _ctx.Library.Find(game.Id) is null ? null : () => _ctx.Navigate(ShellRoutes.GameDetails, game.Id),
            enabled: install || (_ctx.Play?.IsPlaying != true && game.Installed && !game.Launch.IsEmpty));
        ReadyPage.SetOpens(Buttons.Details, new OpenGame(game.Id));
        if (!ReferenceEquals(_shelf.Content, Buttons.View)) _shelf.Content = Buttons.View;
    }

    /// <summary>
    /// The shelf's buttons: the same ones for everything it shows, only pointed at the new item, so
    /// moving along a row builds nothing (rebuilding them on every move cost frames mid-glide).
    /// </summary>
    public HeroButtons Buttons { get; } = new();

    private bool Installable(Game game) => _ctx.Steam is not null && !game.Installed && game.Store == GameStore.Steam;

    private void Play(Game game)
    {
        if (game.Id != GameId) return; // focus has gone on to another while its picture is on its way
        if (Installable(game)) { SteamTiles.AskInstall(Buttons.Main, game, _ctx); return; }
        if (_ctx.Play is null || _ctx.Library.Find(game.Id) is not { } now) return;
        Played?.Invoke(now.Id);
        _ = _ctx.Play.PlayAsync(now);
    }

    /// <summary>Play was pressed on the shelf (the page remembers the game to land on when it ends).</summary>
    public event System.Action<string>? Played;
}
