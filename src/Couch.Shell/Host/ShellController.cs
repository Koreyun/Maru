using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Couch.Core.Design;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>What the controller's shell-wide actions need from the host (ShellHost; a fake in tests).</summary>
public interface IShellNavigator
{
    NavigationFrame Frame { get; }
    void Navigate(string route, object? argument = null);
    void Replace(string route, object? argument = null);
    string? RouteOf(Control? page);
    Task<bool> SendToAgent(IpcMessage message);
    ILogger Log { get; }

    /// <summary>The Power menu and the sleep timer (ShellPower); null where there is none.</summary>
    ShellPower? Power => null;

    /// <summary>Settings are out of reach: not in Go to, no Settings tab.</summary>
    bool SettingsHidden => false;

    /// <summary>The profile in use has no way to this tab (Kids: Settings and Music): LB and RB step over it.</summary>
    bool IsHidden(string route) => route == ShellRoutes.Settings && SettingsHidden;

    /// <summary>"Switch profile" at the top of Power: the profile in use and what opens "Who's watching?"; null with only Everyone.</summary>
    (string Current, Action Open)? Profiles => null;
}

/// <summary>
/// The parts of the one button model that are the same on every screen (docs/DESIGN-SYSTEM.md,
/// "Controller"): X the focused item's options, Y Search, LB/RB
/// the top tabs (Home, Games, Watch, Music, Search, Settings), and B on Home asks "Return home?" with
/// Stay focused. Pages take a button first when they have their own meaning for it.
/// </summary>
public sealed class ShellController(IShellNavigator shell)
{
    private NavigationFrame Frame => shell.Frame;

    /// <summary>Y opens Search, except on Search itself and while typing.</summary>
    public bool CanSearchFromHere =>
        Frame.CurrentPage is not (global::Couch.Shell.Pages.Search.SearchPage or global::Couch.Shell.Pages.Music.MusicSearchPage or global::Couch.Shell.Controls.Keyboard.KeyboardPage or global::Couch.Shell.Pages.Media.PlayerPage)
        && shell.RouteOf(Frame.CurrentPage) != ShellRoutes.Setup;

    /// <summary>
    /// The quick menu's Go to: Home, Games, Watch, Music, Search, Settings and Surprise me, the space
    /// you are in marked. None where leaving would lose something: over the player (B leaves it),
    /// while typing, and behind a question that waits for its answer.
    /// </summary>
    public IReadOnlyList<Couch.Core.QuickMenu.QuickMenuPlace> Places()
    {
        if (Frame.HasOverlay || Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage or global::Couch.Shell.Controls.Keyboard.KeyboardPage) return [];
        string? here = Frame.Pages.Count <= 1 ? ShellRoutes.Home : SpaceRoute();
        var places = new List<Couch.Core.QuickMenu.QuickMenuPlace>();
        void Add(string route, string icon, Action go)
        {
            // No Music with its tab off (setting MusicTab); a Kids profile has neither it nor Settings.
            if (!shell.IsHidden(route)) places.Add(new(ShellRoutes.DisplayName(route), icon, route == here, go));
        }
        Add(ShellRoutes.Home, "IconHome", GoHome);
        Add(ShellRoutes.Games, "IconLibrary", () => OpenTab(ShellRoutes.Games));
        Add(ShellRoutes.Media, "IconFilm", () => OpenTab(ShellRoutes.Media));
        Add(ShellRoutes.Music, "IconMusic", () => OpenTab(ShellRoutes.Music));
        Add(ShellRoutes.Search, "IconSearch", OpenSearch);
        Add(ShellRoutes.Settings, "IconSettings", () => OpenTab(ShellRoutes.Settings));
        // A game at random, on the Games space's shelf with focus on Play (GamesSpacePage.SurpriseMe).
        places.Add(new("Surprise me", "IconDice", false, SurpriseMe));
        return places;
    }

    /// <summary>X: the focused item's options (Play, Details, Favourite, Hide, Mark watched); false when it has none.</summary>
    public bool OpenOptions()
    {
        if (Frame.HasOverlay || Frame.CurrentPage is not IOptionsSource source || FocusController.Focused(Frame.CurrentPage) is not { } focused) return false;
        if (source.OptionsFor(focused) is not { } options || options.Choices.Count == 0) return false;
        var choices = new List<MenuChoice>();
        // Never more rows than a sheet holds: the rest behind "More" (a game with Picture and sound and save backups).
        var rows = Sheets.Fold(options.Choices, rest => Avalonia.Threading.Dispatcher.UIThread.Post(() => Sheets.Open(Frame, "Options", options.Title, rest)));
        foreach (var c in rows) choices.Add(c with { Choose = () => { Frame.CloseOverlay(sound: false); c.Choose(); } });
        var sheet = new CouchSheet("Options", options.Title, choices);
        shell.Log.Line($"shell: options for '{options.Title}'");
        Frame.OpenOverlay(sheet, sheet.Rows[0], toggle: NavAction.X);
        return true;
    }

