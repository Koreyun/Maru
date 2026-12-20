using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Couch.Core.Audio;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.QuickMenu;

/// <summary>
/// Now playing in the quick menu: what plays on the PC (the agent's answer, QuickMenuModel.Music),
/// under the menu's title and above its rows, only while there is something. The picture, when
/// the session has one, a 64 px square at Radius.Card on the left (no placeholder without one);
/// "Now playing" (caption, tertiary), the title (body) and the artist (caption, secondary), each
/// one line with an ellipsis, so a long title never pushes anything off the panel; then the
/// buttons, icon only, in one row Space.L apart: previous, play or pause, and next, previous and
/// next only when the app says it can. No progress bar. Updated in place on every
/// answer, so the focus stays on its button; gone without a word when the session goes.
/// </summary>
public sealed class NowPlayingSection : ContentControl
{
    private readonly QuickMenuModel _model;
    private readonly Border _art = new() { Width = T.Size.IconLargeSize, Height = T.Size.IconLargeSize, CornerRadius = new CornerRadius(T.Radius.Card), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
    private readonly Image _artImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = Line("body"), _artist = Line("caption secondary");
    private readonly CouchButton _previous = IconButton("IconPrevious"), _playPause = IconButton("IconPause"), _next = IconButton("IconNext");
    private string? _artFile;
    private int _artLoads;

    /// <summary>Loads a session's picture into the square (a file on a worker in the shell; a painted one in screenshots).</summary>
    public Action<string, Action<IImage?>> LoadArt
    {
        get => _loadArt;
        set { _loadArt = value; _artFile = null; } // the next Show loads the picture with it
    }

    private Action<string, Action<IImage?>> _loadArt = LoadFromFile;

    public NowPlayingSection(QuickMenuModel model)
    {
        _model = model;
        Focusable = false;
        // A focused button grows past this section's edge (Avalonia's controls clip by default, and cut Previous flat).
        ClipToBounds = false;
        _art.Child = _artImage;
        _previous.Tag = MediaActions.Previous;
        _playPause.Tag = MediaActions.PlayPause;
        _next.Tag = MediaActions.Next;
        _previous.Click += (_, _) => _ = _model.PressMusic(MediaActions.Previous);
        _playPause.Click += (_, _) => _ = _model.PressMusic(MediaActions.PlayPause);
        _next.Click += (_, _) => _ = _model.PressMusic(MediaActions.Next);
        var words = new StackPanel { Spacing = T.Space.Xxs, VerticalAlignment = VerticalAlignment.Center, Children = { Line("caption tertiary", "Now playing"), _title, _artist } };
        var top = new DockPanel { LastChildFill = true };
        _art.Margin = new Thickness(0, 0, T.Space.M, 0);
        DockPanel.SetDock(_art, Dock.Left);
        top.Children.Add(_art);
        top.Children.Add(words);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { _previous, _playPause, _next } };
        // A clear break before the menu's rows (Space.L, was S): the focused Volume up nearly touched the controls.
        Content = new StackPanel { Spacing = T.Space.M, Margin = new Thickness(0, T.Space.S, 0, T.Space.L), Children = { top, buttons } };
        Show();
    }

    /// <summary>The buttons, left to right (tests).</summary>
    public CouchButton Previous => _previous;
    public CouchButton PlayPause => _playPause;
    public CouchButton Next => _next;

    /// <summary>The words shown (tests).</summary>
    public string TitleText => _title.Text ?? "";
    public string? ArtistText => _artist.IsVisible ? _artist.Text : null;

    /// <summary>Follows the model: hidden with nothing playing; else the words, the icon and the picture as they are now.</summary>
    public void Show()
    {
        var now = _model.Music;
        bool hadNext = _next.IsFocused, hadPrevious = _previous.IsFocused;
        IsVisible = now is not null;
        if (now is null)
        {
            _artFile = null;
            _artLoads++; // a picture still loading is for a song that is gone
            _artImage.Source = null;
            _art.IsVisible = false; // the next song may have none
            return;
        }
        _title.Text = now.Title;
        _artist.Text = now.Artist;
        _artist.IsVisible = now.Artist is not null;
        // Pause while it plays, play while it is paused: the button says what it will do.
        _playPause.Content = Icon(now.Playing ? "IconPause" : "IconPlay");
        _next.IsVisible = now.CanNext;
        _previous.IsVisible = now.CanPrevious;
        // A button that went while it had the focus hands it to play or pause, beside it.
        if ((hadNext && !_next.IsVisible) || (hadPrevious && !_previous.IsVisible)) _playPause.Focus(NavigationMethod.Directional);
        if (now.ArtFile != _artFile)
        {
            _artFile = now.ArtFile;
            _artImage.Source = null;
            _art.IsVisible = now.ArtFile is not null;
            int load = ++_artLoads; // only the latest load may set the picture (an earlier one may land after it)
            if (now.ArtFile is { } file)
                LoadArt(file, img => { if (load == _artLoads) { _artImage.Source = img; _art.IsVisible = img is not null; } });
        }
    }

    private static void LoadFromFile(string file, Action<IImage?> set) => Task.Run(() =>
    {
        IImage? img = null;
        try
        {
            using var stream = File.OpenRead(file);
            // Decoded at twice the square, off the interface thread.
            img = Bitmap.DecodeToWidth(stream, (int)(T.Size.IconLargeSize * 2));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException) { }
        Dispatcher.UIThread.Post(() => set(img));
    });

    private static TextBlock Line(string classes, string? text = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        foreach (var c in classes.Split(' ')) t.Classes.Add(c);
        return t;
    }

    private static PathIcon Icon(string key) => new() { Data = ScreenCanvas.Resource<Geometry>(key), Width = T.Size.IconSize, Height = T.Size.IconSize };

    // The design system's icon button (class "icon"): square, as tall as a button.
    private static CouchButton IconButton(string icon) => new() { Content = Icon(icon), Classes = { "icon" } };
}
