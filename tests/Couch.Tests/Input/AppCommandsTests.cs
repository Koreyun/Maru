using Couch.Core.Input;

namespace Couch.Tests.Input;

public class AppCommandsTests
{
    // lParam = MAKELPARAM(keys, cmd | device): FAPPCOMMAND_KEY = 0, FAPPCOMMAND_MOUSE = 0x8000, FAPPCOMMAND_OEM = 0x1000.
    private static long LParam(int command, int device = 0) => (long)(command | device) << 16;

    [Theory]
    [InlineData(AppCommands.BrowserSearch)]
    [InlineData(AppCommands.BrowserHome)]
    [InlineData(AppCommands.BrowserBackward)]
    public void The_browser_keys_the_shell_uses_never_reach_Windows(int command)
    {
        // TV checks 2026-11-19: Y (Browser Search) in the player opened Windows Search on the TV.
        Assert.True(AppCommands.Keep(AppCommands.WmAppCommand, LParam(command)));
        Assert.True(AppCommands.Keep(AppCommands.WmAppCommand, LParam(command, 0x1000)));
        Assert.Equal(command, AppCommands.Command(LParam(command, 0x8000)));
    }

    [Theory]
    [InlineData(8)]   // APPCOMMAND_VOLUME_MUTE: Windows' own volume keys stay Windows'
    [InlineData(10)]  // APPCOMMAND_VOLUME_UP
    [InlineData(14)]  // APPCOMMAND_MEDIA_PLAY_PAUSE
    [InlineData(2)]   // APPCOMMAND_BROWSER_FORWARD: not a shell button
    public void Other_commands_are_left_to_Windows(int command) =>
        Assert.False(AppCommands.Keep(AppCommands.WmAppCommand, LParam(command)));

    [Fact]
    public void Only_WM_APPCOMMAND_is_looked_at() =>
        Assert.False(AppCommands.Keep(0x0100, LParam(AppCommands.BrowserSearch)));
}
