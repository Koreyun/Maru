using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Couch.Core.Install;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// The "Updates" part of the settings screens (the TV's Settings > Advanced and the desk's
/// settings window), without Avalonia: what to show and which buttons work. The work itself is
/// maru-agent's (`update check|apply --json`), which holds the rules: nothing without an update
/// source, never a build folder, never during a couch session.
/// </summary>
public sealed class UpdatesModel(Func<UpdateStep, Task<UpdateReport>> run, string currentVersion = "")
{
    public const string CheckLabel = "Check for updates";
    public const string ApplyLabel = "Install and restart";
    public const string CheckingText = "Checking for updates…";
    public const string InstallingText = "Getting the update ready…";
    public const string UpToDateText = $"{Couch.Core.Brand.AppName} is up to date";
    public const string NotCheckedText = $"Choose {CheckLabel} to look for a newer version.";

    /// <summary>Install and restart on the TV: what happens next, while the agent takes over.</summary>
    public static string FromTvText(string? version) =>
        $"Installing {Couch.Core.Brand.AppName}{(version is { Length: > 0 } ? " " + version : "")}. The screen goes to the desk for a moment and comes back here on the new version.";

    public UpdateReport? Last { get; private set; }

    public bool Busy { get; private set; }

    private UpdateStep _running;

    /// <summary>The running version: from the last answer, else the program's own.</summary>
    public string Current => Last?.Current is { Length: > 0 } c ? c : currentVersion;

    /// <summary>
    /// "Version 0.1.0" (or nothing when unknown, or when the headline already names this version:
    /// "Update available: 0.1.0 → 0.1.1" said it once; a second line with it was noise).
    /// </summary>
    public string CurrentLine => Current.Length == 0 || HeadlineNamesVersions ? "" : "Version " + Current + (UpdateRules.IsTestVersion(Current) ? ", a test version" : "");

    private bool HeadlineNamesVersions => !Busy && Last?.State is UpdateState.Available or UpdateState.Downloaded;

    /// <summary>
    /// The one line that says where things stand: "Maru is up to date", "Update available:
    /// 0.1.0 → 0.1.1", or the answer's own sentence (couch mode, not installed, no source, a failure).
    /// </summary>
    public string Headline => Busy ? (_running == UpdateStep.Apply ? InstallingText : CheckingText) : Last?.State switch
    {
        null => NotCheckedText,
        UpdateState.UpToDate => UpToDateText,
        UpdateState.Available or UpdateState.Downloaded => $"Update available: {(Current.Length > 0 ? Current : "this version")} → {Last.Available}",
        _ => Last.Message,
    };

    /// <summary>
    /// Under the headline: the answer's sentence when the headline does not already say it. "Maru
    /// 0.1.1 is available." under "Update available: 0.1.0 → 0.1.1", or "is up to date." under "is up
    /// to date", said the same thing twice.
    /// </summary>
    public string Message => Last is null || Busy || Headline == Last.Message || Last.State is UpdateState.Available or UpdateState.UpToDate ? "" : Last.Message;

    /// <summary>For the log and older screens: "Installed 0.1.0 · Available 0.1.1".</summary>
    public string VersionLine => Last?.VersionLine ?? NotCheckedText;

    public bool CanCheck => !Busy;

    public bool CanApply => !Busy && Last?.CanApply == true;

    /// <summary>Applying: Maru is about to close; the window should step aside.</summary>
    public bool Closing => Last?.State == UpdateState.Applying;

    public event Action? Changed;

    /// <summary>
    /// The update source or Get test versions early changed: the last answer was for the old choice,
    /// so it goes, and so does a check still on its way. An install already started carries on.
    /// </summary>
    public void Forget()
    {
        if (Busy && _running == UpdateStep.Apply) return;
        if (Busy) _stale = true;
        if (Last is null) return;
        Last = null;
        Changed?.Invoke();
    }

    private bool _stale;

    public Task Check() => Do(UpdateStep.Check);

    public Task Apply() => Do(UpdateStep.Apply);

