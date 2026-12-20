using Avalonia;
using System;

namespace Couch.Shell;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        Host.ShellStartup.Mark("main");
        // The graphics card's driver wakes on a worker while the settings are read and Avalonia is
        // set up (setting ShellWarmGpuAtStart, read alone from settings.json: loading all the
        // settings first would take most of the head start): its first device took about 300 ms
        // of the interface thread's start.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && WarmGpuSetting())
        {
            Couch.Platform.Windows.Displays.GpuWarmUp.Start((took, made) =>
            {
                GpuWarmUpResult = (took, made);
                Host.ShellStartup.Mark(GpuWarmedMark);
            });
            GpuWarmUpOn = true;
        }
        // An installed copy never keeps current\ as its working folder: games and launchers it starts
        // without a folder of their own would hold it, and an update could not swap it (Core WorkingFolder).
        try
        {
            if (Couch.Core.Install.WorkingFolder.MoveTo(Environment.CurrentDirectory, AppContext.BaseDirectory, Environment.SystemDirectory, System.IO.File.Exists) is { } to)
                Environment.CurrentDirectory = to;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        // Desk safety: a crash anywhere writes a report and tells the
        // agent; on the interface thread it shows the crash screen instead (App, Host.ShellCrashHandler).
        Host.ShellCrashHandler.InstallProcessHandlers();
        // One full-screen shell at a time (A-10, Core ShellInstance): a second start brings the
        // running one to the front and ends here. The desk windows, captures and profiles are exempt.
        if (!Couch.Core.Session.ShellInstance.IsExempt(args) && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            Instance = Couch.Platform.Windows.Session.ShellInstanceGuard.Claim(Couch.Core.TestInstance.Name, TimeSpan.Zero);
            if (Instance is null)
            {
                Host.ShellCrashHandler.LogAlone(Couch.Core.Session.ShellInstance.AlreadyRunningLine);
                return 0;
            }
        }
        try
        {
            // The navigation profile reads Avalonia's own layout, render and composition times
            // (its "Avalonia.Diagnostic.Meter"), which Avalonia only measures when asked to.
            if (System.Array.IndexOf(args, Capture.NavProfile.Argument) >= 0)
                System.AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true);
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) Instance?.Dispose();
        }
    }

    /// <summary>This full-screen shell's hold on being the only one (null for the exempt modes). Released before a crashed shell starts itself again.</summary>
    internal static Couch.Platform.Windows.Session.ShellInstanceGuard? Instance { get; private set; }

    /// <summary>
    /// The renderer's options: its picture memory on the graphics card comes from the setting
    /// ShellGpuPictureMemoryMb (Core RenderBudget), read once here because Avalonia takes it at start.
    /// </summary>
    internal static readonly SkiaOptions Skia = new() { MaxGpuResourceSizeBytes = Couch.Core.Design.RenderBudget.BytesFor(PictureMemorySetting()) ?? Couch.Core.Design.RenderBudget.AvaloniaDefaultBytes };

    /// <summary>The setting, or its default when settings.json cannot be read (the shell's log says which, ShellHost).</summary>
    internal static int PictureMemorySetting() => StartSettings().ShellGpuPictureMemoryMb;

    /// <summary>ShellWarmGpuAtStart, peeked from settings.json (Core SettingsPeek agrees with the loader); on when it cannot be read.</summary>
    private static bool WarmGpuSetting()
    {
        bool fallback = new Couch.Core.Settings.CouchSettings().ShellWarmGpuAtStart;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return fallback;
        try
        {
            return Couch.Core.Settings.SettingsPeek.Bool(System.IO.File.ReadAllText, Couch.Platform.Windows.WindowsAppPaths.Create().SettingsFile,
                nameof(Couch.Core.Settings.CouchSettings.ShellWarmGpuAtStart), fallback);
        }
        catch (Exception) { return fallback; }
    }

    /// <summary>The startup mark set when the graphics card's driver is awake (GpuWarmUp).</summary>
    internal const string GpuWarmedMark = "graphics card awake";

    /// <summary>Whether the graphics card was woken early (ShellWarmGpuAtStart), for the log.</summary>
    internal static bool GpuWarmUpOn { get; private set; }

    /// <summary>How long waking the graphics card took on its worker and whether a device was made; null until done or when off.</summary>
    internal static (TimeSpan Took, bool Made)? GpuWarmUpResult { get; private set; }

    private static Couch.Core.Settings.CouchSettings? _startSettings;

    /// <summary>
    /// The settings the start reads before the log is open (the renderer's picture memory, waking
    /// the graphics card), read once; the defaults when settings.json cannot be read.
    /// </summary>
    internal static Couch.Core.Settings.CouchSettings StartSettings()
    {
        if (_startSettings is { } known) return known;
        Couch.Core.Settings.CouchSettings read;
        try
        {
            read = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
                ? new Couch.Core.Settings.SettingsLoader(new Couch.Core.IO.PhysicalFileSystem(), Couch.Platform.Windows.WindowsAppPaths.Create()).Load().Settings
                : new Couch.Core.Settings.CouchSettings();
        }
        catch (Exception)
        {
            // The defaults; settings are read again (and any problem logged) once the shell is up.
            read = new Couch.Core.Settings.CouchSettings();
        }
        return _startSettings = read;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            // Wanted Sans, the shell's typeface. Inter stays registered for the agent's curtain and mpv.
            .ConfigureFonts(Couch.Shell.Design.CouchFonts.Register)
            .With(Skia)
            .LogToTrace();
}
