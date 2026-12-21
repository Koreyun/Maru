using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Couch.Shell.Host;

namespace Couch.Tests.Shell;

public class ShellLifetimeTests
{
    [Fact]
    public void The_shell_ends_with_its_main_window_not_with_the_last_window_like_2026_11_19_00_35_27()
    {
        // The quick menu, once shown during a game, is a hidden window that never closes: with
        // OnLastWindowClose the agent's close left the shell running until it was ended 5 s later.
        using var desktop = new ClassicDesktopStyleApplicationLifetime();
        Assert.Equal(ShutdownMode.OnLastWindowClose, desktop.ShutdownMode);
        ShellHost.EndsWithTheMainWindow(desktop);
        Assert.Equal(ShutdownMode.OnMainWindowClose, desktop.ShutdownMode);
    }
}
