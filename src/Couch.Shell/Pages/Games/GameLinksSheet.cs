using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// "Open on your phone" (X on a game's details): the TV has no browser, so a game's pages (its
/// store page, PCGamingWiki, HowLongToBeat; Library GameLinks) are shown as a QR code to point a
/// phone at. The one dialog (CouchDialog): the code on the left, the pages as rows on the right;
/// moving to a row shows its code and where it leads. A or B closes. Nothing opens on the TV and
/// nothing is sent anywhere: the code is made on this PC.
/// </summary>
public sealed class GameLinksSheet : ContentControl
{
    private readonly QrCodeView _code = new();
    private readonly TextBlock _where = Ui.Text("", "caption tertiary");

    public GameLinksSheet(Game game)
    {
        Links = GameLinks.For(game);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        _where.TextAlignment = Avalonia.Media.TextAlignment.Center;
        _where.Width = T.Size.QrSide;
        _where.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        _where.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;

        var rows = new StackPanel { Spacing = T.Space.S, VerticalAlignment = VerticalAlignment.Top };
        foreach (var link in Links)
        {
            var row = new CouchListRow { Title = link.Label, Tag = "link:" + link.Kind };
            HintText.SetActivate(row, "Done");
            var shown = link;
            row.GotFocus += (_, _) => Show(shown);
            row.Click += (_, _) => Sheets.FrameOf(this)?.CloseOverlay();
            Rows.Add(row);
            rows.Children.Add(row);
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = T.Space.Xl };
        grid.Children.Add(new StackPanel { Spacing = T.Space.S, Children = { _code, _where } });
        Grid.SetColumn(rows, 1);
        grid.Children.Add(rows);

        Dialog = new CouchDialog
        {
            // Centred in what is left above the hint bar's band, inside the safe area.
            Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve),
            Title = "Open on your phone",
            Content = new StackPanel
            {
                Spacing = T.Space.L,
                Children = { Ui.Text($"Point your phone's camera at the code to open {game.Name} there.", "body secondary"), grid },
            },
        };
        Content = Dialog;
        if (Links.Count > 0) Show(Links[0]);
    }

    /// <summary>The pages offered, in row order.</summary>
    public IReadOnlyList<GameLink> Links { get; }

    /// <summary>One row per page.</summary>
    public List<CouchListRow> Rows { get; } = [];

    public CouchDialog Dialog { get; }

    public QrCodeView Code => _code;

    /// <summary>The page whose code is on show.</summary>
    public GameLink? Shown { get; private set; }

    /// <summary>Shows a page's code and, under it, the site it leads to.</summary>
    public void Show(GameLink link)
    {
        Shown = link;
        _code.Text = link.Url;
        _where.Text = Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) ? uri.Host : link.Url;
    }

    /// <summary>Opens it over the page <paramref name="from"/> is on, with the Open motion; false outside a frame (screenshots).</summary>
    public static bool Open(Control from, Game game)
    {
        if (Sheets.FrameOf(from) is not { } frame) return false;
        var sheet = new GameLinksSheet(game);
        if (sheet.Rows.Count == 0) return false;
        frame.OpenOverlay(sheet, sheet.Rows[0], toggle: Couch.Shell.Input.NavAction.X, closed: () => sheet.Dialog.IsOpen = false);
        Dispatcher.UIThread.Post(() => sheet.Dialog.IsOpen = true, DispatcherPriority.Render);
        return true;
    }
}
