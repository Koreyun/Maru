using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Core.Audio;
using Couch.Core.QuickMenu;
using Couch.Shell.QuickMenu;
using Couch.Tests.Fakes;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Now playing in the quick menu: what plays on the PC over the floor (the agent reads Windows'
/// media sessions; here a model fed by hand), its two buttons, updated in place so the focus stays,
/// and gone without a word when the session goes.
/// </summary>
public class NowPlayingQuickMenuTests
{
    private static readonly NowPlaying Song = new("Spotify.exe", "Weird Fishes", "Radiohead", "Spotify", Playing: true, ArtFile: null, CanNext: true, CanPrevious: true);

    private static (QuickMenuModel Model, List<(string Session, string Action)> Asked, List<string> Log) Make(bool agent = true)
    {
        var asked = new List<(string, string)>();
        var log = new List<string>();
        var model = new QuickMenuModel(new VolumeControl(new FakeVolume(), Serilog.Core.Logger.None), new NoGame(), () => Task.FromResult(true),
            ListSink.Logger(log), music: agent ? new MusicChoice((s, a) => { asked.Add((s, a)); return Task.FromResult(true); }) : null);
        return (model, asked, log);
    }

    private sealed class FakeVolume : ISystemVolume
    {
        public VolumeLevel? Read() => new(0.5f, false);
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }

    private sealed class NoGame : IRunningGame
    {
        public RunningGameInfo? Current => null;
        public QuitResult Quit() => new(false, "none");
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("Chrome", "Chrome")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "ZuneMusic")]
    [InlineData(@"C:\Program Files\foobar2000\foobar2000.exe", "Foobar2000")]
    [InlineData("", "Music")]
    public void The_app_is_named_from_windows_session_id(string id, string app) => Assert.Equal(app, NowPlayingWords.App(id));

    [Fact]
    public void A_tab_with_no_title_shows_the_app_and_no_artist_line()
    {
        Assert.Equal("Chrome", NowPlayingWords.Title("  ", "Chrome"));
        Assert.Null(NowPlayingWords.Artist(""));
        Assert.Equal("Radiohead", NowPlayingWords.Artist(" Radiohead "));
    }

    [Fact]
    public async Task The_model_shows_what_the_agent_says_only_while_open_and_tells_only_changes()
    {
        var (model, asked, log) = Make();
        model.ShowMusic(Song);
        Assert.Null(model.Music); // closed: ignored
        model.Open("test");
        int told = 0;
        model.MusicChanged += () => told++;
        model.ShowMusic(Song);
        model.ShowMusic(Song with { }); // the same again: no change
        Assert.Equal(1, told);
        Assert.True(await model.PressMusic(MediaActions.Next));
        Assert.Equal([("Spotify.exe", MediaActions.Next)], asked);
        Assert.False(await model.PressMusic("rewind")); // not a button the menu has
        model.ShowMusic(null);
        Assert.Equal(2, told);
        Assert.False(await model.PressMusic(MediaActions.PlayPause)); // nothing shown: nothing asked
        Assert.Single(asked);
        Assert.Contains(log, l => l.Contains("Now playing goes"));

        model.ShowMusic(Song);
        model.Close("test");
        Assert.Null(model.Music); // asked again at the next open
    }

    [Fact]
    public void Without_the_agent_there_is_no_section()
    {
        var (model, _, _) = Make(agent: false);
        model.Open("test");
        model.ShowMusic(Song);
        Assert.Null(model.Music);
    }

    private static (QuickMenuPanel Panel, Window Window) Shown(QuickMenuModel model)
    {
        var panel = new QuickMenuPanel(model);
        var window = new Window { Content = panel, Width = T.ReferenceWidth, Height = T.ReferenceHeight };
        window.Show();
        Headless.Settle();
        return (panel, window);
    }

    [Fact]
    public void A_song_with_no_cover_has_no_empty_square_beside_it() => Headless.Run(() =>
    {
        var (model, _, _) = Make();
        model.Open("test");
        var (panel, window) = Shown(model);
        try
        {
            static Border Art(NowPlayingSection s) => s.GetVisualDescendants().OfType<Border>().Single(b => b.Child is Image);
            model.ShowMusic(Song); // the first thing that plays has no cover
            Headless.Settle();
            Assert.False(Art(panel.Music).IsVisible);

            // A song with a cover, then nothing, then one without.
            panel.Music.LoadArt = (_, set) => set(null);
            model.ShowMusic(Song with { ArtFile = "cover.jpg" });
            model.ShowMusic(null);
            model.ShowMusic(Song with { Title = "Reckoner" });
            Headless.Settle();
            Assert.False(Art(panel.Music).IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Over_the_dock_only_while_something_plays_and_its_buttons_follow_in_place() => Headless.Run(() =>
    {
        var (model, asked, _) = Make();
        model.Open("test");
        var (panel, window) = Shown(model);
        try
        {
            Assert.False(panel.Music.IsVisible); // nothing plays: no section, no placeholder

            model.ShowMusic(Song);
            Headless.Settle();
            Assert.True(panel.Music.IsVisible);
            Assert.Equal("Weird Fishes", panel.Music.TitleText);
            Assert.Equal("Radiohead", panel.Music.ArtistText);
            Assert.True(panel.Music.Next.IsVisible);
            // Above the rows: the music buttons come before the first row on the page.
            double buttons = panel.Music.PlayPause.TranslatePoint(new Point(), panel)!.Value.Y;
            double firstRow = panel.Pressables[0].TranslatePoint(new Point(), panel)!.Value.Y;
            Assert.True(buttons < firstRow);

            // Right from the volume (Up is its own), then Up reaches the music and Down comes back to the dock.
            panel.Pressables[1].Focus(NavigationMethod.Directional);
            Assert.True(panel.Move(Couch.Shell.Input.NavAction.Up));
            Headless.Settle();
            Assert.True(panel.Music.PlayPause.IsFocused);
            Assert.True(panel.Move(Couch.Shell.Input.NavAction.Down));
            Headless.Settle();
            Assert.True(panel.Pressables[1].IsFocused);

            panel.Music.PlayPause.Focus(NavigationMethod.Directional);
            var button = panel.Music.PlayPause;
            model.ShowMusic(Song with { Playing = false, Title = "Reckoner" }); // paused, and the next song's words
            Headless.Settle();
            Assert.Same(button, panel.Music.PlayPause);
            Assert.True(panel.Music.PlayPause.IsFocused); // in place: the focus stays
            Assert.Equal("Reckoner", panel.Music.TitleText);

            panel.Music.PlayPause.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Assert.Equal([("Spotify.exe", MediaActions.PlayPause)], asked);

            // Previous, play or pause, next, left to right.
            double X(Control c) => c.TranslatePoint(new Point(), panel)!.Value.X;
            Assert.True(X(panel.Music.Previous) < X(panel.Music.PlayPause) && X(panel.Music.PlayPause) < X(panel.Music.Next));
            panel.Music.Previous.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Assert.Equal(("Spotify.exe", MediaActions.Previous), asked[^1]);

            panel.Music.Previous.Focus(NavigationMethod.Directional);
            model.ShowMusic(Song with { CanNext = false, CanPrevious = false }); // the app cannot skip either way
            Headless.Settle();
            Assert.False(panel.Music.Next.IsVisible);
            Assert.False(panel.Music.Previous.IsVisible);
            Assert.True(panel.Music.PlayPause.IsFocused); // the focus went to play or pause

            model.ShowMusic(null); // the session went: the section goes without a word, the focus to the first row
            Headless.Settle();
            Assert.False(panel.Music.IsVisible);
            Assert.True(panel.Pressables[0].IsFocused);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_long_title_ends_in_an_ellipsis_and_never_pushes_the_buttons_off_the_panel() => Headless.Run(() =>
    {
        var (model, _, _) = Make();
        model.Open("test");
        var (panel, window) = Shown(model);
        try
        {
            model.ShowMusic(Song with { Title = string.Concat(Enumerable.Repeat("A very long song title ", 12)), Artist = string.Concat(Enumerable.Repeat("Someone ", 20)) });
            Headless.Settle();
            var lines = panel.Music.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).ToList();
            Assert.All(lines, t => Assert.Equal(TextTrimming.CharacterEllipsis, t.TextTrimming));
            Assert.All(lines, t => Assert.True(t.Bounds.Height < t.FontSize * 2, "one line each"));
            double right = panel.Bounds.Width;
            foreach (var b in new[] { panel.Music.Previous, panel.Music.PlayPause, panel.Music.Next })
            {
                var at = b.TranslatePoint(new Point(b.Bounds.Width, 0), panel)!.Value;
                Assert.True(at.X <= right + 0.5, "the button stays on the panel");
            }
        }
        finally { window.Close(); }
    });
}
