using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Couch.Library.Artwork;
using Couch.Shell.Pages.Games;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>
/// The "Your games" section (P4): Add a game (program, name, arguments) at the top; then every
/// game in a list, and for the one chosen its name, program and arguments (Browse… for the
/// program), its cover, background and logo each with Choose a file… and the online pictures,
/// Reset to automatic, and Remove for games added by hand. Desk scale, Fluent's controls.
/// </summary>
public sealed partial class DeskSettingsView
{
    /// <summary>The Tag on the games list, so the wording check reads it as values (game names as the stores write them).</summary>
    public const string GamesListTag = "games-list";

    private Pages.Media.ArtworkLoader? _deskArt;
    private ArtworkKind _pictureKind = ArtworkKind.Cover;

    /// <summary>The thumbnails of the online pictures on show (captures and tests).</summary>
    public WrapPanel? PictureChoices { get; private set; }

    /// <summary>Finished showing the online pictures for the chosen kind (captures and tests wait on it).</summary>
    public Task PicturesShown { get; private set; } = Task.CompletedTask;

    private void BuildGames()
    {
        if (_ctx.Games is not { } games) return;
        _deskArt ??= new Pages.Media.ArtworkLoader(_ctx.Log, EditGameModel.PreviewHttp);
        _rows.Children.Add(AddGameBlock(games));
        _rows.Children.Add(ChangeGameBlock(games));
        _status.Text = games.Status;
    }

    /// <summary>Shows the section with this game chosen (captures and tests).</summary>
    public void SelectGame(string id)
    {
        if (_ctx.Games is not { } games) return;
        games.Select(id);
        Select(DeskGamesModel.SectionKey);
        RedrawGames();
        // The chosen game's block at the top, past Add a game.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_rows.Children.Count > 1) _scroll.Offset = new Vector(0, _rows.Children[1].Bounds.Y);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The online pictures for a kind of the chosen game (as Online pictures does).</summary>
    public Task ShowPictures(ArtworkKind kind)
    {
        _pictureKind = kind;
        RedrawGames();
        return PicturesShown = LoadPictures(kind);
    }

    private void RedrawGames()
    {
        if (ShownSection != DeskGamesModel.SectionKey) return;
        double offset = _scroll.Offset.Y;
        _rows.Children.Clear();
        BuildGames();
        _scroll.Offset = new Vector(0, offset);
    }

    private Control AddGameBlock(DeskGamesModel games)
    {
        var name = new TextBox { PlaceholderText = "The program's name" };
        var program = new TextBox { PlaceholderText = "Not chosen" };
        var arguments = new TextBox { PlaceholderText = "None" };
        var add = new Button { Content = "Add", Classes = { "accent" } };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            _status.Text = "Adding, and looking for its pictures online…";
            bool ok = await games.AddAsync(name.Text ?? "", program.Text ?? "", arguments.Text ?? "");
            add.IsEnabled = true;
            if (ok) RedrawGames();
            else _status.Text = games.Status;
        };
        return Block(DeskGamesModel.AddTitle, "A game no store knows: choose the program that starts it. Its pictures come from the online details.",
            Field("Program", ProgramPicker(program)),
            Field("Name", name),
            Field("Arguments", arguments),
            add);
    }

