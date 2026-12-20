using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.Support;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>What a screen with nothing to show says, and the one thing that would fix it.</summary>
public enum EmptyAction
{
    None,
    RefreshLibrary,
    OpenSettings,
    Back,
    /// <summary>Do the failed thing again (a library scan, opening the saved library).</summary>
    TryAgain,
    /// <summary>Clear the grid's filter choices: every game again.</summary>
    ShowAll,
    /// <summary>Empty the search field (Search with no results).</summary>
    ClearSearch,
    /// <summary>Sign in to Spotify (Music).</summary>
    SignInToMusic,
}

/// <summary>
/// A screen's empty, busy or stopped state, decided by its view model (so it is tested without a
/// window) and drawn by <see cref="EmptyStateView"/> the same way on every screen: a notice with
/// a title, one sentence and at most one action. Busy shows the spinner and never an action.
/// </summary>
/// <param name="Label">The action's words when they are not the action's own (an error's ActionLabel).</param>
public sealed record EmptyState(string Title, string Text, NoticeKind Kind = NoticeKind.Info, EmptyAction Action = EmptyAction.None, string? Label = null)
{
    /// <summary>The button's words for the action, or null for none.</summary>
    public string? ActionLabel => Action switch
    {
        EmptyAction.None => null,
        _ when Label is not null => Label,
        EmptyAction.RefreshLibrary => "Refresh library",
        EmptyAction.OpenSettings => "Open settings",
        EmptyAction.Back => "Back",
        EmptyAction.TryAgain => "Try again",
        EmptyAction.ShowAll => "Show all games",
        EmptyAction.ClearSearch => "Clear search",
        EmptyAction.SignInToMusic => "Set up Spotify",
        _ => null,
    };

    /// <summary>
    /// The icon in the notice's medallion (an Info state): what the page is missing, by the one
    /// thing that would fix it: the library (refresh, show all), films (add a media folder in
    /// Settings), a search (clear it); Maru's own mark otherwise. Errors show the alert.
    /// </summary>
    public string IconKey => Action switch
    {
        EmptyAction.RefreshLibrary or EmptyAction.ShowAll => "IconLibrary",
        EmptyAction.OpenSettings => "IconFilm",
        EmptyAction.ClearSearch => "IconSearch",
        EmptyAction.SignInToMusic => "IconMusic",
        _ => "IconMaru",
    };

    /// <summary>A problem that stops the screen (CouchErrors' words): an Error notice whose one action is the error's.</summary>
    public static EmptyState From(CouchError error) =>
        new(error.Title, error.WhatHappened, NoticeKind.Error, EmptyAction.TryAgain, error.ActionLabel);
}

/// <summary>
/// A problem that does not stop the screen, said once in a quiet note: what is missing and what
/// still works ("Games and films still play here."). No button: the note goes when the problem
/// does, and B works as everywhere. Drawn by <see cref="EmptyStateView.Note"/>.
/// </summary>
public sealed record StatusNote(string Title, string Text, NoticeKind Kind = NoticeKind.Info);

/// <summary>
/// Every empty, error and offline state's words that are not a view model's own, in one place so
/// they read the same wherever they are met (tests check each against the wording rules).
/// </summary>
public static class States
{
    /// <summary>
    /// Games while the stores are read. The main screens never name the app (Apple-style: the
    /// screen is the product), so these say what happens, not who does it.
    /// </summary>
    public const string LookingForGames = "Reading what your stores have installed. Nothing is started.";

    /// <summary>Games once the stores were read and none had anything installed.</summary>
    public const string NoInstalledGames = "Install a game in Steam, Epic, GOG or Xbox, then choose Refresh library.";

    /// <summary>Home with no games, no films and no shows, once the first look has finished.</summary>
    public static EmptyState NothingYet(bool canRefresh) => new("Nothing here yet",
        "Install a game in Steam, Epic, GOG or Xbox, or add a folder of films and shows in Settings.",
        NoticeKind.Info, canRefresh ? EmptyAction.RefreshLibrary : EmptyAction.None);

    /// <summary>Search found nothing for what was typed.</summary>
    public static EmptyState NoSearchResults(string query) => new($"Nothing found for “{query.Trim()}”",
        "Check the spelling, or try the first letters of a name.", NoticeKind.Info, EmptyAction.ClearSearch);

    /// <summary>Search where only the filter chips stand in the way: without them there is something.</summary>
    public static EmptyState NothingWithTheseFilters { get; } = new("Nothing here with these filters",
        "There is something without them.", NoticeKind.Info, EmptyAction.ShowAll, "Clear the filters");

    /// <summary>Search with nothing in the library to search.</summary>
    public static EmptyState NothingToSearch { get; } = new("Nothing to search yet",
        "Games, films and shows appear here once they are in the library.");

    /// <summary>The link to the background part dropped (or never came up): what still works.</summary>
    public static StatusNote AgentNotConnected { get; } = new($"{Couch.Core.Brand.AppName} is not running in the background",
        "Games and films still play here. Exit to desktop waits until it runs again.", NoticeKind.Error);

    /// <summary>No network at all: everything on this PC works; only new online details wait.</summary>
    public static StatusNote Offline { get; } = new("Offline",
        "Everything on this PC still works. New artwork and details wait until the internet is back.");

    /// <summary>An online service (TMDB, Steam's store) did not answer during the last look.</summary>
    public static StatusNote DetailsUnreachable { get; } = new("Online details could not be reached",
        "Names and artwork from your files are shown meanwhile. The next look tries again.");

