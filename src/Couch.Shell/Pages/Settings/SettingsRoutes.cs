using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Platform.Windows;
using Couch.Shell.Host;
using Couch.Shell.Pages.Setup;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// Registers the settings screen ("settings"), first-run setup ("setup") and the error screens
/// ("error", with a CouchErrorKind or CouchError as the argument), all over the real
/// settings.json in %LOCALAPPDATA%\Maru.
/// </summary>
public static class SettingsRoutes
{
    private static readonly ConditionalWeakTable<ShellHost, SettingsContext> Contexts = new();
    private static readonly System.Net.Http.HttpClient KeyTestHttp = new();

    /// <summary>For the video player's download (about 30 MB): a generous timeout, Maru's own name to GitHub.</summary>
    private static readonly System.Net.Http.HttpClient InstallHttp = new() { Timeout = TimeSpan.FromMinutes(10), DefaultRequestHeaders = { { "User-Agent", Couch.Core.Brand.AppName } } };


    public static void Register(ShellRoutes routes) => routes
        .Add(ShellRoutes.Settings, (host, arg) =>
        {
            // A SettingGroup argument opens that group ("No media folders yet" opens Films and shows).
            var page = new SettingsPage(For(host));
            if (arg is SettingGroup group) page.ShowGroup(group);
            return page;
        })
        .Add(ShellRoutes.Setup, (host, _) => new SetupPage(For(host)))
        .Add(ShellRoutes.About, (host, _) => new AboutPage(For(host).Store.Load(), AboutInfo.KeysOnThisPc()))
        .Add(ShellRoutes.ApiKeys, (host, _) => new ApiKeysPage(For(host),
            new ApiKeysViewModel(ApiKeyAccess.Store(), ApiKeyAccess.UserSecrets(), new HttpApiKeyTester(KeyTestHttp), host.Log)))
        .Add(ShellRoutes.Error, (host, arg) => arg switch
        {
            CouchError e => new Errors.ErrorPage(For(host), e),
            CouchErrorKind k => For(host).ErrorPage(k),
            _ => For(host).ErrorPage(CouchErrorKind.AgentNotRunning),
        });

    /// <summary>
    /// Maru.exe --setup: setup in an ordinary window on the desk (the tray's Set up Maru…, the
    /// desk settings window's Set up again). The shell's own steps, with mouse and keyboard;
    /// no link to the agent; the window closes when setup is left or saved.
    /// </summary>
    public static bool IsSetupWindow(IReadOnlyList<string> args) =>
        args.Contains(Couch.Core.Setup.SetupGate.ShellSwitch, StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string> Args => Environment.GetCommandLineArgs();

    /// <summary>
    /// Opens setup over the home screen when this PC is not set up yet (FirstRun: no setup.json,
    /// and not an install that already worked), or at once in the setup window. Call once after
    /// the home page is shown.
    /// </summary>
    public static void OfferFirstRun(ShellHost host)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        if (IsSetupWindow(Args))
        {
            host.Log.Line("setup: opened in a window on the desk (--setup)" + (SimulatedSetupProbe.FromArgs(Args) is { } sim ? $"; reading a simulated PC ({(sim.NewPc ? "new" : "owner")}), not this one" : ""));
            host.Navigate(ShellRoutes.Setup);
            return;
        }
        var paths = WindowsAppPaths.Create();
        var check = FirstRunFor(new PhysicalFileSystem(), paths, For(host).Probe()).Check();
        if (check.Done) return;
        host.Log.Line("setup: not set up yet (no setup.json, and nothing shows an earlier working setup); opening first-run setup");
        host.Navigate(ShellRoutes.Setup);
    }

    /// <summary>FirstRun over these files, with the screens the probe reads (read only).</summary>
    public static Couch.Core.Setup.FirstRun FirstRunFor(IFileSystem files, IAppPaths paths, ISetupProbe probe) =>
        new(files, paths, () => probe.ReadDisplays().Monitors.Select(m => m.ShortId).Where(id => id.Length > 0).ToArray());

    private static Func<Couch.Core.Install.UpdateStep, System.Threading.Tasks.Task<Couch.Core.Install.UpdateReport>> UpdatesForShell(ShellHost host) => async step =>
    {
        host.Log.Line($"update: settings screen asked maru-agent to {step.ToString().ToLowerInvariant()}");
        var report = await AgentUpdates.Run(step);
        host.Log.Line($"update: {report.State}: {report.Message}");
        // On the TV: downloaded, and it waits for the desk. The agent takes it from here: to the desk
        // for a moment, the update, and back to the TV (Couch.Core.Install.CouchAfterUpdate).
        if (step == Couch.Core.Install.UpdateStep.Apply && report.State == Couch.Core.Install.UpdateState.WaitingForDesk)
        {
            bool sent = await host.SendToAgent(new Couch.Core.Ipc.UpdateFromCouch());
            host.Log.Line($"update: the agent {(sent ? "was asked to install it from the TV" : "could not be asked; it waits for the desk")}");
            if (sent) return report with { Message = UpdatesModel.FromTvText(report.Available) };
        }
        return report;
    };

    /// <summary>Setup is still to do (Couch.Core.Setup.FirstRun). settings.json alone no longer counts.</summary>
    public static bool IsFirstRun(IFileSystem files, IAppPaths paths, ISetupProbe? probe = null) =>
        FirstRunFor(files, paths, probe ?? new EmptySetupProbe()).IsNeeded();