    /// <summary>Y: Search, on top of where you are; in Music, the music's own.</summary>
    public void OpenSearch()
    {
        // A menu or dialog keeps the buttons: Y behind it would close it without a choice.
        if (Frame.HasOverlay || !CanSearchFromHere) return;
        CouchSounds.Player.Play(UiSound.Select);
        shell.Navigate(SpaceRoute() == ShellRoutes.Music && global::Couch.Shell.Pages.Music.MusicRoute.CanSearch ? ShellRoutes.MusicSearch : ShellRoutes.Search);
    }

    /// <summary>
    /// LB (-1) / RB (+1): the next top tab (Home, Games, Watch, Music, Search, Settings). A page inside a
    /// space (a game's details, the films grid) belongs to the tab it was opened from, so the
    /// switch is from that tab, and the pages above it go. A tab takes the tab's place (Back still
    /// goes where it went before); Home is the first page itself, so going to Home is going back
    /// to it, and leaving Home opens the tab on top of it. False, with the edge bump, past the
    /// last tab or before Home.
    /// </summary>
    public bool SwitchTab(int direction)
    {
        // LB/RB behind a menu or dialog would drop it (the crash screen, Back to the desk?) unanswered.
        if (Frame.HasOverlay) return false;
        // While typing, as Y does nothing either: a bumper meant for a trigger (the caret) threw the text away.
        if (Frame.CurrentPage is global::Couch.Shell.Controls.Keyboard.KeyboardPage)
        {
            Frame.Bump(direction > 0 ? NavAction.Right : NavAction.Left);
            return false;
        }
        var tabs = ShellRoutes.Tabs;
        var (depth, tab) = WhereInTabs();
        if (tab < 0)
        {
            // Nowhere near a tab (setup over nothing): the first space or the last tab, on top.
            shell.Navigate(direction > 0 ? tabs[1] : tabs[^1]);
            return true;
        }
        int to = tab + direction;
        // A hidden tab (Music while it is off; Music and Settings for Kids) is stepped over, and past Search is the edge.
        while (to >= 0 && to < tabs.Count && shell.IsHidden(tabs[to])) to += direction;
        if (to < 0 || to >= tabs.Count)
        {
            Frame.Bump(direction > 0 ? NavAction.Right : NavAction.Left);
            return false;
        }
        CouchSounds.Player.Play(UiSound.Move);
        shell.Log.Line($"shell: tab {tabs[tab]} -> {tabs[to]}");
        GoToTab(to, depth, tab);
        return true;
    }

    /// <summary>
    /// The tab the page on top belongs to: the nearest page at or below the top that a tab opened
    /// (the first page is Home when Home opened it). (-1, -1) when there is none.
    /// </summary>
    private (int Depth, int Tab) WhereInTabs()
    {
        var pages = Frame.Pages.All;
        for (int k = pages.Count - 1; k >= 0; k--)
        {
            int t = IndexOf(ShellRoutes.Tabs, shell.RouteOf(pages[k]));
            if (t >= 0) return (k, t);
        }
        return (-1, -1);
    }

    /// <summary>The space the top page belongs to (its tab's route), or null.</summary>
    private string? SpaceRoute() => WhereInTabs() is { Tab: >= 0 } w ? ShellRoutes.Tabs[w.Tab] : null;

    private void GoToTab(int to, int depth, int from)
    {
        string route = ShellRoutes.Tabs[to];
        var pages = Frame.Pages.All;
        bool homeIsFirst = pages.Count > 0 && string.Equals(shell.RouteOf(pages[0]), ShellRoutes.Home, StringComparison.OrdinalIgnoreCase);
        if (route == ShellRoutes.Home && homeIsFirst)
        {
            Frame.Pages.BackToRoot();
            return;
        }
        if (ShellRoutes.Tabs[from] == ShellRoutes.Home && depth == 0)
        {
            // From Home (or a page opened from it): the tab opens on top of Home, so B comes back.
            Frame.TrimTo(1);
            shell.Navigate(route);
            return;
        }
        // From a tab (or a page inside it): the new tab takes that tab's place.
        Frame.TrimTo(depth + 1);
        shell.Replace(route);
    }
    /// <summary>B on Home: a question with Stay focused, so a stray press never leaves.</summary>
    public bool AskBackToDesk() => AskBackToDesk(force: false);

