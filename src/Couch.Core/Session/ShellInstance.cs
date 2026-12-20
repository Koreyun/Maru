namespace Couch.Core.Session;

/// <summary>
/// One full-screen Maru.exe at a time. Open Maru in the tray, the
/// Start menu and couch mode can each start the shell; two full-screen shells would fight over
/// the TV. So the full-screen shell holds a named mutex (Brand.ShellMutex, with ".test" for a
/// test instance), and a second start sets Brand.ShellShowSignal, which brings the running shell
/// to the front, logs "already running" and exits.
///
/// Exempt (decided for 1.0): the modes that are not the full-screen shell and never meet the TV.
///   --settings-window  the desk's settings window: one at a time by its own signals (SettingsWindowSignal)
///   --setup            setup in a window on the desk: no agent link, beside a running shell is fine
///   --desk-test        a developer's window on the desk, no agent link
///   --gallery, --capture-*, --profile-nav, --profile-fixture, --measure, --measure-screensaver   drawing and measuring runs (offscreen or a test window; the fixture opens none)
/// Everything else (the plain shell, --silent, a test instance's --test-play) is guarded.
/// </summary>
public static class ShellInstance
{
    public static readonly IReadOnlyList<string> ExemptSwitches =
        ["--settings-window", "--setup", "--desk-test", "--desk-test-play", "--gallery", "--profile-nav", "--profile-fixture", "--measure", "--measure-screensaver"];

    public static bool IsExempt(IReadOnlyList<string> args) =>
        args.Any(a => ExemptSwitches.Contains(a, StringComparer.OrdinalIgnoreCase)
            || a.StartsWith("--capture", StringComparison.OrdinalIgnoreCase));

    public static string MutexName(string? instance) => TestInstance.Isolate(Brand.ShellMutex, instance);

    public static string SignalName(string? instance) => TestInstance.Isolate(Brand.ShellShowSignal, instance);

    /// <summary>Started held (ShellStartsDuringSwitch): get ready, but open the window only when the agent says the screens are switched.</summary>
    public const string WaitForScreensArg = "--wait-for-screens";

    /// <summary>
    /// A held shell opens its window by itself after this long, whatever happened to the switch.
    /// Longer than the slowest real start: the loading screen may take up to 8 s to show
    /// (CurtainProcess.WaitShown) and the switch 2 to 3 s more, and starts from Ondol took 8 to 9 s
    /// to reach the TV on 2026-11-19. At 10 s the window could open on the desk screen just before
    /// the switch and be left at the desk's size. Waiting longer costs nothing: the agent either
    /// sets the signal or closes the shell in its rollback.
    /// </summary>
    public static readonly TimeSpan HeldWindowLimit = TimeSpan.FromSeconds(20);

    public static string ScreensReadyName() => TestInstance.Isolate(Brand.ShellScreensReadySignal);

    public const string AlreadyRunningLine = "maru-shell: already running; asked it to come to the front, and this start ends";
}
