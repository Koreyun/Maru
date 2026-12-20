using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Ipc;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// "Pair a phone". The one dialog (CouchDialog), laid out like "Open on your phone": the QR code of the
/// remote's address on the left (QrCodeView, made on this PC), and on the right three short
/// steps with the one-time code in large digits. The phone opens the address, the person types
/// the code once, and the dialog closes by itself when the agent says it paired. Done or B
/// closes it, and its code stops working at once (RemotePairingEnd).
/// </summary>
public sealed class PhoneRemoteSheet : ContentControl
{
    public const string Title = "Pair a phone";

    private readonly QrCodeView _code = new();
    private readonly TextBlock _where = Ui.Text("", "caption tertiary");
    private readonly TextBlock _digits = Ui.Text("", "title");
    private readonly TextBlock _lasts = Ui.Text("", "caption tertiary");
    private readonly TextBlock _problem = Ui.Text("", "body secondary");
    private readonly StackPanel _steps;
    private readonly Panel _codeBox;

    public PhoneRemoteSheet()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        _where.TextAlignment = Avalonia.Media.TextAlignment.Center;
        _where.Width = T.Size.QrSide;
        _where.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        _digits.LetterSpacing = T.Type.Title.Size * T.PhoneRemote.PairingCodeTracking;
        _digits.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        _problem.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _problem.IsVisible = false;
        foreach (var t in new[] { _lasts }) t.TextWrapping = Avalonia.Media.TextWrapping.Wrap;

        _steps = new StackPanel
        {
            Spacing = T.Space.M,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _problem,
                Step("1", "Join this PC's Wi-Fi."), // one line: "PC." wrapped alone (round three)
                Step("2", "Point the phone's camera at the code."),
                Step("3", "Then type this code:"),
                _digits,
                _lasts,
            },
        };
        Grid.SetIsSharedSizeScope(_steps, true);
        // Done sits under the steps, not in an action row of its own: the dialog stays the QR code's height.
        Done = new CouchButton { Content = "Done", HorizontalAlignment = HorizontalAlignment.Left };
        Done.Classes.Add("primary");
        HintText.SetActivate(Done, "Done");
        Done.Click += (_, _) => Sheets.FrameOf(this)?.CloseOverlay();
        _steps.Children.Add(Done);
        _codeBox = new StackPanel { Spacing = T.Space.S, Children = { _code, _where } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = T.Space.Xl };
        grid.Children.Add(_codeBox);
        Grid.SetColumn(_steps, 1);
        grid.Children.Add(_steps);

        Dialog = new CouchDialog
        {
            // Centred in what is left above the hint bar's band, inside the safe area (as GameLinksSheet).
            Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve),
            Title = Title,
            Content = grid,
        };
        Content = Dialog;
        ShowWaiting();
    }

    public CouchDialog Dialog { get; }

    public CouchButton Done { get; }

    public QrCodeView Code => _code;

    /// <summary>The digits as shown ("042 917"), or "" while waiting or with a problem.</summary>
    public string ShownDigits => _digits.Text ?? "";

    /// <summary>The problem shown instead of a code ("" when there is a code).</summary>
    public string ShownProblem => _problem.IsVisible ? _problem.Text ?? "" : "";

    /// <summary>A numbered step as every numbered list writes it ("1." then the words, hanging clear
    /// of it: CouchNumberedStep).</summary>
    private static Control Step(string number, string text) => new CouchNumberedStep($"{number}.", text);

    private void ShowWaiting()
    {
        _code.Text = null;
        _where.Text = "";
        _digits.Text = "··· ···";
        _lasts.Text = "Getting a code…";
    }

    /// <summary>Shows the agent's answer: the address as a QR code and the six digits, or the problem
    /// in their place.</summary>
    public void Show(RemotePairingCode answer)
    {
        if (answer.Problem is not null || answer.Url is null || answer.Code is null)
        {
            _problem.Text = answer.Problem ?? PhoneRemoteService.AgentNeeded;
            _problem.IsVisible = true;
            _codeBox.IsVisible = false;
            foreach (var c in _steps.Children) c.IsVisible = ReferenceEquals(c, Done) || ReferenceEquals(c, _problem);
            _digits.Text = "";
            return;
        }
        _problem.IsVisible = false;
        _codeBox.IsVisible = true;
        foreach (var c in _steps.Children) c.IsVisible = !ReferenceEquals(c, _problem);
        _code.Text = answer.Url;
        _where.Text = answer.Url.Replace("http://", "").TrimEnd('/');
        _digits.Text = Spaced(answer.Code);
        _lasts.Text = $"It works once, for {Couch.Core.Remote.RemotePairing.CodeLifetime.TotalMinutes:0} minutes.";
    }

    /// <summary>"042917" as "042 917": two groups read more easily from the couch.</summary>
    public static string Spaced(string code) => code.Length == 6 ? code[..3] + " " + code[3..] : code;

    /// <summary>
    /// Opens it over the page <paramref name="from"/> is on and asks for a code; closes by itself
    /// when a phone pairs (with a toast). False outside a frame (screenshots).
    /// </summary>
    public static bool Open(Control from, IPhoneRemote remote, Action? paired = null)
    {
        if (Sheets.FrameOf(from) is not { } frame) return false;
        var sheet = new PhoneRemoteSheet();
        var open = new System.Threading.CancellationTokenSource();
        void OnPaired(string name)
        {
            if (!ReferenceEquals(frame.TopOverlay, sheet)) return;
            frame.CloseOverlay(sound: false);
            frame.ShowToast($"{name} paired. It's a remote now.", ToastKind.Success);
            paired?.Invoke();
        }
        remote.Paired += OnPaired;
        frame.OpenOverlay(sheet, sheet.Done, closed: () =>
        {
            remote.Paired -= OnPaired;
            open.Cancel();
            remote.EndPairing();
            sheet.Dialog.IsOpen = false;
        });
        Dispatcher.UIThread.Post(() => sheet.Dialog.IsOpen = true, DispatcherPriority.Render);
        _ = Fill(sheet, remote, open.Token);
        return true;
    }

    /// <summary>Waits out a code's time; tests replace it.</summary>
    internal static Func<TimeSpan, System.Threading.CancellationToken, Task> Wait { get; set; } = Task.Delay;

    // A code shown until the sheet closes: when one runs out the next takes its place, or the
    // screen went on showing digits that no longer pair.
    private static async Task Fill(PhoneRemoteSheet sheet, IPhoneRemote remote, System.Threading.CancellationToken closed)
    {
        while (!closed.IsCancellationRequested)
        {
            var answer = await remote.RequestCode();
            // Closed while the agent answered: that code must not stay usable.
            if (closed.IsCancellationRequested) { remote.EndPairing(); return; }
            Dispatcher.UIThread.Post(() => sheet.Show(answer));
            if (answer.Problem is not null || answer.Code is null) return;
            try { await Wait(Couch.Core.Remote.RemotePairing.CodeLifetime, closed); }
            catch (OperationCanceledException) { return; }
        }
    }
}
