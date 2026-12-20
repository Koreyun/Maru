using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Core.Saves;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Save backups on the couch: X on a game offers "Back up saves
/// now" and "Restore saves..." (a list of its backups by date, then a confirm with Cancel focused),
/// or, without Ludusavi, how to get it. With BackUpSavesAfterPlay on, a game's saves are backed up
/// when its session ends. Never while a game runs (Core SaveBackups refuses). Progress and the
/// outcome are quiet toasts.
/// </summary>
public sealed class GameSaves(SaveBackups saves, Func<bool> afterPlay, Func<TimeZoneInfo> zone, ILogger log)
{
    public const string BackUpNow = "Back up saves now", RestoreSaves = "Restore saves…", GetLudusavi = "Back up saves";

    public SaveBackups Saves => saves;

    public static SaveTitle TitleOf(Game game) => new(game.Name, game.Store == GameStore.Steam ? game.StoreId : null);

    /// <summary>The X rows for a game: the two actions with Ludusavi, else one row that says how to get it. None for web apps.</summary>
    public IReadOnlyList<MenuChoice> Choices(Game game, Control origin)
    {
        if (Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id)) return [];
        if (!saves.Available)
            return [new(GetLudusavi, "IconSaves", () => Dispatcher.UIThread.Post(() => ShowHowToGet(origin)), "Get Ludusavi")];
        return
        [
            new(BackUpNow, "IconSaves", () => _ = BackUpAsync(game, Toaster(origin), "X")),
            new(RestoreSaves, "IconRestart", () => Dispatcher.UIThread.Post(() => _ = OpenRestoreAsync(game, origin))),
        ];
    }

    /// <summary>A game's session ended: its saves are backed up when BackUpSavesAfterPlay is on and Ludusavi is there.</summary>
    public Task AfterPlayAsync(Game game, bool launched, Action<string, ToastKind> toast)
    {
        if (!launched || Couch.Core.WebApps.WebAppIds.IsWebApp(game.Id)) return Task.CompletedTask;
        if (!afterPlay()) return Task.CompletedTask;
        if (!saves.Available)
        {
            log.Line($"saves: BackUpSavesAfterPlay is on but ludusavi.exe was not found; {game.Name}'s saves were not backed up");
            return Task.CompletedTask;
        }
        return AfterPlay(game, toast);
    }

    // Games whose backup another game got in front of, oldest first (the interface thread's).
    private readonly List<Game> _waiting = [];

    private async Task AfterPlay(Game game, Action<string, ToastKind> toast)
    {
        List<Game> due = [.. _waiting.Where(g => g.Id != game.Id), game];
        _waiting.Clear();
        foreach (var g in due)
        {
            var result = await BackUpAsync(g, toast, g == game ? "the session ended (BackUpSavesAfterPlay)" : "its turn came during another game").ConfigureAwait(true);
            if (result.Ok || !saves.GameRunning || _waiting.Any(w => w.Id == g.Id)) continue;
            _waiting.Add(g);
            log.Line($"saves: {g.Name} is backed up once the game running now has ended");
        }
    }

    public async Task<SaveResult> BackUpAsync(Game game, Action<string, ToastKind> toast, string why)
    {
        log.Line($"saves: back up {game.Name} ({why})");
        toast($"Backing up saves for {game.Name}…", ToastKind.Info);
        var result = await saves.BackupAsync(TitleOf(game)).ConfigureAwait(true);
        toast(result.Toast, result.Ok ? ToastKind.Success : ToastKind.Error);
        return result;
    }

    /// <summary>"Restore saves...": the game's backups by date (newest first), then a confirm, then the restore.</summary>
    public async Task OpenRestoreAsync(Game game, Control origin)
    {
        var toast = Toaster(origin);
        toast($"Looking for {game.Name}'s backups…", ToastKind.Info);
        IReadOnlyList<SaveBackup> backups;
        try { backups = await saves.ListAsync(TitleOf(game)).ConfigureAwait(true); }
        catch (Exception ex)
        {
            log.Warn($"saves: listing {game.Name}'s backups failed: {ex.Message}");
            backups = [];
        }
        if (backups.Count == 0)
        {
            toast($"{game.Name} has no save backups yet", ToastKind.Info);
            return;
        }
        var rows = backups.Select(b => new MenuChoice(When(b.WhenUtc), b.Locked ? "IconLock" : "IconSaves",
            () => Dispatcher.UIThread.Post(() => Confirm(game, b, origin)), b.Comment)).ToList();
        Sheets.Open(origin, RestoreSaves.TrimEnd('…'), game.Name, rows);
    }

    /// <summary>"Sunday 16 November, 22:10" in local time: how a backup is listed.</summary>
    public string When(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone()).ToString("dddd d MMMM, HH:mm", CultureInfo.CurrentCulture);

    private void Confirm(Game game, SaveBackup backup, Control origin)
    {
        if (Sheets.FrameOf(origin) is not { } frame) return;
        var dialog = new CouchConfirm($"Restore {game.Name}'s saves?",
            $"The saves from {When(backup.WhenUtc)} take the place of the ones on this PC now. Back up first if you may want today's again.",
            "Restore", () => { frame.CloseOverlay(sound: false); _ = RestoreAsync(game, backup, Toaster(origin)); },
            "Cancel", () => frame.CloseOverlay());
        frame.OpenOverlay(dialog, dialog.Safe, onBack: () => frame.CloseOverlay());
    }

    private async Task RestoreAsync(Game game, SaveBackup backup, Action<string, ToastKind> toast)
    {
        toast($"Restoring {game.Name}'s saves…", ToastKind.Info);
        var result = await saves.RestoreAsync(TitleOf(game), backup.Id).ConfigureAwait(true);
        toast(result.Toast, result.Ok ? ToastKind.Success : ToastKind.Error);
    }

    private static void ShowHowToGet(Control origin)
    {
        if (Sheets.FrameOf(origin) is not { } frame) return;
        var dialog = new CouchConfirm("Back up saves with Ludusavi", LudusaviFinder.HowToGet, "OK", () => frame.CloseOverlay(), "Close", () => frame.CloseOverlay());
        frame.OpenOverlay(dialog, dialog.Safe, onBack: () => frame.CloseOverlay());
    }

    private static Action<string, ToastKind> Toaster(Control origin) =>
        (text, kind) => Dispatcher.UIThread.Post(() => Sheets.FrameOf(origin)?.ShowToast(text, kind));
}
