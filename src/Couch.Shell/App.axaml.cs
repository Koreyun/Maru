using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Couch.Shell;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Host.ShellStartup.Mark("avalonia ready");
        // An exception on the interface thread: a crash report, the agent told, and the crash
        // screen while the shell can still draw (Host.ShellCrashHandler).
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) => e.Handled = Host.ShellCrashHandler.OnUiException(e.Exception);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // "--settings-window" opens the desk's settings window (Desk/DeskSettingsWindow, the tray's
            // Settings…); otherwise the full-screen shell (Host/ShellHost).
            bool handled = Desk.DeskSettingsLauncher.TryStart(desktop);
            if (!handled) Host.ShellHost.Start(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }
}