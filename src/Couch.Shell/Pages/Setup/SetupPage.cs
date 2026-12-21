using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Support;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Setup;

/// <summary>
/// First-run setup: the steps on the left, the current step on the right, Back and Next at
/// the bottom. Nothing is changed on the PC: screens, sound and controllers are only read,
/// the switch is a written preview, an Android TV's pairing too; an LG is paired only when Pair
/// is chosen. Only the last step saves settings.
/// Back (B) goes to the step before; on the first step it leaves.
/// </summary>
public sealed class SetupPage : UserControl, INavActionHandler, IInitialFocus, Couch.Shell.Host.IHidesHintBar
{
    private readonly SettingsContext _ctx;
    private readonly StackPanel _stepList = new() { Spacing = T.Space.M };
    private readonly TextBlock _title = Ui.Text("", "title");
    private readonly TextBlock _eyebrow = Ui.Text("", "label secondary");
    private readonly CouchIllustration _picture = new();
    private readonly TextBlock _intro = Ui.Text("", "body secondary");
    private readonly StackPanel _body = new() { Spacing = T.Space.S, Margin = new Thickness(T.Space.L) };
    private readonly TextBlock _problem = Ui.Text("", "body");
    private readonly CouchButton _back = new() { Content = "Back" };
    private readonly CouchButton _next = new() { Content = "Next" };
    private readonly PageToast _toast = new();
    // What is another thing on another step: it fades in there. The stages, Back and Next stay.
    private readonly Control[] _changes;
    private SetupStep? _shown;

    public SetupPage(SettingsContext ctx) : this(ctx, new SetupViewModel(ctx.Store.Load(), ctx.Probe(), ctx.TvWakeCommand, ctx.Autostart)) { }

