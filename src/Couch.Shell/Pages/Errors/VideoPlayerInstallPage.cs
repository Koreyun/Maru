using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.Install;
using Couch.Core.Logging;
using Couch.Core.Support;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Errors;

public enum InstallPageState { Ready, Working, Installed, Failed, ByHandOnly }

/// <summary>
/// What the install page shows and does, without a window: one explicit Install (never on its
/// own), progress while the download runs, Stop, and what happened. A failure offers Try again
/// and the steps by hand (<see cref="VideoPlayerGuide.Steps"/>).
/// </summary>
public sealed class VideoPlayerInstallViewModel(IVideoPlayerInstaller? installer, Serilog.ILogger log)
{
    private CancellationTokenSource? _cancel;

    public InstallPageState State { get; private set; } = installer is null ? InstallPageState.ByHandOnly : InstallPageState.Ready;

    /// <summary>The line under the header: what is happening or what happened.</summary>
    public string Status { get; private set; } = installer is null ? "" : "Ready to install.";

    /// <summary>0 to 1 while downloading; null when there is nothing to measure.</summary>
    public double? Fraction { get; private set; }

    public VideoPlayerInstallResult? Result { get; private set; }

    /// <summary>The main button's word for the state.</summary>
    public string ActionLabel => State switch
    {
        InstallPageState.Ready => VideoPlayerGuide.InstallLabel,
        InstallPageState.Working => "Stop",
        InstallPageState.Failed => "Try again",
        _ => "Done",
    };

    /// <summary>The steps by hand show after a failure, or where Maru cannot install.</summary>
    public bool ShowsSteps => State is InstallPageState.Failed or InstallPageState.ByHandOnly;

    public event Action? Changed;

    /// <summary>Install was chosen: downloads, checks and unpacks; the page follows <see cref="Changed"/>.</summary>
    public async Task InstallAsync()
    {
        if (installer is null || State == InstallPageState.Working) return;
        log.Line("video player install: the person chose Install");
        _cancel = new CancellationTokenSource();
        State = InstallPageState.Working;
        Status = "Downloading…";
        Fraction = 0;
        Changed?.Invoke();
        var progress = new Progress<VideoPlayerInstallProgress>(Report);
        VideoPlayerInstallResult r;
        try { r = await installer.InstallAsync(replaceExisting: Media.PlayerAvailability.FoundBroken, progress, _cancel.Token); }
        catch (OperationCanceledException) { r = new(VideoPlayerInstallOutcome.Cancelled, "The install was stopped. Nothing was changed."); }
        Result = r;
        if (r.Outcome == VideoPlayerInstallOutcome.Installed) Media.PlayerAvailability.FoundBroken = false;
        Fraction = null;
        State = r.Playable ? InstallPageState.Installed : r.Outcome == VideoPlayerInstallOutcome.Cancelled ? InstallPageState.Ready : InstallPageState.Failed;
        Status = r.Playable ? r.Message + " Films and shows can play now." : r.Message;
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (State != InstallPageState.Working) return;
        log.Line("video player install: the person chose Stop");
        _cancel?.Cancel();
    }

    private void Report(VideoPlayerInstallProgress p)
    {
        if (State != InstallPageState.Working) return;
        Fraction = p.Fraction;
        Status = p.Step switch
        {
            VideoPlayerInstallStep.Downloading => p.Total is > 0
                ? $"Downloading… {Megabytes(p.Received)} of {Megabytes(p.Total.Value)} MB"
                : "Downloading…",
            VideoPlayerInstallStep.Checking => "Checking the download…",
            _ => "Installing…",
        };
        Changed?.Invoke();
    }

    private static string Megabytes(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>
/// What "Install video player" opens: the page header, one line on what it is and its size,
/// Install (the person starts it; Maru never installs on its own), a progress line while it
/// downloads, then Done, which goes back past the error screen to where the film was chosen.
/// If it fails: what happened, Try again, and the three steps for doing it by hand at the PC.
/// No download names and no folders on screen.
/// </summary>
public sealed class VideoPlayerInstallPage : UserControl, IInitialFocus
{
    private readonly SettingsContext _ctx;
    private readonly Action _done;
    private readonly CouchButton _action = new();
    private readonly TextBlock _status = Ui.Text("", "body secondary");
    private readonly CouchProgressBar _bar = new() { Width = T.Size.TileWideWidth, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _steps = new() { Spacing = T.Space.M };

    /// <param name="done">After Done (installed): back past the error screen. Null: back one page.</param>
    public VideoPlayerInstallPage(SettingsContext ctx, Action? done = null)
    {
        _ctx = ctx;
        _done = done ?? (() => ctx.Pop());
        ViewModel = new VideoPlayerInstallViewModel(ctx.VideoPlayerInstaller(), ctx.Log);
        _action.Classes.Add("primary");
        _action.HorizontalAlignment = HorizontalAlignment.Left;
        _action.Click += (_, _) => Press();
        _status.TextWrapping = TextWrapping.Wrap;
        Grid.SetIsSharedSizeScope(_steps, true);

        var byHand = Host.PageParts.RowTitle(VideoPlayerGuide.ByHandTitle);
        byHand.Margin = new Avalonia.Thickness(0, T.Space.S, 0, 0); // clear of the sill under the button above
        _steps.Children.Add(byHand);
        foreach (var (step, i) in VideoPlayerGuide.Steps.Select((s, i) => (s, i)))
        {
            // The words hang clear of the number, as every numbered list (CouchNumberedStep).
            _steps.Children.Add(new CouchNumberedStep($"{i + 1}.", step));
        }

        var body = new StackPanel
        {
            Spacing = T.Space.Xl,
            Margin = EditorLayout.RowsMargin,
            Children = { _status, _bar, _action, _steps },
        };
        Content = EditorLayout.Wrap(VideoPlayerGuide.Title, VideoPlayerGuide.Text, Ui.Scroller(body, horizontal: false));
        Ui.KeepFocusInView(this);
        ViewModel.Changed += Render;
        Render();
    }

    public VideoPlayerInstallViewModel ViewModel { get; }

    public InputElement? InitialFocus => _action;

    private void Press()
    {
        switch (ViewModel.State)
        {
            case InstallPageState.Ready or InstallPageState.Failed: _ = ViewModel.InstallAsync(); break;
            case InstallPageState.Working: ViewModel.Stop(); break;
            case InstallPageState.Installed: _done(); break;
            default: _ctx.Pop(); break;
        }
    }

    private void Render()
    {
        _action.Content = ViewModel.ActionLabel;
        _status.Text = ViewModel.Status;
        _status.IsVisible = ViewModel.Status.Length > 0;
        _bar.IsVisible = ViewModel.State == InstallPageState.Working;
        _bar.Value = ViewModel.Fraction ?? 0;
        _steps.IsVisible = ViewModel.ShowsSteps;
    }
}
