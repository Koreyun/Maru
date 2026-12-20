namespace Couch.Core.Input;

/// <summary>
/// The browser keys the shell reads as buttons (Couch.Shell Input/KeyMap: Browser Back = B,
/// Browser Search = Y, Browser Home = Guide) also reach Windows as WM_APPCOMMAND once the shell
/// has used the key. Left to Windows, Browser Search opens Windows Search over the film and
/// Browser Home opens the web browser, on the TV. The shell's
/// window answers these three itself, so Windows does nothing more with them.
/// </summary>
public static class AppCommands
{
    public const uint WmAppCommand = 0x0319;

    public const int BrowserBackward = 1;
    public const int BrowserSearch = 5;
    public const int BrowserHome = 7;

    /// <summary>The command in a WM_APPCOMMAND lParam (GET_APPCOMMAND_LPARAM: the high word without
    /// the device bits).</summary>
    public static int Command(long lParam) => (int)((lParam >> 16) & 0x0FFF);

    /// <summary>True when the shell's window keeps this WM_APPCOMMAND from Windows (a key the shell
    /// uses as a button).</summary>
    public static bool Keep(uint message, long lParam) =>
        message == WmAppCommand && Command(lParam) is BrowserBackward or BrowserSearch or BrowserHome;

    public static string Name(int command) => command switch
    {
        BrowserBackward => "Browser Back",
        BrowserSearch => "Browser Search",
        BrowserHome => "Browser Home",
        _ => "command " + command,
    };
}