    public SetupPage(SettingsContext ctx, SetupViewModel vm)
    {
        _ctx = ctx;
        ViewModel = vm;
        _next.Classes.Add("primary");
        _next.Click += (_, _) => OnNext();
        _back.Click += (_, _) => { if (!GoBackStep()) Leave(); };
        _problem.Foreground = ScreenCanvas.Resource<Avalonia.Media.IBrush>("Error");
        // Numbered steps line their words up within each list (CouchNumberedStep.NumberColumn).
        Grid.SetIsSharedSizeScope(_stepList, true);
        Grid.SetIsSharedSizeScope(_body, true);

        // The step's drawing at the foot of the side column, scaled down when larger text leaves
        // less room, never up: its floor stays in one place while the list above it changes.
        var picture = new Viewbox
        {
            Child = _picture,
            Stretch = Avalonia.Media.Stretch.Uniform,
            StretchDirection = Avalonia.Media.StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            ClipToBounds = false, // the lamp's light runs on past the drawing's sides
            Margin = new Thickness(0, T.Space.Xxl, 0, 0),
        };
        Grid.SetRow(picture, 1);
        var side = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                new StackPanel { Spacing = T.Space.Xl, Children = { PageParts.RowTitle($"Set up {Couch.Core.Brand.AppName}"), _stepList } },
                picture,
            },
        };

        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Width = T.Size.RowMaxWidth + 2 * T.Space.L };
        var heading = new StackPanel { Spacing = T.Space.S, Margin = new Thickness(T.Space.L, 0), Children = { _eyebrow, _title, _intro } };
        right.Children.Add(heading);
        var scroll = Ui.Scroller(_body, horizontal: false);
        // Fades and hides a cut line at either end, as every list does (ScrollEdgeFade): with the
        // top-only fade, the TV step's last instruction was sliced through its letters right above
        // Back and Next.
        StepScroller = scroll;
        _changes = [heading, scroll, picture];
        Couch.Shell.Design.ScrollEdgeFade.Attach(scroll);
        // Back and Next come after the whole step: on them, the step shows its end. The TV step's
        // "On the TV, once" lines follow the last row and nothing there takes focus, so with a
        // controller they stayed faded under the edge, unread (overnight sweep, 2026-12-14).
        _back.GotFocus += (_, _) => ShowStepEnd(scroll);
        _next.GotFocus += (_, _) => ShowStepEnd(scroll);
        Grid.SetRow(scroll, 1);
        right.Children.Add(scroll);
        var buttons = new StackPanel
        {
            Spacing = T.Space.M,
            Margin = new Thickness(T.Space.L, T.Space.M, T.Space.L, 0),
            Children = { _problem, new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { _back, _next } } },
        };
        Grid.SetRow(buttons, 2);
        right.Children.Add(buttons);

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{T.Size.SideColumnWidth},{T.Space.Xxxl},Auto"),
            // Back and Next end above the hint bar's band, never under it.
            Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints"),
        };
        body.Children.Add(side);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        Content = ScreenCanvas.Wrap(new Panel { Children = { body, _toast.View } });
        Ui.KeepFocusInView(this);
        Show();
    }

    public SetupViewModel ViewModel { get; }

    /// <summary>The rows of the current step (screenshots put the focus look on one).</summary>
    public IEnumerable<Control> StepControls => _body.Children;

    /// <summary>The step's scroller (its rows and lines, between the title and Back and Next).</summary>
    public ScrollViewer StepScroller { get; }

    // A step of words alone (Save, You're ready): the cursor starts on Next, so it is read from its top,
    // and Up and Down scroll it (HandleAction). Larger text opened "You're ready" on its third line.
    private bool WordsOnly => !_body.Children.Any(c => c.Focusable && c.IsEnabled && c.IsVisible);

    private void ShowStepEnd(ScrollViewer scroll)
    {
        if (WordsOnly) return;
        double end = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        if (scroll.Offset.Y < end - 0.5) FocusScroller.GlideTo(scroll, scroll.Offset.X, end);
    }

    public static string StepName(SetupStep s) => s switch
    {
        SetupStep.Welcome => "Welcome",
        SetupStep.TvScreen => "The TV",
        SetupStep.DeskScreens => "Desk screens",
        SetupStep.MainDesk => "Main desk screen",
        SetupStep.Tv => "Kind of TV",
        SetupStep.Sound => "Sound",
        SetupStep.Controller => "Controller",
        SetupStep.TestSwitch => "Test the switch",
        _ => "Save",
    };

    public void ShowStep(SetupStep step)
    {
        ViewModel.GoTo(step);
        Show();
    }

    /// <summary>Out of setup: back one page, or in the setup window on the desk, the window closes.</summary>
    private void Leave()
    {
        if (_ctx.LeaveSetup is { } leave) leave();
        else _ctx.Pop();
    }

    private void OnNext()
    {
        if (ViewModel.IsLast)
        {
            if (!ViewModel.Saved)
            {
                string message = _ctx.Capture ? "Saved." : ViewModel.Save(_ctx.Store, _ctx.SaveTvAddress, _ctx.MarkSetupDone);
                _ctx.Log.Information("{Line:l}", "setup: " + message);
                if (ViewModel.MarkLine.Length > 0) _ctx.Log.Information("{Line:l}", ViewModel.MarkLine);
                _toast.Show(message, ViewModel.Saved ? ToastKind.Success : ToastKind.Error);
                Show();
            }
            else Leave();
            return;
        }
        if (!ViewModel.Next())
        {
            CouchSounds.Player.Play(Couch.Core.Design.UiSound.Error);
            _problem.Text = ViewModel.Problem ?? "";
            _problem.IsVisible = true;
            return;
        }
        Show(focusFirst: true);
    }

    private bool GoBackStep()
    {
        if (!ViewModel.Back()) return false;
        Show(focusFirst: true);
        return true;
    }

    /// <summary>The ticked row of the step's choices, or null (Options).</summary>
    private Control? _chosenRow;

    /// <summary>
    /// A step starts on the choice already ticked, so A keeps it rather than picking the first in
    /// the list (on the TV step that was the desk's own monitor); else on its first row, else on
    /// Next (never on Back, though Back is further left).
    /// </summary>
    public Avalonia.Input.InputElement? InitialFocus =>
        _chosenRow ?? _body.Children.FirstOrDefault(c => c.Focusable && c.IsEnabled && c.IsVisible) as Avalonia.Input.InputElement ?? _next;

    public bool HandleAction(NavAction action)
    {
        // A focused stepper owns Left and Right.
        if (FocusController.Focused(this) is INavActionHandler control && control.HandleAction(action)) return true;
        if (action is NavAction.Up or NavAction.Down && WordsOnly)
            return FocusController.Scroll(this, action == NavAction.Down ? NavAction.ScrollDown : NavAction.ScrollUp, T.Space.Huge);
        if (action != NavAction.Back) return false;
        if (GoBackStep()) { CouchSounds.Player.Play(Couch.Core.Design.UiSound.Back); return true; }
        // In the setup window on the desk, Back on the first step closes the window (there is no page under it to go to).
        if (_ctx.LeaveSetup is not null) { Leave(); return true; }
        return false;
    }

    private void Show(bool focusFirst = false, int focusIndex = -1, Func<Control?>? focusOn = null)
    {
        var vm = ViewModel;
        bool another = _shown is { } was && was != vm.Step;
        _shown = vm.Step;
        _stepList.Children.Clear();
        // Four stages, not every step: the stage you are in is bold, with its
        // own steps under it when it has more than one; done stages secondary, those ahead tertiary.
        var here = SetupStages.Of(vm.Step);
        int hereAt = SetupStages.Shown.ToList().IndexOf(here);
        for (int i = 0; i < SetupStages.Shown.Count; i++)
        {
            var stage = SetupStages.Shown[i];
            string classes = i == hereAt ? "subtitle" : i < hereAt ? "body secondary" : "body tertiary";
            // One line each, as every list (bigger text cuts a long name rather than pushing the list under the hint bar).
            _stepList.Children.Add(OneLine(new CouchNumberedStep($"{i + 1}.", SetupStages.Name(stage), classes)));
            // A step with one possible answer is not asked, so it is not listed (SetupViewModel.Skips).
            var steps = SetupStages.Steps(stage).Where(s => s == vm.Step || !vm.Skips(s)).ToList();
            if (i != hereAt || steps.Count < 2) continue;
            // The stage's steps hang under its name, in the number's column (CouchNumberedStep).
            foreach (var s in steps)
                _stepList.Children.Add(OneLine(new CouchNumberedStep(null, StepName(s), s == vm.Step ? "body" : "body tertiary")));
        }
        // Welcome has no line over its title; its place is kept, so the title never moves between steps.
        _eyebrow.Text = SetupStages.Eyebrow(vm.Step) ?? " ";
        _picture.Scene = SceneFor(vm.Step);
        _problem.IsVisible = false;
        _back.IsVisible = !vm.IsFirst;
        _next.Content = vm.Step switch
        {
            SetupStep.Welcome => "Get started",
            SetupStep.Done => vm.Saved ? "Close" : "Save",
            _ => "Next",
        };
        _body.Children.Clear();
        _chosenRow = _checkAgain = null;
        switch (vm.Step)
        {
            case SetupStep.Welcome: Welcome(); break;
            case SetupStep.TvScreen: TvScreen(); break;
            case SetupStep.DeskScreens: DeskScreens(); break;
            case SetupStep.MainDesk: MainDesk(); break;
            case SetupStep.Tv: Tv(); break;
            case SetupStep.Sound: Sound(); break;
            case SetupStep.Controller: Controller(); break;
            case SetupStep.TestSwitch: TestSwitch(); break;
            case SetupStep.Done: Done(); break;
        }
        if (_ctx.Capture) return;
        if (another)
        {
            StepScroller.Offset = default; // the next step starts at its top
            if (IsLoaded) foreach (var part in _changes) Design.CouchMotion.Arrive(part);
        }
        if (focusIndex >= 0 || focusFirst || focusOn is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var target = focusOn?.Invoke() ?? (focusIndex < 0 ? InitialFocus as Control : _body.Children.Where(c => c.Focusable && c.IsEnabled).ElementAtOrDefault(focusIndex)) ?? _next;
                target.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Shows what a download or a pairing under way said. The person may have moved on meanwhile:
    /// another step is left alone, and the cursor stays where it is (on Back or Next, or on the
    /// same row as before). Only a cursor the redraw lost goes back to the row that was pressed.
    /// </summary>
    private void ShowProgress(SetupStep step, int index)
    {
        if (ViewModel.Step != step) return;
        var focused = FocusController.Focused(this) as Control;
        string? title = (focused as CouchListRow)?.Title;
        if (focused is not null && !_body.Children.Contains(focused)) { Show(); return; }
        Show();
        if (_ctx.Capture) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel.Step != step) return;
            var rows = _body.Children.Where(c => c.Focusable && c.IsEnabled).ToList();
            var target = (title is null ? null : rows.FirstOrDefault(r => (r as CouchListRow)?.Title == title)) ?? rows.ElementAtOrDefault(index) ?? _next;
            target.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The drawing for a step (CouchIllustration).</summary>
    public static IllustrationScene SceneFor(SetupStep step) => step switch
    {
        SetupStep.Welcome => IllustrationScene.Welcome,
        SetupStep.TvScreen => IllustrationScene.TvScreen,
        SetupStep.DeskScreens => IllustrationScene.DeskScreens,
        SetupStep.MainDesk => IllustrationScene.MainDesk,
        SetupStep.Tv => IllustrationScene.PairTv,
        SetupStep.Sound => IllustrationScene.Sound,
        SetupStep.Controller => IllustrationScene.Controller,
        SetupStep.TestSwitch => IllustrationScene.Test,
        _ => IllustrationScene.Done,
    };

    /// <summary>The drawing shown now (tests).</summary>
    public CouchIllustration Picture => _picture;

    private static CouchNumberedStep OneLine(CouchNumberedStep step)
    {
        // One width for every number, the bold one's too, so the names stay put as the steps go by.
        step.NumberView.MinWidth = T.Space.Xl * Design.ShellAccessibility.Current.TextScale;
        step.TextView.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        step.TextView.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        return step;
    }

    private void Heading(string title, string intro)
    {
        _title.Text = title;
        _intro.Text = intro;
    }

    private void Section(string label) => _body.Children.Add(new Border { Margin = new Thickness(0, T.Space.L, 0, 0), Child = PageParts.RowTitle(label) });

    /// <summary>Paragraphs or numbered steps. Each wraps to at most three lines, so a step is never cut mid-sentence by the next.</summary>
    private void Lines(IEnumerable<string> lines, string classes = "body", bool numbered = false, Panel? into = null)
    {
        int n = 1;
        foreach (var l in lines)
        {
            if (numbered)
            {
                // The words hang clear of the number (CouchNumberedStep), as every numbered list.
                var step = new CouchNumberedStep($"{n++}.", l, classes);
                step.TextView.MaxLines = MaxLinesPerStep;
                step.TextView.TextTrimming = Avalonia.Media.TextTrimming.WordEllipsis;
                (into ?? _body).Children.Add(step);
                continue;
            }
            var t = Ui.Text(l, classes);
            t.MaxLines = MaxLinesPerStep;
            t.TextTrimming = Avalonia.Media.TextTrimming.WordEllipsis;
            (into ?? _body).Children.Add(t);
        }
    }

    /// <summary>The most lines one step or paragraph may take (the TV pairing steps are written to fit).</summary>
    public const int MaxLinesPerStep = 3;

    /// <summary>
    /// A calm checklist line: a tick and a plain sentence. The tick sits on the first line, as a
    /// list's bullet does: centred on a sentence of two lines it floated between them.
    /// </summary>
    private static Control CheckLine(string text, string icon = "IconCheck")
    {
        double line = Couch.Shell.Design.ShellAccessibility.Current.Step(T.Type.Body).LineHeight;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.M,
            Children =
            {
                new PathIcon { Data = Ui.Icon(icon), Width = T.Size.IconSize, Height = T.Size.IconSize, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Math.Max(0, (line - T.Size.IconSize) / 2), 0, 0) },
                new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = T.Size.RowMaxWidth - T.Size.IconSize - T.Space.M, VerticalAlignment = VerticalAlignment.Top, Classes = { "body" } },
            },
        };
    }

    /// <summary>One line of the Save step's summary: what was chosen, then the choice.</summary>
    private static Control SummaryLine(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{T.Size.SideColumnWidth / 2},*"), ColumnSpacing = T.Space.L };
        grid.Children.Add(Ui.Text(label, "body secondary"));
        var v = Ui.Text(value, "body");
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
        return grid;
    }

    /// <summary>
    /// One row per option; the chosen one is ticked. Picking one keeps the cursor on it; A on the
    /// one already ticked means "yes, that one", so it goes to Next. Not where the choice has more
    /// to fill in under it (<paramref name="moreBelow"/>).
    /// </summary>
    private void Options(IReadOnlyList<SetupOption> options, string chosen, Action<string> pick, bool moreBelow = false)
    {
        int start = _body.Children.Count;
        // One place for every note in the list: below when any one needs it, so "LG TVs with
        // webOS" no longer sat beside its label under Android TV's note below its own.
        bool below = options.Any(o => o.Note.Length > SetupNoteBesideMaxLength);
        for (int i = 0; i < options.Count; i++)
        {
            var o = options[i];
            bool on = string.Equals(o.Value, chosen, StringComparison.OrdinalIgnoreCase);
            var row = new CouchListRow { Title = o.Label, Value = o.Note, Icon = Ui.Icon(on ? "IconCheck" : "IconBlank"), Tag = o.Value };
            // A note that is a phrase ("Hisense, Sony, TCL and more", "Appears when the TV is on")
            // goes under the label, whole; beside it, half the row cut it to "Hisense, Sony, TCL an…".
            row.ValueBelow = below;
            int index = start + i;
            row.Click += (_, _) =>
            {
                if (on && !moreBelow) { pick(o.Value); _next.Focus(NavigationMethod.Directional); return; }
                pick(o.Value);
                Show(focusIndex: FocusableIndex(index));
            };
            if (on) _chosenRow = row;
            _body.Children.Add(row);
        }
    }

    /// <summary>Notes up to this long ("Main display now", "Not in use now") stay beside the label.</summary>
    public const int SetupNoteBesideMaxLength = 18;

    private int FocusableIndex(int childIndex) => _body.Children.Take(childIndex).Count(c => c.Focusable);

    /// <summary>The step's Check again row, or null when it has none.</summary>
    private Control? _checkAgain;

    private void CheckAgain()
    {
        var row = new CouchListRow { Title = "Check again", Icon = Ui.Icon("IconSearch") };
        row.Click += (_, _) =>
        {
            ViewModel.Refresh();
            // The list above may be longer or shorter now: the cursor stays on Check again itself.
            Show(focusOn: () => _checkAgain);
        };
        _checkAgain = row;
        _body.Children.Add(row);
    }

    // ---- the steps ----

    private void Welcome()
    {
        Heading($"Welcome to {Couch.Core.Brand.AppName}", $"{Couch.Core.Brand.AppName} turns this PC into a console on the TV: turn on the controller and the TV wakes, switches to this PC and opens your games. When you leave, your desk is back exactly as it was.");
        Lines(
        [
            "Setup takes about two minutes. It asks which screen is the TV, what kind of TV it is, and where the sound should go.",
            "Most answers are already filled in. If one looks right, choose Next.",
            "Nothing is saved until the end, and you can change every answer later in Settings.",
        ], "body");
        // The plain offline statement, word for word as in Settings, About, Privacy (PrivacyStatement),
        // in Caption under the steps so the Welcome step still fits its scroller: wrapped in full,
        // never cut at MaxLinesPerStep (larger text makes it longer).
        var privacy = new StackPanel { Spacing = T.Space.Xs, Margin = new Thickness(0, T.Space.L, 0, 0) };
        foreach (var line in Couch.Core.Support.PrivacyStatement.Lines) privacy.Children.Add(Ui.Text(line, "caption secondary"));
        _body.Children.Add(privacy);
    }

    private void TvScreen()
    {
        Heading("Which screen is the TV?", "The TV needs an HDMI cable to this PC. If it isn't listed, turn it on and choose Check again.");
        if (ViewModel.Screens.Count == 0)
            Lines(["Windows did not report any screens. Turn the TV on, then choose Check again."], "body secondary");
        else if (ViewModel.OnlyOneScreen) Lines([SetupViewModel.OneScreen], "body");
        Options(ViewModel.ScreenOptions, ViewModel.TvId, ViewModel.SetTv);
        CheckAgain();
    }

    private void DeskScreens()
    {
        Heading("Which screens are the desk?", $"{Couch.Core.Brand.AppName} turns these off while you are on the couch and puts them back exactly as they were.");
        foreach (var o in ViewModel.ScreenOptions.Where(o => !string.Equals(o.Value, ViewModel.TvId, StringComparison.OrdinalIgnoreCase)))
        {
            // The note ("Main display now") at the row's right, as on the TV and main desk steps.
            var row = new CouchToggleRow { Title = o.Label, Value = o.Note, IsOn = ViewModel.IsDesk(o.Value), Tag = o.Value };
            row.Click += (_, _) => ViewModel.ToggleDesk(o.Value);
            _body.Children.Add(row);
        }
    }

    private void MainDesk()
    {
        Heading("Which is the main desk screen?", $"The one with the taskbar. {Couch.Core.Brand.AppName} makes it the main display again when you come back. The one Windows uses as the main display now is already chosen.");
        Options(ViewModel.MainDeskOptions, ViewModel.MainDesk, ViewModel.SetMainDesk);
    }

    private void Tv()
    {
        var vm = ViewModel;
        Heading("What kind of TV is it?", $"{Couch.Core.Brand.AppName} can turn some TVs on and switch them to this PC over your home network. Everything else works with any TV.");
        Options(
        [
            new SetupOption("androidtv", "Android TV or Google TV", "Most Sony and TCL TVs, many Hisense TVs"),
            new SetupOption("lg", "LG", "LG TVs with webOS"),
            new SetupOption("none", "Another TV, or not sure", "Samsung, Roku and others: use the TV's own remote"),
        ], vm.TvControl ? vm.TvBrand : "none", brand => { vm.SetTvBrand(brand); _lgStatus = ""; }, moreBelow: vm.TvControl);
        if (!vm.TvControl) return;

        var port = new CouchStepperRow { Title = "This PC is plugged into", Formatter = n => "HDMI " + n, Minimum = 1, Maximum = 4 };
        port.Number = vm.HdmiPort;
        port.NumberChanged += vm.SetHdmiPort;
        _body.Children.Add(port);

        var address = new CouchListRow { Title = "TV address", Value = vm.TvAddress.Length == 0 ? "Not set" : Couch.Core.Setup.SetupRules.ShowAddress(vm.TvAddress), ShowChevron = true };
        int index = _body.Children.Count;
        address.Click += (_, _) => TextEntry.Ask(_ctx, "The TV's network address (TV Settings, Network or About)",
            vm.TvAddress, text =>
            {
                string? problem = vm.SetTvAddress(text);
                if (problem is null) { _lgStatus = ""; Show(focusIndex: FocusableIndex(index)); }
                return problem;
            }, "192.168.1.50");
        _body.Children.Add(address);

        if (vm.IsLg) { LgPairing(); return; }

        Section("On the TV, once");
        Lines(
        [
            "In the TV's Settings, open Network and find its IP address. Enter it above as the TV address.",
            "In the TV's Settings, open About and press Build seven times.",
            "In Developer options, turn on USB debugging.",
            $"When {Couch.Core.Brand.AppName} connects, tick “Always allow” and choose Allow.",
        ], "body secondary", numbered: true);
    }

    /// <summary>What the last download of Google's Android tool said ("" before any).</summary>
    private string _adbStatus = "";
    private bool _adbDownloading;

    /// <summary>
    /// The offer to download Google's Platform-Tools: what it fetches, from where and under which
    /// terms, then a row to choose it. Nothing is fetched unless that row is chosen.
    /// </summary>
    private void AdbDownloadRow()
    {
        var vm = ViewModel;
        if (_ctx.AdbDownloader() is not { } downloader) return;
        Lines(Couch.Core.Setup.AdbDownload.Consent, "body secondary");
        var row = new CouchListRow
        {
            Title = _adbDownloading ? "Downloading…" : "Download Google's Android tool",
            Value = _adbDownloading ? "" : "About 7 MB",
            Icon = Ui.Icon("IconBlank"),
            IsEnabled = !_adbDownloading,
        };
        Avalonia.Automation.AutomationProperties.SetName(row, row.Title);
        int index = _body.Children.Count;
        row.Click += async (_, _) =>
        {
            if (_adbDownloading) return;
            _adbDownloading = true;
            _adbStatus = "Starting the download…";
            var step = vm.Step;
            int focusable = FocusableIndex(index);
            Show(focusIndex: focusable);
            Couch.Core.Setup.AdbDownloadResult result;
            try
            {
                result = await downloader.DownloadAsync(
                    line => Dispatcher.UIThread.Post(() => { _adbStatus = line; ShowProgress(step, focusable); }),
                    System.Threading.CancellationToken.None);
            }
            catch (Exception ex) { result = new(false, "Not downloaded: " + ex.Message); }
            _adbDownloading = false;
            _adbStatus = result.Message;
            if (result.AdbPath is { } path)
                vm.UseDownloadedAdb(Couch.Core.Setup.AdbDownload.ForSetting(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
            else CouchSounds.Player.Play(Couch.Core.Design.UiSound.Error);
            ShowProgress(step, focusable);
        };
        _body.Children.Add(row);
        if (_adbStatus.Length > 0) Lines([_adbStatus], "body secondary");
    }

    /// <summary>What the last press of Pair said ("" before any).</summary>
    private string _lgStatus = "";
    private bool _lgPairing;

    /// <summary>
    /// The LG's pairing: the only thing setup sends to a TV, and only when Pair is chosen. The TV
    /// asks whether to accept; the key it hands back is saved at once (lg-tv.json).
    /// </summary>
    private void LgPairing()
    {
        var vm = ViewModel;
        var pair = new CouchListRow
        {
            Title = _lgPairing ? "Pairing…" : vm.LgPaired ? "Pair again" : "Pair now",
            Value = vm.LgPaired ? "Paired" : "",
            Icon = Ui.Icon(vm.LgPaired ? "IconCheck" : "IconBlank"),
            IsEnabled = !_lgPairing && vm.TvAddress.Length > 0 && _ctx.PairLgTv is not null,
        };
        int index = _body.Children.Count;
        pair.Click += async (_, _) =>
        {
            if (_ctx.PairLgTv is not { } pairLg || _lgPairing) return;
            string target = vm.TvAddress;
            _lgPairing = true;
            _lgStatus = "Connecting to the TV…";
            var step = vm.Step;
            int focusable = FocusableIndex(index);
            Show(focusIndex: focusable);
            Couch.Tv.WebOs.WebOsPairResult result;
            try
            {
                result = await pairLg(target, line => Dispatcher.UIThread.Post(() => { _lgStatus = line; ShowProgress(step, focusable); }));
            }
            catch (Exception ex) { result = new(null, "Not paired: " + ex.Message); }
            _lgPairing = false;
            _lgStatus = result.Message;
            if (result.Pairing is { } p) vm.MarkLgPaired(p.Address);
            if (!result.Ok) CouchSounds.Player.Play(Couch.Core.Design.UiSound.Error);
            ShowProgress(step, focusable);
        };
        _body.Children.Add(pair);
        if (_lgStatus.Length > 0) Lines([_lgStatus], "body secondary");
        else if (vm.TvAddress.Length == 0) Lines(["Enter the TV's address first."], "body secondary");

        Section("On the TV, once");
        Lines(
        [
            "Turn the TV on, on the same network as this PC. Find its IP address in its Network settings and enter it above.",
            "To let the PC wake it, turn on “Turn on via Wi-Fi” or “Wake on LAN” in the TV's settings (General, Devices, or Connection).",
            "Choose Pair now, then choose Accept on the TV.",
        ], "body secondary", numbered: true);
    }

    private void Sound()
    {
        Heading("Where should the sound play?", $"While {Couch.Core.Brand.AppName} is on the TV, the sound plays here. Back at the desk it returns to where it was.");
        Options(ViewModel.SoundOptions, ViewModel.AudioDevice, ViewModel.SetAudioDevice);
        CheckAgain();
    }

    private void Controller()
    {
        Heading("The controller", $"Turn it on when nobody is using the PC, and {Couch.Core.Brand.AppName} opens on the TV.");
        Lines(ViewModel.ControllerFacts, "body secondary");
        Options(ViewModel.ControllerOptions, ViewModel.ControllerId, ViewModel.SetController);
        CheckAgain();
        if (!ViewModel.OffersStartWithWindows) return;
        // Last, so it is never what A lands on by itself.
        var start = new CouchToggleRow { Title = Couch.Core.Install.Autostart.Title, IsOn = ViewModel.StartWithWindows, Margin = new Thickness(0, T.Space.L, 0, 0) };
        start.Click += (_, _) => ViewModel.SetStartWithWindows(start.IsOn);
        _body.Children.Add(start);
        Lines(["Recommended. " + Couch.Core.Install.Autostart.Help], "caption secondary");
    }

    private void TestSwitch()
    {
        var vm = ViewModel;
        Heading("Test the switch", "What picking up the controller would do with your choices. Nothing switches now.");
        if (vm.TvNotSetUp) ProblemRow(CouchErrorKind.TvNotSetUp, () => ShowStep(SetupStep.Tv));
        var missing = vm.MissingTools;
        foreach (var tool in missing)
        {
            // In plain words: what is missing, what it is for, and what to do.
            _body.Children.Add(CheckLine(tool.Title, "IconAlert"));
            Lines([tool.Why], "body secondary");
            if (tool.Tool == "adb") AdbDownloadRow();
            Lines(tool.WhatToDo, "body secondary", numbered: true);
        }
        if (_adbStatus.Length > 0 && missing.All(t => t.Tool != "adb")) _body.Children.Add(CheckLine(_adbStatus));
        if (missing.Count > 0) CheckAgain();
        foreach (var line in vm.Checklist) _body.Children.Add(CheckLine(line));

        // A rehearsal with the real rules on a simulated copy of this PC: nothing switches.
        var rehearse = new CouchListRow
        {
            Title = vm.Rehearsal is null ? "Try it on the desk" : "Try it again",
            Value = vm.Rehearsal is null ? "Nothing switches" : "",
            Icon = Ui.Icon("IconPlay"),
            Margin = new Thickness(0, T.Space.L, 0, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(rehearse, rehearse.Title);
        int rehearseIndex = _body.Children.Count;
        rehearse.Click += (_, _) =>
        {
            var r = vm.Rehearse();
            _ctx.Log.Information("{Line:l}", $"setup: rehearsal on a simulated PC: {(r.Passed ? "passed" : "problem: " + string.Join(" ", r.Problems))}");
            foreach (var l in r.Log) _ctx.Log.Information("{Line:l}", "setup: rehearsal: " + l);
            Show(focusIndex: FocusableIndex(rehearseIndex));
        };
        _body.Children.Add(rehearse);
        if (vm.Rehearsal is { } result)
        {
            if (result.Passed) _body.Children.Add(CheckLine(result.Verdict));
            else
            {
                var verdict = Ui.Text(result.Verdict, "body");
                verdict.Foreground = ScreenCanvas.Resource<Avalonia.Media.IBrush>("Error");
                verdict.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                _body.Children.Add(verdict);
                Lines(result.Problems.Skip(1), "body secondary");
            }
        }

        // Every step, in order, only for those who ask.
        var details = new StackPanel { Spacing = T.Space.S, IsVisible = _detailsOpen };
        Grid.SetIsSharedSizeScope(details, true);
        details.Children.Add(Ui.Label("Going to the TV"));
        Lines(vm.EnterPreview, "caption secondary", numbered: true, into: details);
        details.Children.Add(Ui.Label("Leaving the TV"));
        Lines(vm.LeavePreview, "caption secondary", numbered: true, into: details);
        if (vm.RehearsalSteps.Count > 0)
        {
            details.Children.Add(Ui.Label("The rehearsal, step by step"));
            Lines(vm.RehearsalSteps, "caption secondary", numbered: true, into: details);
        }
        var toggle = new CouchListRow { Title = _detailsOpen ? "Hide the details" : "Show the details", ShowChevron = !_detailsOpen, Margin = new Thickness(0, T.Space.L, 0, 0) };
        toggle.Click += (_, _) =>
        {
            _detailsOpen = !_detailsOpen;
            details.IsVisible = _detailsOpen;
            toggle.Title = _detailsOpen ? "Hide the details" : "Show the details";
            toggle.ShowChevron = !_detailsOpen;
        };
        _body.Children.Add(toggle);
        _body.Children.Add(details);
    }

    private bool _detailsOpen;

    /// <summary>A problem found on the way: a row that opens its error screen.</summary>
    private void ProblemRow(CouchErrorKind kind, Action? fix, string detail = "")
    {
        var e = CouchErrors.Describe(kind, detail);
        var row = new CouchListRow { Title = e.Title, Icon = Ui.Icon("IconAlert"), ShowChevron = true };
        row.Click += (_, _) => _ctx.Push(new Errors.ErrorPage(new SettingsContext
        {
            Store = _ctx.Store,
            Push = _ctx.Push,
            Pop = _ctx.Pop,
            SendLogs = _ctx.SendLogs,
            OpenSettings = _ctx.OpenSettings,
            // From inside setup, "Open setup" goes back to the step that fixes it.
            OpenSetup = () => { _ctx.Pop(); fix?.Invoke(); },
            Log = _ctx.Log,
        }, e));
        _body.Children.Add(row);
    }

    private void Done()
    {
        var vm = ViewModel;
        if (vm.Saved)
        {
            Heading("You're ready", $"{vm.SaveMessage} Here is how to start the first time.");
            Lines(vm.FirstTimeSteps, "body", numbered: true);
            return;
        }
        Heading("Save your choices", vm.Changes.Count == 0
            ? "These are your settings already. Save keeps them as they are."
            : "Save uses these choices and keeps a copy of your old settings, so nothing is lost.");
        foreach (var (label, value) in vm.Summary) _body.Children.Add(SummaryLine(label, value));
    }
}
