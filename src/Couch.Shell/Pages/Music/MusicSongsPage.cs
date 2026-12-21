using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Media.Spotify;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Music;

/// <summary>
/// The songs of an album or a playlist, as a list: A plays from that song on. Spotify shows apps the
/// songs of the person's own playlists only; anyone else's still plays, and the page says so.
/// </summary>
public sealed class MusicSongsPage : UserControl, Couch.Shell.Host.IInkFoot
{
    private readonly MusicContext _ctx;
    private readonly SpotifyTile _list;
    private readonly StackPanel _rows = new() { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
    private bool _read;
    private Control? _words;

    public MusicSongsPage(MusicContext ctx, SpotifyTile list)
    {
        _ctx = ctx;
        _list = list;
        var play = Row("Play", "IconPlay", () => _ = ctx.Session.PlayAsync(list));
        var shuffle = Row("Shuffle", "IconShuffle", () => _ = ctx.Session.PlayAsync(list, shuffle: true));
        _rows.Children.Add(play);
        _rows.Children.Add(shuffle);
        // Its cover at the right, on the floor the album that plays stands on in the Music tab.
        var cover = new NowPlayingStand
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, T.Floor.MusicLineY - T.Floor.MusicArt, T.SafeArea.Horizontal, 0),
        };
        ctx.Artwork.Now(list.Art, T.Floor.MusicArt, img => cover.Source = img);
        Content = ScreenCanvas.Wrap(new Panel
        {
            Children =
            {
                cover,
                // From the list's edge to the screen's: the floor is under the cover, never behind the rows.
                new FloorLine(wood: true) { Margin = new Thickness(T.SafeArea.Horizontal + T.Size.RowMaxWidth + T.Space.Xxxl, T.Floor.MusicLineY, 0, 0) },
                EditorLayout.Layout(list.Title, list.Subtitle ?? (list.Kind == SpotifyKind.Album ? "Album" : "Playlist"), Ui.Scroller(_rows, horizontal: false)),
            },
        });
        Ui.KeepFocusInView(this);
    }

    /// <summary>The songs' rows (tests).</summary>
    public IReadOnlyList<CouchListRow> Songs => [.. _rows.Children.OfType<CouchListRow>().Skip(2)];

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ctx.Session.Said += Say;
        if (_read) return;
        _read = true;
        string? problem = null;
        IReadOnlyList<SpotifyTile>? songs = null;
        try { songs = await _ctx.Session.Client.SongsAsync(_list); }
        catch (Exception ex) when (MusicSession.Expected(ex)) { problem = MusicSession.Words(ex); _read = false; }
        if (_words is not null) _rows.Children.Remove(_words);
        if (songs is null || songs.Count == 0)
        {
            _rows.Children.Add(_words = Ui.Text(problem ?? (songs is null ? "Spotify only lists the songs of your own playlists here. This one still plays." : "There are no songs in it."), "body secondary"));
            return;
        }
        foreach (var song in songs)
        {
            var row = new CouchListRow { Title = song.Subtitle is { Length: > 0 } by ? song.Title + " · " + by : song.Title, Value = song.Length is { } l ? MusicPage.Time(l) : null, Tag = song.Uri };
            HintText.SetActivate(row, "Play");
            row.Click += (_, _) => _ = _ctx.Session.PlayFromAsync(_list, song);
            _rows.Children.Add(row);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ctx.Session.Said -= Say;
        base.OnDetachedFromVisualTree(e);
    }

    private void Say(string words) => Sheets.FrameOf(this)?.ShowToast(words, ToastKind.Error);

    private static CouchListRow Row(string title, string icon, Action press)
    {
        var row = new CouchListRow { Title = title, Icon = Ui.Icon(icon) };
        HintText.SetActivate(row, title);
        row.Click += (_, _) => press();
        return row;
    }
}