    private async Task Do(UpdateStep step)
    {
        if (Busy) return;
        Busy = true;
        _running = step;
        Changed?.Invoke();
        try { Last = await run(step); }
        catch (Exception ex)
        {
            Couch.Shell.Host.ShellHost.Current?.Log.Warning("{Line:l}", $"updates: {step} failed: {ex.GetType().Name}: {ex.Message}");
            Last = new UpdateReport(UpdateState.Failed, Last?.Current ?? "", null, "The update did not work. " + Couch.Core.Support.PlainWords.Why(ex));
        }
        finally
        {
            if (_stale) Last = null;
            _stale = false;
            Busy = false;
            Changed?.Invoke();
        }
    }
}

/// <summary>Runs maru-agent's update commands for the settings screens (found by AgentLocator).</summary>
public static class AgentUpdates
{
    /// <summary>How long a step may take: installing downloads the whole new version first, over any connection.</summary>
    public static TimeSpan Limit(UpdateStep step) => step == UpdateStep.Apply ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10);

    public const string MissingText = $"The part of {Couch.Core.Brand.AppName} that installs updates was not found next to this program, so updates cannot be checked.";

    public const string TooLongText = "Checking for updates took too long. Try again later.";
    public const string ApplyTooLongText = "Getting the new version took too long. Try again later.";

    /// <summary>Which window asks: opened again on the new version after Install and restart.</summary>
    public const string FromShell = "shell", FromSettingsWindow = "settings-window";

    public static async Task<UpdateReport> Run(UpdateStep step, string reopen = FromShell)
    {
        string? agent = AgentLocator.Find();
        if (agent is null) return new UpdateReport(UpdateState.Failed, "", null, MissingText);
        var start = new ProcessStartInfo(agent)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("update");
        start.ArgumentList.Add(step == UpdateStep.Apply ? "apply" : "check");
        start.ArgumentList.Add("--json");
        if (step == UpdateStep.Apply)
        {
            start.ArgumentList.Add("--reopen");
            start.ArgumentList.Add(reopen);
        }
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        var exited = p.WaitForExitAsync();
        if (await Task.WhenAny(exited, Task.Delay(Limit(step))) != exited)
        {
            try { p.Kill(); } catch { }
            return new UpdateReport(UpdateState.Failed, "", null, step == UpdateStep.Apply ? ApplyTooLongText : TooLongText);
        }
        return UpdateReport.Parse(await output + "\n" + await errors);
    }
}

/// <summary>The section's controls on the TV, shown under the Advanced settings once an update source is set.</summary>
public static class UpdatesSection
{
    public static Control Build(UpdatesModel model, Action closeShell)
    {
        var version = Ui.Text(model.CurrentLine, "caption secondary");
        var headline = Ui.Text(model.Headline, "body");
        var message = Ui.Text(model.Message, "caption secondary");
        message.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var check = new CouchButton { Content = UpdatesModel.CheckLabel };
        var apply = new CouchButton { Content = UpdatesModel.ApplyLabel };
        void Refresh()
        {
            version.Text = model.CurrentLine;
            headline.Text = model.Headline;
            message.Text = model.Message;
            // An empty line still takes its share of the stack's spacing: hide it instead.
            version.IsVisible = version.Text.Length > 0;
            message.IsVisible = message.Text.Length > 0;
            // While it works both stay as they were (the model ignores a press then): switched off under
            // the cursor, the next press started at the top of the page.
            if (!model.Busy)
            {
                bool onApply = apply.IsFocused;
                apply.IsEnabled = model.CanApply;
                if (onApply && !apply.IsEnabled) check.Focus(Avalonia.Input.NavigationMethod.Directional);
            }
            if (model.Closing) closeShell();
        }
        model.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        check.Click += async (_, _) => await model.Check();
        apply.Click += async (_, _) => await model.Apply();
        apply.IsEnabled = model.Last?.CanApply == true;
        Refresh();
        return new StackPanel
        {
            Spacing = T.Space.S,
            Margin = new Thickness(T.Space.L, T.Space.L, 0, 0), // in line with the rows' words
            Children =
            {
                Couch.Shell.Host.PageParts.RowTitle("Updates"),
                version,
                headline,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = T.Space.L, Children = { check, apply } },
                message,
            },
        };
    }
}