    /// <summary>"Exit to desktop?" from any page (the phone remote's Back to the desk).</summary>
    public bool AskBackToDeskFromAnywhere() => AskBackToDesk(force: true);

    private bool AskBackToDesk(bool force)
    {
        if (!force && Frame.Pages.Count > 1) return false;
        if (Frame.HasOverlay) return true;
        CouchConfirm? dialog = null;
        // Design review round 3, follow-up 1 (A-01): the body no longer starts with the code name's word.
        dialog = new CouchConfirm(Couch.Core.Support.PlainWords.ExitQuestion, Couch.Core.Support.PlainWords.ExitQuestionBody,
            Couch.Core.Support.PlainWords.ReturnHome, () => { Frame.CloseOverlay(sound: false); _ = GoToDesk(); },
            Couch.Core.Support.PlainWords.Stay, () => Frame.CloseOverlay());
        Frame.OpenOverlay(dialog, dialog.Safe, onBack: () => Frame.CloseOverlay(sound: false));
        return true;
    }

    private async Task GoToDesk()
    {
        shell.Log.Line("shell: Back to the desk chosen");
        bool sent = await shell.SendToAgent(new UserChoseDesk());
        Frame.ShowToast(sent ? "Exiting to desktop" : $"{Couch.Core.Brand.AppName} cannot exit to desktop: its agent is not running.",
            sent ? ToastKind.Info : ToastKind.Error);
    }

    /// <summary>
    /// The crash screen: the design system's confirm, over everything.
    /// In couch mode Back to the desk is the safe, focused choice (and B); at the desk it is Close.
    /// Restart opens the shell again.
    /// </summary>
    public CouchConfirm ShowCrash(bool couch, Action backToDesk, Action restart)
    {
        string app = Couch.Core.Brand.AppName;
        var dialog = new CouchConfirm("Something went wrong",
            couch ? $"{app} is exiting to desktop. Choose Restart {app} to stay on the TV." : $"{app} has to close. Your desk is not affected.",
            $"Restart {app}", restart,
            couch ? "Exit to desktop" : "Close", backToDesk);
        Frame.OpenOverlay(dialog, dialog.Safe, onBack: backToDesk);
        return dialog;
    }

    /// <summary>
    /// The watchdog's notice (A-09): the part of Maru that switches the screens stopped answering
    /// during couch mode. Back to the desk (focused) puts the desk back without it; Keep waiting
    /// (or B) closes the notice.
    /// </summary>
    public CouchConfirm ShowAgentLost(Action backToDesk, Action keepWaiting)
    {
        var e = Couch.Core.Support.CouchErrors.Describe(Couch.Core.Support.CouchErrorKind.AgentNotRunning);
        CouchConfirm? dialog = null;
        dialog = new CouchConfirm(e.Title, e.WhatHappened + " Exit to desktop puts the screens, sound and windows back as they were.",
            "Keep waiting", () => { Frame.CloseOverlay(); keepWaiting(); },
            "Exit to desktop", () => { Frame.CloseOverlay(sound: false); backToDesk(); });
        Frame.OpenOverlay(dialog, dialog.Safe, onBack: () => { Frame.CloseOverlay(); keepWaiting(); });
        return dialog;
    }

    /// <summary>Home from anywhere (Go to).</summary>
    public void GoHome()
    {
        if (Frame.Pages.BackToRoot()) CouchSounds.Player.Play(UiSound.Back);
    }

    /// <summary>A tab from Go to: the same move as LB/RB to it (nothing when you are on it).</summary>
    private void OpenTab(string route)
    {
        if (shell.RouteOf(Frame.CurrentPage) == route) return;
        var (depth, tab) = WhereInTabs();
        int to = IndexOf(ShellRoutes.Tabs, route);
        if (tab < 0 || to < 0) { shell.Navigate(route); return; }
        GoToTab(to, depth, tab);
    }

    /// <summary>The Games space, then Surprise me on it.</summary>
    private void SurpriseMe()
    {
        OpenTab(ShellRoutes.Games);
        if (Frame.CurrentPage is global::Couch.Shell.Pages.Games.GamesSpacePage games) games.SurpriseMe();
        else shell.Log.Line("shell: surprise me: the Games space did not open");
    }

    private static int IndexOf(IReadOnlyList<string> list, string? item)
    {
        for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], item, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