    private Control ChangeGameBlock(DeskGamesModel games)
    {
        var list = new ListBox { Height = D.ListHeight, SelectionMode = SelectionMode.Single, Tag = GamesListTag };
        foreach (var g in games.Games)
        {
            var item = new ListBoxItem
            {
                Tag = g.Id,
                Padding = new Thickness(D.Gap.S, D.Gap.Xs),
                Content = new StackPanel { Spacing = 0, Children = { Text(g.Name, "body"), Text(DeskGamesModel.Describe(g), "caption tertiary") } },
            };
            list.Items.Add(item);
            if (g.Id == games.SelectedId) list.SelectedItem = item;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: string id } && id != games.SelectedId)
            {
                games.Select(id);
                _pictureKind = ArtworkKind.Cover;
                RedrawGames();
            }
        };
        const string help = "Choose a game, then change what you like. Empty boxes go back to what the store says.";
        return games.Selected is { } game ? Block("Change a game", help, list, Editor(games, game)) : Block("Change a game", help, list);
    }

    private Control Editor(DeskGamesModel games, Library.Games.Game game)
    {
        var name = new TextBox { Text = game.Name };
        var program = new TextBox { Text = games.Program, PlaceholderText = games.StartsByLink ? "Started by its store" : "Not chosen" };
        var arguments = new TextBox { Text = games.Arguments, PlaceholderText = "None" };
        var save = new Button { Content = DeskGamesModel.SaveLabel, Classes = { "accent" } };
        save.Click += (_, _) =>
        {
            if (games.SaveDetails(name.Text ?? "", program.Text ?? "", arguments.Text ?? "")) RedrawGames();
            else _status.Text = games.Status;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { save } };
        if (games.IsEdited)
        {
            var reset = new Button { Content = DeskGamesModel.ResetLabel };
            reset.Click += (_, _) => { games.Reset(); RedrawGames(); };
            buttons.Children.Add(reset);
        }
        if (games.CanRemove)
        {
            var remove = new Button { Content = DeskGamesModel.RemoveLabel };
            remove.Click += (_, _) => { if (games.Remove()) RedrawGames(); else _status.Text = games.Status; };
            buttons.Children.Add(remove);
        }
        var argsHelp = games.StartsByLink ? "Its store starts it: arguments apply once you choose a program." : "Added after the program's path when it starts.";
        return new StackPanel
        {
            Spacing = D.Gap.M,
            Children =
            {
                Field("Name", name),
                Field("Program", ProgramPicker(program)),
                Field("Arguments", arguments, argsHelp),
                buttons,
                Pictures(games, game),
            },
        };
    }

    private Control Pictures(DeskGamesModel games, Library.Games.Game game)
    {
        var rows = new StackPanel { Spacing = D.Gap.S };
        rows.Children.Add(Text("Pictures", "body"));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.L };
        foreach (var kind in EditGameModel.Kinds)
        {
            bool wide = kind != ArtworkKind.Cover;
            var image = Thumbnail(wide);
            _deskArt!.Now(EditGameModel.Current(game, kind), image.Width, img => image.Source = img);
            var frame = new Border { Child = image, ClipToBounds = true, CornerRadius = new CornerRadius(D.Corner.Cover), HorizontalAlignment = HorizontalAlignment.Left };
            frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("BgControl"));
            var file = new Button { Content = "Choose a file…" };
            var k = kind;
            file.Click += async (_, _) =>
            {
                if (await PickPicture(EditGameModel.KindName(k)) is { } path)
                {
                    games.SetPictureFile(k, path);
                    RedrawGames();
                }
            };
            var online = new Button { Content = "Online pictures" };
            online.Click += (_, _) => _ = ShowPictures(k);
            kinds.Children.Add(new StackPanel
            {
                Spacing = D.Gap.Xs,
                Children = { Text(EditGameModel.KindName(kind), "caption secondary"), frame, file, online },
            });
        }
        rows.Children.Add(kinds);
        PictureChoices = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = D.Gap.S, LineSpacing = D.Gap.S };
        rows.Children.Add(Text($"{EditGameModel.KindName(_pictureKind)}: click one to use it", "caption secondary"));
        rows.Children.Add(PictureChoices);
        return rows;
    }

    private async Task LoadPictures(ArtworkKind kind)
    {
        if (_ctx.Games is not { Art: { } art } games || PictureChoices is not { } panel) return;
        _status.Text = "Looking for pictures…";
        var options = art.Found(kind) ?? await art.FindAsync(kind);
        if (!ReferenceEquals(panel, PictureChoices)) return;
        panel.Children.Clear();
        bool wide = kind != ArtworkKind.Cover;
        foreach (var option in options)
        {
            var image = Thumbnail(wide);
            _deskArt!.Now(option.Source, image.Width, img => image.Source = img);
            var pick = new Button
            {
                Padding = new Thickness(D.Gap.Xxs),
                Content = new StackPanel { Spacing = D.Gap.Xxs, Children = { image, Text(option.InUse ? EditGameModel.InUseText : option.From, "caption tertiary") } },
            };
            ToolTip.SetTip(pick, option.From);
            var chosen = option;
            pick.Click += async (_, _) =>
            {
                if (await games.ChoosePictureAsync(kind, chosen)) RedrawGames();
                else _status.Text = games.Status;
            };
            panel.Children.Add(pick);
        }
        if (ShownSection != DeskGamesModel.SectionKey) return; // another section's line is on the bar now
        _status.Text = options.Count(o => !o.InUse) == 0 ? "No other pictures were found. Choose a file instead." : $"{options.Count} pictures.";
    }

    /// <summary>A picture's thumbnail: one height for every kind, covers 2:3, backgrounds and logos 16:9.</summary>
    private static Image Thumbnail(bool wide)
    {
        double h = D.ListHeight * 0.45;
        return new Image { Height = h, Width = wide ? h * 16 / 9 : h * 2 / 3, Stretch = Stretch.UniformToFill };
    }

    /// <summary>Scrolls the online pictures into view (captures).</summary>
    public void ScrollToPictures()
    {
        if (PictureChoices is { } p && p.TranslatePoint(new Point(0, 0), _rows) is { } at) _scroll.Offset = new Vector(0, Math.Max(0, at.Y - D.ListHeight));
    }

    // ---- parts ----

    private static Control Block(string title, string help, params Control[] content)
    {
        var block = new StackPanel { Spacing = D.Gap.S, MaxWidth = D.TextWidth * 1.6, HorizontalAlignment = HorizontalAlignment.Left };
        block.Children.Add(Text(title, "body"));
        var h = Wrapped(help, "caption secondary");
        h.MaxWidth = D.TextWidth;
        h.HorizontalAlignment = HorizontalAlignment.Left;
        block.Children.Add(h);
        foreach (var c in content) block.Children.Add(c);
        var rule = new Border { BorderThickness = new Thickness(0, 0, 0, D.RuleWidth), Padding = new Thickness(0, 0, 0, D.Gap.M), Child = block };
        rule.Bind(Border.BorderBrushProperty, rule.GetResourceObservable("DeskRule"));
        return rule;
    }

    private static Control Field(string label, Control editor, string? help = null)
    {
        var left = new StackPanel { Spacing = D.Gap.Xxs, Children = { Text(label, "body") } };
        if (help is not null) left.Children.Add(Wrapped(help, "caption secondary"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = D.Gap.Xl };
        grid.Children.Add(left);
        editor.Width = D.EditorWidth;
        Grid.SetColumn(editor, 1);
        grid.Children.Add(editor);
        return grid;
    }

    private Control ProgramPicker(TextBox box)
    {
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            if (await PickProgram("The program that starts the game") is { } picked) box.Text = picked;
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = D.Gap.S };
        row.Children.Add(box);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        return row;
    }

    private async Task<string?> PickPicture(string title)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return null;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = [.. Couch.Library.Games.ChosenArtwork.Extensions.Select(e => "*" + e)] }],
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