    public static SettingsContext For(ShellHost host) => Contexts.GetValue(host, Create);

    private static SettingsContext Create(ShellHost host)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return new SettingsContext { Store = new MemorySettingsStore(), Push = host.Frame.Push, Pop = host.Frame.GoBack, Log = host.Log, Confirm = (t, b, c, a) => host.Frame.Ask(t, b, c, a) };
        var paths = WindowsAppPaths.Create();
        // The RTX rows show only with an NVIDIA RTX card (and when the card could not be read).
        try { SettingsEnvironment.Current = SettingsEnvironment.Current with { HasRtxGpu = Couch.Shell.Host.ShellSound.Gpu(host.Log)?.IsNvidiaRtx }; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { host.Log.Line($"settings: the graphics card could not be read ({ex.Message}); the RTX settings show"); }
        var addresses = WindowsSetupProbe.Store(paths);
        var simulated = SimulatedSetupProbe.FromArgs(Args);
        bool setupWindow = IsSetupWindow(Args);
        var logs = new SendLogsService(paths, host.Log, () => addresses.Read().Address,
            file => { if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) Couch.Platform.Windows.Desktop.WindowsExplorer.ShowInFolder(file); },
            () => new Couch.Tv.WebOs.WebOsPairingStore(new PhysicalFileSystem(), System.IO.Path.Combine(paths.DataDirectory, "lg-tv.json")).Read() is { } lg ? (lg.Address, lg.Mac) : null,
            onTv: () => host.ArtWhere().InCouch);
        return new SettingsContext
        {
            Store = new FileSettingsStore(new PhysicalFileSystem(), paths),
            Push = host.Frame.Push,
            Pop = host.Frame.GoBack,
            Toast = host.Frame.ShowToast,
            Confirm = (t, b, c, a) => host.Frame.Ask(t, b, c, a),
            OpenSetup = () => host.Navigate(ShellRoutes.Setup),
            LeaveSetup = setupWindow ? () => { host.Log.Line("setup: the setup window closes"); host.Window.Close(); } : null,
            MarkSetupDone = () =>
            {
                var run = new Couch.Core.Setup.FirstRun(new PhysicalFileSystem(), paths);
                var mark = run.MarkDone(AboutInfo.Version(), DateTime.UtcNow);
                return $"setup: done ({Couch.Core.Setup.FirstRun.Describe(mark)}); wrote {run.MarkFile}; couch mode can start now";
            },
            // A simulated PC's setup never changes what this one starts.
            Autostart = simulated is not null ? null : Couch.Platform.Windows.Install.WindowsStartupEntries.ForInstalled(host.Log),
            OpenSettings = () => host.Navigate(ShellRoutes.Settings),
            OpenAbout = () => host.Navigate(ShellRoutes.About),
            OpenApiKeys = () => host.Navigate(ShellRoutes.ApiKeys),
            OpenStats = setupWindow ? null : () => host.Navigate(ShellRoutes.Stats),
            OpenPlex = setupWindow ? null : () => host.Navigate(Plex.PlexRoute.SignInKey),
            OpenSpotify = setupWindow ? null : () => host.Navigate(Music.MusicRoute.SignInKey),
            SendLogs = logs.Run,
            Probe = () => (ISetupProbe?)simulated ?? (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? new WindowsSetupProbe(paths) : new EmptySetupProbe()),
            SaveTvAddress = address =>
            {
                string saved = addresses.Save(address);
                host.Log.Line($"setup: TV address saved to {paths.DataDirectory}\\tv-address.txt");
                return saved;
            },
            TvWakeCommand = Couch.Tv.AndroidTv.AndroidTvCommands.WakeAndShowPc,
            // Only the person's own press of Pair reaches the TV; a simulated PC never does.
            PairLgTv = simulated is not null ? null : (address, say) =>
                new Couch.Tv.WebOs.WebOsPairer(new Couch.Tv.WebOs.WebOsNetwork(), WindowsSetupProbe.LgStore(paths), host.Log).PairAsync(address, say),
            // Only made when the person chooses the download in setup; a simulated PC never downloads.
            AdbDownloader = () => simulated is not null ? null : new Couch.Platform.Windows.Tools.WindowsAdbDownloader(paths.DataDirectory, host.Log),
            Surround = () => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? new Couch.Platform.Windows.Audio.Surround.WindowsSurroundSessions(host.Log) : null,
            // Only made when the person chooses Install; the download goes to the data folder's mpv folder.
            VideoPlayerInstaller = () => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && Couch.Platform.Windows.Install.TarArchiveExtractor.IsAvailable
                ? new Couch.Core.Install.VideoPlayerInstaller(InstallHttp, new Couch.Platform.Windows.Install.TarArchiveExtractor(),
                    Couch.Core.Support.VideoPlayerGuide.Folder(WindowsAppPaths.LocalRoot()), host.Log)
                : null,


            Updates = UpdatesForShell(host),
            // The phone remote: codes from the agent; never from the setup window.
            PhoneRemote = setupWindow ? PhoneRemoteService.Offline
                : new AgentPhoneRemote(host, new Couch.Core.Remote.PairedPhones(new PhysicalFileSystem(), System.IO.Path.Combine(paths.DataDirectory, Couch.Core.Remote.PairedPhones.FileName))),
            CloseForUpdate = () =>
            {
                host.Log.Line("update: the updater is applying a new version; closing the shell");
                (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            },
            Log = host.Log,
        };
    }
}
