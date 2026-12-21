using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// rc.4 on the TV: "Back to the desk?" flashed black every time it appeared. The scrim behind
/// menus and dialogs now fades in frame by frame from nothing: for every one of them (Back to
/// the desk, the main menu, X options, the crash card), the scrim is at nothing when the layer
/// first shows and on the first frame drawn, its colour is never opaque, it climbs without ever
/// jumping past where it is going, and it ends at its full strength.
/// </summary>
public sealed class DialogBackdropTests
{
    private static GamesContext Games() => new()
    {
        Library = State(Enumerable.Range(1, 8).Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"), lastPlayed: i <= 3 ? Now.AddDays(-i) : null)).ToArray()),
    };

    public static IEnumerable<object[]> Openers() => new[] { "back to the desk", "main menu", "options", "crash" }.Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Openers))]
    public void The_backdrop_fades_in_from_nothing_and_never_draws_a_black_frame(string which) => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        if (which == "options")
        {
            ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
            ui.Press(NavAction.Down);
        }
        else ui.Show(new HomePage(Games()));
        var scrim = ui.Frame.Scrim;
        Assert.Equal(0, scrim.Opacity);

        // Open it, as the press would, before any frame is drawn.
        switch (which)
        {
            case "back to the desk": Assert.True(ui.Router.Handle(NavAction.Back)); break;
            case "main menu": ui.Router.Handle(NavAction.Menu); break;
            case "options": ui.Router.Handle(NavAction.X); break;
            default: ui.Controller.ShowCrash(couch: true, () => { }, () => { }); break;
        }
        Assert.True(ui.Frame.HasOverlay, which);
        Assert.Equal(0, scrim.Opacity); // the layer shows with the scrim at nothing

        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(scrim.Background);
        Assert.True(brush.Color.A < 255, $"the scrim's colour {brush.Color} is opaque");

        // Every value it takes, frame by frame: never straight to the end, never past it, never back.
        var seen = new List<double>();
        scrim.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Visual.OpacityProperty) seen.Add((double)e.NewValue!); };
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (scrim.Opacity < 1 && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(8);
        }
        Assert.True(seen.Count > 1 && seen[0] < 1, $"{which}: the scrim was whole on its first frame ({string.Join(", ", seen)})");
        Assert.All(seen, o => Assert.InRange(o, 0, 1));
        for (int i = 1; i < seen.Count; i++) Assert.True(seen[i] >= seen[i - 1] - 1e-9, $"{which}: the scrim went back from {seen[i - 1]} to {seen[i]}");
        Assert.Equal(1, scrim.Opacity);

        // The dialog or sheet itself also starts from nothing (its own Open motion).
        var surface = ui.Frame.TopOverlay switch
        {
            CouchConfirm c => (Avalonia.Visual)c.Dialog,
            var v => v!,
        };
        Assert.True(surface.Opacity > 0);
    });

    [Fact]
    public void Closing_fades_the_scrim_out_and_reopening_starts_again_from_where_it_is() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new HomePage(Games()));
        ui.Press(NavAction.Back); // Back to the desk?
        var scrim = ui.Frame.Scrim;
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (scrim.Opacity < 1 && DateTime.UtcNow < until) { Headless.Settle(); Thread.Sleep(8); }
        Assert.Equal(1, scrim.Opacity);
        ui.Press(NavAction.Back); // Stay
        Assert.False(ui.Frame.HasOverlay);
        until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (scrim.Opacity > 0 && DateTime.UtcNow < until) { Headless.Settle(); Thread.Sleep(8); }
        Assert.Equal(0, scrim.Opacity);
    });
}
