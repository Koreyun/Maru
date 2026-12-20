using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// X on a game (a tile, the top shelf, its details page): Play, Details, Favourite, Add to
/// collection, Completion, Your rating (Left and Right), Open on your phone (details only) and
/// Edit or hide (its own sheet: Edit name and artwork, Change launch file, Hide, Reset to automatic;
/// just Hide where
/// the library keeps no edits), the same on every games screen. A control counts as a game when its
/// Tag is the game's id.
/// </summary>
public static class GameOptions
{
    /// <summary>The options for the game the focused control shows, or null when it is not a game.</summary>
    public static (string Title, IReadOnlyList<MenuChoice> Choices)? For(GamesContext ctx, InputElement focused, string? fallbackId = null, bool details = true)
    {
        string? id = (focused as Control)?.Tag as string ?? fallbackId;
        if (id is null || ctx.Library.Find(id) is not { } game) return null;
        // The frame, not the tile: the library may make the tiles again while the menu is open (a rating
        // does), and the sheets a choice opens were then looked for from a tile no longer on any page.
        var origin = focused as Control;
        return (game.Name, Choices(ctx, game, details, origin is null ? null : Sheets.FrameOf(origin) ?? origin));
    }

    /// <param name="origin">A control on the page, so Add to collection and Completion can open their
    /// own sheets; null leaves those choices out.</param>
    /// <param name="phone">Offer Open on your phone (the details page: one more row would pass the
    /// sheet's <see cref="Sheets.MaxRows"/> elsewhere).</param>
    public static IReadOnlyList<MenuChoice> Choices(GamesContext ctx, Game game, bool details = true, Control? origin = null, bool phone = false)
    {
        var list = new List<MenuChoice>();
        if (ctx.Play is { } play && play.IsPlaying != true && game.Installed && !game.Launch.IsEmpty)
            list.Add(new("Play", "IconPlay", () => _ = play.PlayAsync(game)));
        if (details) list.Add(new("Details", "IconInfo", () => ctx.Navigate(ShellRoutes.GameDetails, game.Id)));
        // The game's own resolution, refresh rate, HDR and sound (not for web apps).
        if (origin is not null && ctx.TitleProfiles is { } titles && !Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id))
            list.Add(Pages.Profiles.PictureAndSoundSheet.Choice(origin, titles, Couch.Core.Profiles.TitleKeys.Game(game.Id), game.Name));
        list.Add(game.Favourite
            ? new(GameText.RemoveFavourite, "IconStar", () => ctx.Library.SetFavourite(game.Id, false))
            : new(GameText.AddFavourite, "IconStar", () => ctx.Library.SetFavourite(game.Id, true)));
        if (origin is not null && ctx.Library.CanCollect)
        {
            int count = ctx.Library.Collections.Count(c => c.Contains(game.Id));
            list.Add(new("Add to collection", "IconPlus", () => Dispatcher.UIThread.Post(() => OpenCollections(ctx, game, origin)),
                count == 0 ? null : count == 1 ? "In 1" : $"In {count}"));
        }
        var mark = ctx.Marks.Of(game.Id);
        if (origin is not null)
            list.Add(new("Completion", "IconCheck", () => Dispatcher.UIThread.Post(() => OpenCompletion(ctx, game, origin)), GameMarkText.Status(mark.Completion)));
        // A closes the sheet; Left and Right have already saved each change.
        list.Add(new("Your rating", "IconStar", () => { }, Rating: new MenuRating(mark.Rating ?? 0, stars => SetRating(ctx, game.Id, stars))));
        if (phone && origin is not null && GameLinks.For(game).Count > 0)
            list.Add(new("Open on your phone", "IconPhone", () => Dispatcher.UIThread.Post(() => GameLinksSheet.Open(origin, game))));
        // Back up saves now and Restore saves... (or how to get Ludusavi). Past
        // Sheets.MaxRows the sheet folds its last rows into "More" (Sheets.Fold).
        if (origin is not null && ctx.Saves is { } saves) list.AddRange(saves.Choices(game, origin));
        // P4: the sheet holds Sheets.MaxRows, so editing shares a row with Hide: "Edit or hide" opens
        // its own sheet.
        if (origin is not null && ctx.Library.CanEdit)
        {
            list.Add(new(EditOrHide, "IconSettings", () => Dispatcher.UIThread.Post(() => OpenEdit(ctx, game, origin)),
                game.Edits is not null ? "Edited" : game.IsHidden ? "Hidden" : null));
            return list;
        }
        list.Add(game.IsHidden
            ? new(GameText.Unhide, "IconHidden", () => ctx.Library.SetHidden(game.Id, false))
            : new(GameText.Hide, "IconHidden", () => ctx.Library.SetHidden(game.Id, true)));
        return list;
    }

    /// <summary>
    /// The collections sheet: each collection with a check when the game is in it (choosing it
    /// puts the game in or takes it out), and New collection, which asks for a name.
    /// </summary>
    public static void OpenCollections(GamesContext ctx, Game game, Control origin)
    {
        var menu = new List<MenuChoice>();
        foreach (var c in ctx.Library.Collections)
        {
            bool inIt = c.Contains(game.Id);
            menu.Add(new MenuChoice(c.Name, inIt ? "IconCheck" : "IconBlank", () =>
            {
                if (inIt) ctx.Library.RemoveFromCollection(c.Id, game.Id);
                else ctx.Library.AddToCollection(c.Id, game.Id);
            }));
        }
        menu.Add(new MenuChoice("New collection", "IconPlus", () => _ = AskNewCollection(ctx, game, origin)));
        Sheets.Open(origin, "Add to collection", game.Name, menu);
    }

    public const string EditOrHide = "Edit or hide", EditNameAndArtwork = "Edit name and artwork", ResetToAutomatic = "Reset to automatic";
    public const string ChangeLaunchFile = "Change launch file", UseAutomaticChoice = "Use automatic choice";

    /// <summary>
    /// The "Edit or hide" sheet (P4): Edit name and artwork (the Edit game page), Change launch
    /// file (for a game that starts through a program in its folder), Hide from the library or
    /// Show in the library, and Reset to automatic when the game has edits.
    /// </summary>
    public static void OpenEdit(GamesContext ctx, Game game, Control origin)
    {
        var menu = new List<MenuChoice>
        {
            new(EditNameAndArtwork, "IconSettings", () => Dispatcher.UIThread.Post(() =>
            {
                if (Sheets.FrameOf(origin) is not { } frame) return;
                ctx.Log.Information("{Line:l}", $"games: edit {game.Id}");
                frame.Push(new EditGamePage(ctx, game.Id));
            })),
        };
        if (EditGameModel.CanChangeLaunchFile(ctx.Library, game))
            menu.Add(new(ChangeLaunchFile, "IconPlay", () => Dispatcher.UIThread.Post(() => _ = OpenLaunchFiles(ctx, game, origin)),
                game.Launch.Executable is { } exe ? System.IO.Path.GetFileName(exe) : null));
        menu.Add(
            game.IsHidden
                ? new(GameText.Unhide, "IconHidden", () => ctx.Library.SetHidden(game.Id, false))
                : new(GameText.Hide, "IconHidden", () => ctx.Library.SetHidden(game.Id, true)));
        if (game.Edits is not null)
            menu.Add(new(ResetToAutomatic, "IconRestart", () =>
            {
                bool ok = ctx.Library.ResetEdits(game.Id);
                if (Sheets.FrameOf(origin) is { } frame) frame.ShowToast(ok ? $"{game.Name} is back to automatic" : "Could not reset this game.", ok ? ToastKind.Success : ToastKind.Error);
            }));
        Sheets.Open(origin, EditOrHide, game.Name, menu);
    }

    /// <summary>
    /// Change launch file: Use automatic choice (with the program the stores or the folder scan
    /// picked), then every other program in the game's folder, best first, each with the
    /// sub-folder it is in; the one in use has the check and the focus. Past the sheet's rows the
    /// rest go behind More. Choosing one saves it as the game's edit, so a scan never undoes it.
    /// </summary>
    public static async Task OpenLaunchFiles(GamesContext ctx, Game game, Control origin, Couch.Library.Import.ILibraryFiles? files = null)
    {
        var model = new EditGameModel(ctx.Library, game.Id, null, log: ctx.Log) { Synchronous = ctx.Capture };
        var options = await model.LaunchFilesAsync(files).ConfigureAwait(true);
        var frame = Sheets.FrameOf(origin);
        if (options.Count == 0 && !model.LaunchFileChosen)
        {
            frame?.ShowToast($"No other programs were found in {game.Name}'s folder.", ToastKind.Info);
            return;
        }
        void Saved(bool ok, string what)
        {
            if (Sheets.FrameOf(origin) is { } f) f.ShowToast(ok ? what : "The launch file could not be saved.", ok ? ToastKind.Success : ToastKind.Error);
        }
        bool chosen = model.LaunchFileChosen;
        string? autoName = model.AutomaticLaunchName;
        var rows = new List<MenuChoice>
        {
            new(UseAutomaticChoice, chosen ? "IconBlank" : "IconCheck",
                () => Saved(model.UseAutomaticLaunchFile(), autoName is null ? $"{game.Name} starts the store's way again" : $"{game.Name} starts with {autoName} again"),
                autoName ?? "Store"),
        };
        foreach (var o in options)
        {
            var option = o;
            rows.Add(new(option.Name, option.InUse ? "IconCheck" : "IconBlank",
                () => Saved(option.InUse || model.ChooseLaunchFile(option.Path), $"{game.Name} starts with {option.Name}"), option.Folder));
        }
        int focus = Math.Max(0, rows.FindIndex(r => r.Icon == "IconCheck"));
        if (focus >= Sheets.MaxRows - 1 && rows.Count > Sheets.MaxRows) focus = 0; // behind More
        Sheets.Open(origin, ChangeLaunchFile, game.Name, rows, focus);
    }

    /// <summary>The completion sheet: No status, then the six statuses; the one set has the check.</summary>
    public static void OpenCompletion(GamesContext ctx, Game game, Control origin)
    {
        var current = ctx.Marks.Of(game.Id).Completion;
        var choices = new List<SheetChoice> { new(GameMarkText.NoStatus, current is null, () => SetCompletion(ctx, game.Id, null)) };
        foreach (var status in GameMarks.Statuses)
            choices.Add(new(GameMarks.Name(status), current == status, () => SetCompletion(ctx, game.Id, status)));
        Sheets.Pick(origin, "Completion", game.Name, choices);
    }

    /// <summary>Saves a status; the library reads itself again so every page shows it (chip,
    /// filter).</summary>
    public static void SetCompletion(GamesContext ctx, string gameId, CompletionStatus? status)
    {
        ctx.Marks.SetCompletion(gameId, status);
        ctx.Library.Reload();
    }

    /// <summary>
    /// Saves a rating at once; the library reads itself again only once Left/Right have rested
    /// <see cref="RatingSettle"/> (bug hunt O: every step of a held stick on "Your rating" read
    /// the whole library again, so the stars lagged behind the stick).
    /// </summary>
    public static void SetRating(GamesContext ctx, string gameId, int stars)
    {
        ctx.Marks.SetRating(gameId, stars);
        _ratingReload?.Stop();
        _ratingCtx = ctx;
        _ratingReload ??= new DispatcherTimer(RatingSettle, DispatcherPriority.Background, (_, _) => FlushRating());
        _ratingReload.Start();
    }

    /// <summary>How long Left/Right on "Your rating" rest before the pages show the new stars.</summary>
    public static readonly System.TimeSpan RatingSettle = System.TimeSpan.FromMilliseconds(350);

    /// <summary>A rating change waiting for its reload (tests, and the sheet closing).</summary>
    public static bool RatingPending => _ratingCtx is not null;

    /// <summary>The waiting reload now.</summary>
    public static void FlushRating()
    {
        _ratingReload?.Stop();
        var ctx = _ratingCtx;
        _ratingCtx = null;
        ctx?.Library.Reload();
    }

    private static DispatcherTimer? _ratingReload;
    private static GamesContext? _ratingCtx;

    private static async Task AskNewCollection(GamesContext ctx, Game game, Control origin)
    {
        if (Sheets.FrameOf(origin) is not { } frame) return;
        var page = new Couch.Shell.Controls.Keyboard.KeyboardPage("Name the collection", "", placeholder: "Co-op, Racing, To finish",
            goBack: () => frame.GoBack());
        frame.Push(page);
        Dispatcher.UIThread.Post(() => page.Keyboard.FocusKey(), DispatcherPriority.Loaded);
        if (await page.Result is { } name && name.Trim().Length > 0)
        {
            bool made = ctx.Library.CreateCollection(name.Trim(), game.Id) is not null;
            frame.ShowToast(made ? $"{game.Name} is in {name.Trim()}" : "The collection could not be saved.", made ? ToastKind.Success : ToastKind.Error);
        }
    }
}
