using Avalonia.Controls;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The Games space's Steam parts, from the shared design system: a
/// download is a cover (<see cref="CouchMediaTile"/>) with its progress bar, its state said beside
/// its name under the floor; a game you own that is not installed is a <see cref="CouchTile"/> with class "dimmed"
/// (its art at Material.NotInstalledArt) and "Not installed" under the name; A on it asks
/// "Install with Steam?" (<see cref="NavigationFrame.Ask"/>, Cancel first and focused).
/// </summary>
public static class SteamTiles
{
    public const string DownloadsTitle = "Downloads";
    public const string NotInstalledTitle = "Not installed";
    public const string NotInstalledSubtitle = "Not installed";
    public const string InstallHint = "Install";
    public const string InstallTitle = "Install with Steam?";
    public const string InstallAction = "Install";

    /// <summary>The question's sentence: what happens next, in plain words.</summary>
    public static string InstallBody(Game game) =>
        $"Steam downloads {game.Name}. It shows under Downloads while it does, and in your games once it is ready.";

    /// <summary>The toast once Steam has it, or why not.</summary>
    public static string HandedOver(Game game, bool ok) =>
        ok ? $"Steam is installing {game.Name}" : $"Steam could not be asked to install {game.Name}.";

    public static CouchMediaTile Download(SteamAppStatus d, GamesContext ctx)
    {
        var game = ctx.Library.Find(Game.MakeId(GameStore.Steam, d.AppId));
        var tile = new CouchMediaTile { Title = d.Name, Tag = "download:" + d.AppId };
        Update(tile, d);
        tile.Classes.Add("progress");
        if (game is not null)
        {
            ctx.Images.LoadInto(GameArt.Cover(game), T.Floor.Shelf.FocusWidth, bmp => tile.Source = bmp);
            HintText.SetActivate(tile, "Details");
            tile.Click += (_, _) => ctx.Navigate(ShellRoutes.GameDetails, game.Id);
        }
        else
        {
            // Not in the library yet: a press says so rather than nothing.
            tile.Click += (_, _) => Sheets.FrameOf(tile)?.ShowToast($"{d.Name} joins your games once Steam has installed it", ToastKind.Info);
            if (ctx.Steam?.ArtFor(d.AppId) is { } art)
                ctx.Images.LoadInto(art.Cover ?? art.Hero, T.Floor.Shelf.FocusWidth, bmp => tile.Source = bmp);
        }
        return tile;
    }

    /// <summary>A download tile's line and bar for where the download is now (built, or moved on: SteamActivityState.ProgressChanged).</summary>
    public static void Update(CouchMediaTile tile, SteamAppStatus d)
    {
        tile.Subtitle = SteamActivityState.Describe(d);
        tile.Progress = d.Activity == SteamAppActivity.Queued ? null : d.Progress ?? 0;
    }

    public static CouchTile NotInstalled(Game game, GamesContext ctx)
    {
        var tile = new CouchTile { Title = game.Name, Subtitle = NotInstalledSubtitle, Tag = game.Id };
        tile.Classes.Add("dimmed");
        tile.Classes.Add("poster");
        ctx.Covers.Lazy(tile, GameArt.Cover(game), T.Size.TileWidth, img => tile.Source = img);
        HintText.SetActivate(tile, InstallHint);
        tile.Click += (_, _) => AskInstall(tile, game, ctx);
        return tile;
    }

    /// <summary>"Install with Steam?" over the page; Install hands steam://install to Steam and says so in a toast.</summary>
    public static void AskInstall(Control from, Game game, GamesContext ctx)
    {
        if (ctx.Steam is not { } steam || Sheets.FrameOf(from) is not { } frame) return;
        ctx.Log.Information("{Line:l}", $"games: asked whether to install {game.Name} ({game.Id}) with Steam");
        frame.Ask(InstallTitle, InstallBody(game), InstallAction, () =>
        {
            bool ok = steam.Install(game);
            frame.ShowToast(HandedOver(game, ok), ok ? ToastKind.Success : ToastKind.Error);
            _ = steam.RefreshAsync();
        });
    }
}