    /// <summary>Media folders that cannot be reached now (a drive unplugged, a network share down).</summary>
    public static StatusNote FoldersOffline(IReadOnlyList<string> folders) => folders.Count == 1
        ? new($"{Capital(PlainWords.FolderPhrase(folders[0]))} is not connected",
            "Its films and shows come back when it is. Everything else still works.")
        : new($"{folders.Count} media folders are not connected",
            "Their films and shows come back when they are. Everything else still works.");

    /// <summary>The saved library could not be read: games still come from the stores.</summary>
    public static StatusNote LibraryUnreadable { get; } = new("Your saved library could not be opened",
        "Games are read fresh from your stores meanwhile. Favourites and play time come back once it opens.", NoticeKind.Error);

    /// <summary>A refresh failed with games already in the library (with none, the page shows the error notice).</summary>
    public static StatusNote ScanFailed { get; } = new("Your games could not be refreshed",
        "The games already found are all still here. Refresh the library to try again.", NoticeKind.Error);

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>Draws an <see cref="EmptyState"/> as the design system's notice, a <see cref="StatusNote"/> as its quiet note, and placeholders.</summary>
public static class EmptyStateView
{
    /// <summary>Marks the empty state's one button (tests and the first focus find it by this).</summary>
    public const string ActionTag = "empty-action";

    /// <summary>Marks a placeholder tile (first scan): it holds a real tile's place and takes no focus.</summary>
    public const string PlaceholderTag = "placeholder";

    /// <summary>Marks the quiet note.</summary>
    public const string NoteTag = "status-note";

    /// <param name="act">Runs the state's action; the button is left out when this is null or the state has none.</param>
    public static CouchNotice Build(EmptyState state, Action<EmptyAction>? act)
    {
        var notice = new CouchNotice { Title = state.Title, Text = state.Text, Kind = state.Kind, Icon = ScreenCanvas.Resource<Geometry>(state.IconKey) };
        if (state.ActionLabel is { } label && act is not null && state.Kind != NoticeKind.Busy)
        {
            var button = new CouchButton
            {
                Content = state.Action == EmptyAction.Back ? Gallery.G.IconAndText("IconBack", label) : label,
                Tag = ActionTag,
            };
            if (state.Action != EmptyAction.Back) button.Classes.Add("primary");
            button.Click += (_, _) => act(state.Action);
            notice.Content = button;
        }
        return notice;
    }

    /// <summary>
    /// The quiet note: on glass, the info (or alert) icon, the title and one sentence, at the safe
    /// area's top right, where nothing focusable ever is. Never focusable, never a button.
    /// </summary>
    public static Control Note(StatusNote note)
    {
        var icon = new PathIcon
        {
            Data = ScreenCanvas.Resource<Geometry>(note.Kind == NoticeKind.Error ? "IconAlert" : "IconInfo"),
            Width = T.Size.IconSize,
            Height = T.Size.IconSize,
            VerticalAlignment = VerticalAlignment.Top,
        };
        // The theme's colours, followed live like every control's (Error for a problem).
        icon.Bind(PathIcon.ForegroundProperty, icon.GetResourceObservable(note.Kind == NoticeKind.Error ? "Error" : "TextSecondary"));
        var title = new TextBlock { Text = note.Title, TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("body");
        var text = new TextBlock { Text = note.Text, TextWrapping = TextWrapping.Wrap };
        text.Classes.Add("caption");
        text.Classes.Add("secondary");
        var words = new StackPanel { Spacing = T.Space.Xs, Margin = new Thickness(T.Space.M, 0, 0, 0), Children = { title, text } };
        var row = new DockPanel { Children = { icon, words } };
        DockPanel.SetDock(icon, Dock.Left);
        return new GlassPanel
        {
            Content = row,
            Tag = NoteTag,
            Focusable = false,
            IsHitTestVisible = false,
            MaxWidth = T.Size.RowMaxWidth / 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0),
        };
    }

    /// <summary>A tile's place while the first scan runs: the tile's own placeholder look, no title, no focus.</summary>
    public static TTile Placeholder<TTile>(TTile tile) where TTile : Control
    {
        tile.Tag = PlaceholderTag;
        tile.Focusable = false;
        tile.IsHitTestVisible = false;
        return tile;
    }

    /// <summary>How many placeholders a row holds: enough to run past the screen's right edge, as a full row does.</summary>
    public static int PlaceholdersPerRow(double tileWidth) =>
        (int)Math.Ceiling((T.ReferenceWidth - T.SafeArea.Horizontal) / (tileWidth + T.Size.TileGap));

    /// <summary>A row of placeholders, wide (Home, the Games space) or posters (the Watch space).</summary>
    public static StackPanel PlaceholderRow(Func<Control> tile, double tileWidth)
    {
        var row = PageParts.TileRow();
        for (int i = 0; i < PlaceholdersPerRow(tileWidth); i++) row.Children.Add(Placeholder(tile()));
        return row;
    }

    /// <summary>A row of wide game placeholders.</summary>
    public static StackPanel WidePlaceholderRow() => PlaceholderRow(() =>
    {
        var tile = new CouchTile();
        tile.Classes.Add("wide");
        return tile;
    }, T.Size.TileWideWidth);

    /// <summary>Placeholder covers for a floor (Host/FloorHome, FloorShelves), enough to run past the screen's edge.</summary>
    public static System.Collections.Generic.List<Control> FloorPlaceholders(T.Floor.Stand stand) =>
        [.. System.Linq.Enumerable.Range(0, (int)Math.Ceiling((T.ReferenceWidth - T.SafeArea.Horizontal) / stand.Pitch)).Select(_ => (Control)Placeholder(new CouchTile()))];

    /// <summary>Whether a control is a placeholder tile.</summary>
    public static bool IsPlaceholder(Control c) => Equals(c.Tag, PlaceholderTag);
}
