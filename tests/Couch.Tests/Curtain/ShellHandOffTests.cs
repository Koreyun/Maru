using Couch.Core.Curtain;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Tests.Curtain;

/// <summary>
/// The Maru shell as the frontend: the loading screen hands over to it. The sequence is loading screen -> shell -> game -> shell, and at no point may the
/// desktop or a desk app be uncovered on the TV.
/// </summary>
public class ShellHandOffTests
{
    private const int W = 3840, H = 2160;
    private const nint Self = 1;
    private const int MyPid = 100, ShellPid = 210, GamePid = 300, DeskPid = 50, ExplorerPid = 40;
    private const nint ShellWin = 21, ShellSplash = 22, GameWin = 30, DeskWin = 5, DesktopWin = 4;

    private readonly CurtainDirectorTests.FakeWindows _w = new();
    private readonly List<string> _log = [];
    private readonly List<string> _flashes = [];

    public ShellHandOffTests()
    {
        _w.Process(ExplorerPid, "explorer");
        _w.Process(DeskPid, "firefox");
        _w.Process(ShellPid, FrontendChoice.ShellProcess);
        _w.Process(GamePid, "hollow_knight");
        _w.Window(DesktopWin, ExplorerPid, "Progman", new(0, 0, W, H));
        _w.Window(DeskWin, DeskPid, "MozillaWindowClass", new(0, 0, 1280, 720));
    }

    private CurtainDirector Director()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds);
        // The shell was started by couch mode, so it is not one of the desk's programs.
        return new CurtainDirector(_w, o, Self, MyPid, [ExplorerPid, DeskPid], _log.Add);
    }

    /// <summary>One tick of the loading screen; notes any moment the desktop or a desk app would show uncovered.</summary>
    private void Tick(CurtainDirector d, double t)
    {
        d.Update(t, W, H);
        if (d.Mode == 3 && d.PendingTopmost != 0) d.ApplyTopmost(); // the window does this only once it is behind the frontend
        nint fg = _w.Foreground;
        bool deskShowing = fg is DesktopWin or DeskWin;
        if (deskShowing && d.Mode is 0 or 3) _flashes.Add($"t={t}: {d.Describe(fg)} uncovered (mode {d.Mode})");
    }

    [Fact]
    public void The_loading_screen_follows_the_maru_shell_process()
    {
        Assert.Equal(FrontendChoice.ShellProcess, FrontendChoice.CurtainWatchProcess(TestPc.Settings));
        Assert.Equal("", FrontendChoice.CurtainWatchProcess(TestPc.After(new CouchSettings { Frontend = "none" })));
        // No tracking when the desk does not follow the frontend closing.
        Assert.Equal("", FrontendChoice.CurtainWatchProcess(TestPc.After(new CouchSettings { RestoreDeskWhenFrontendCloses = false })));
    }

    [Fact]
    public void Curtain_then_shell_then_game_then_shell_never_shows_the_desktop()
    {
        var d = Director();

        // 1. Couch mode starts: the shell's process is found (FrontendPid) while its window is
        //    still opening. A part-screen window of the shell keeps everything covered.
        d.FrontendPid = ShellPid;
        _w.Window(ShellSplash, ShellPid, "Avalonia-Window", new(1000, 600, 2800, 1500));
        _w.Foreground = ShellSplash;
        Tick(d, 0);
        Assert.Equal(1, d.Mode);
        _w.Foreground = DesktopWin; // Windows briefly activates the desktop in between
        Tick(d, 0.3);
        Assert.Equal(1, d.Mode);

        // 2. ShowYourself: the shell is full screen and in front. The loading screen slips
        //    behind it, and only then puts it on top.
        _w.Close(ShellSplash);
        _w.Window(ShellWin, ShellPid, "Avalonia-Window", new(0, 0, W, H));
        _w.Foreground = ShellWin;
        Tick(d, 1.0);
        Assert.Equal(1, d.Mode); // a moment longer while the shell settles
        Tick(d, 1.7);
        Assert.Equal(3, d.Mode);
        Assert.Equal(ShellWin, d.UnderWindow);
        Assert.Contains((ShellWin, true), _w.Topmost);

        // 3. Play: the shell steps aside (hides) before the game has a window. The desktop is
        //    what Windows shows next, and it stays covered.
        _w.Hide(ShellWin);
        _w.Foreground = DesktopWin;
        for (double t = 2; t < 6; t += 0.5) Tick(d, t);
        Assert.Equal(1, d.Mode);
        Assert.Equal("LOADING", d.AutoText);

        // 4. The game is full screen: it stays covered a moment so it has drawn (GameSettleSeconds),
        //    then the loading screen waits behind it, the shell is no longer on top, and nothing
        //    is pulled over the starting game.
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        Tick(d, 7);
        Assert.Equal(1, d.Mode);
        Tick(d, 7 + CurtainOptions.DefaultGameSettleSeconds);
        Assert.Equal(3, d.Mode);
        Assert.Equal(GameWin, d.UnderWindow);
        Assert.Contains((ShellWin, false), _w.Topmost);

        // 5. The game closes; Windows activates a desk app. Covered at once.
        _w.Close(GameWin);
        _w.Foreground = DeskWin;
        for (double t = 30; t < 40; t += 0.5) Tick(d, t);
        Assert.Equal(1, d.Mode);
        Assert.DoesNotContain(ShellWin, _w.BroughtForward); // hidden: it comes back by itself
        Assert.Empty(_w.Restored);                           // never forced back early

        // 6. The shell returns (its own ReturnAfterGame, once the game's processes ended).
        _w.Show(ShellWin);
        _w.Foreground = ShellWin;
        Tick(d, 40.2);
        Assert.Equal(1, d.Mode); // still covered while the shell's restore happens out of sight
        Tick(d, 41);
        Assert.Equal(3, d.Mode);
        Assert.Equal(ShellWin, d.UnderWindow);

        Assert.Empty(_flashes);
    }

    [Fact]
    public void A_desk_app_coming_forward_over_the_shell_is_covered()
    {
        var d = Director();
        d.FrontendPid = ShellPid;
        _w.Window(ShellWin, ShellPid, "Avalonia-Window", new(0, 0, W, H));
        _w.Foreground = ShellWin;
        Tick(d, 0);
        _w.Foreground = DeskWin;
        Tick(d, 1);
        Assert.Equal(1, d.Mode);
        Assert.Empty(_flashes);
    }

    [Fact]
    public void Without_the_shell_process_the_loading_screen_does_not_cover_by_itself()
    {
        // FrontendPid stays 0 when no process of the watched name runs (the Checker's search):
        // the prototype's rule, unchanged. The requested screen (splash.on) covers instead.
        var d = Director();
        _w.Foreground = DesktopWin;
        d.Update(0, W, H);
        Assert.Equal(0, d.Mode);
    }
}
