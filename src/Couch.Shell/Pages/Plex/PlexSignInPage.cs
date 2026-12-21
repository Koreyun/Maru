using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Media.Plex;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// Settings › Plex. Signed out: Plex's own sign-in by code, laid out like "Pair a phone" (the QR
/// code of plex.tv/link on the left, three short steps and the four letters in large type on the
/// right). The person signs in on their phone or computer, so no password is typed on the TV or
/// passes through Maru; the page notices by itself when the code is entered. Signed in: the
/// account, a row per server it can use (opening its films and shows), and Sign out.
/// </summary>
public sealed class PlexSignInPage : UserControl, Couch.Shell.Host.IInkFoot
{
    public const string Help = "Watch films and shows from the Plex servers you're on, in this player. Sign in with a code on your phone or computer; your password is never typed here.";

    private readonly PlexAccount _account;
    private readonly Action<PlexServer> _open;
    private readonly Func<DateTime> _now;
    private readonly PageToast _toast = new();
    private readonly ContentControl _body = new();
    private CancellationTokenSource? _waiting;

    // The code view.
    private readonly QrCodeView _qr = new() { Text = "https://" + PlexPin.LinkPage };
    private readonly TextBlock _code = Ui.Text("····", "display");
    private readonly TextBlock _lasts = Ui.Text("Getting a code…", "caption tertiary");

    public PlexSignInPage(PlexAccount account, Action<PlexServer> open, Func<DateTime>? utcNow = null)
    {
        _account = account;
        _open = open;
        _now = utcNow ?? (() => DateTime.UtcNow);
        _code.LetterSpacing = T.Type.Display.Size * T.PhoneRemote.PairingCodeTracking;
        _code.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        _lasts.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        Content = ScreenCanvas.Wrap(new Panel { Children = { EditorLayout.Layout(PlexRoute.Name, Help, _body), _toast.View } });
        Ui.KeepFocusInView(this);
    }

    /// <summary>The code as shown ("····" while waiting), for tests and captures.</summary>
    public string ShownCode => _code.Text ?? "";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _account.Changed += Show;
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _account.Changed -= Show;
        // Leaving the page ends the wait; the code then simply runs out at plex.tv.
        _waiting?.Cancel();
        _waiting = null;
        // Back on it (Search, then B), a new code is got: nothing waits for the one shown any more.
        _shownSignedIn = null;
    }

    private bool? _shownSignedIn;

    private void Show()
    {
        bool signedIn = _account.SignedIn;
        if (signedIn) ShowAccount();
        else if (_shownSignedIn != false) ShowCode();
        _shownSignedIn = signedIn;
    }

    // ---- signed out: the code ----

    // Made once: the code and its words sit in it, and a control has one place only. Made again
    // (signed out on this page, or back from Search), it ended the page with an error.
    private (Control View, CouchButton Again)? _codeView;

    private void ShowCode()
    {
        var (view, again) = _codeView ??= CodeView();
        _body.Content = view;
        Dispatcher.UIThread.Post(() => again.Focus(Avalonia.Input.NavigationMethod.Directional), DispatcherPriority.Loaded);
        _ = NewCode();
    }

    private (Control View, CouchButton Again) CodeView()
    {
        var steps = new StackPanel
        {
            Spacing = T.Space.M,
            VerticalAlignment = VerticalAlignment.Top, // the words start where the QR code does
            Children =
            {
                new CouchNumberedStep("1.", "On your phone or computer, go to " + PlexPin.LinkPage + "."),
                new CouchNumberedStep("2.", "Sign in to Plex there, then type this code:"),
                _code,
                _lasts,
            },
        };
        Grid.SetIsSharedSizeScope(steps, true); // the steps' words start on one line
        var where = Ui.Text(PlexPin.LinkPage, "caption tertiary");
        where.TextAlignment = Avalonia.Media.TextAlignment.Center;
        where.Width = T.Size.QrSide;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = T.Space.Xl, Margin = EditorLayout.RowsMargin };
        grid.Children.Add(new StackPanel { Spacing = T.Space.S, Children = { _qr, where } });
        Grid.SetColumn(steps, 1);
        grid.Children.Add(steps);
        var again = new CouchButton { Content = "New code", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, T.Space.S, 0, 0) };
        HintText.SetActivate(again, "New code");
        again.Click += (_, _) => _ = NewCode();
        steps.Children.Add(again);
        // A scroller, as the signed-in rows have: at Larger text the steps wrap tall and New code
        // was cut in half at the page's foot, out of reach (overnight sweep, 2026-12-14).
        return (Ui.Scroller(grid, horizontal: false), again);
    }

    private async Task NewCode()
    {
        _waiting?.Cancel();
        var waiting = _waiting = new CancellationTokenSource();
        _code.Text = "····";
        _lasts.Text = "Getting a code…";
        PlexPin pin;
        try { pin = (await _account.StartSignInAsync(waiting.Token)).GivenAt(_now()); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or System.IO.IOException)
        {
            if (waiting.IsCancellationRequested) return;
            _account.Log.Warn($"plex: no sign-in code ({ex.GetType().Name}: {ex.Message})");
            _code.Text = "····";
            _lasts.Text = "Plex could not be reached. Check the internet connection, then choose New code.";
            return;
        }
        if (waiting.IsCancellationRequested) return;
        var given = _now();
        _code.Text = pin.Code.ToUpperInvariant();
        _lasts.Text = pin.ExpiresUtc is { } at && at > _now()
            ? $"It works for {Math.Max(1, (int)Math.Round((at - _now()).TotalMinutes))} minutes. This page moves on by itself."
            : "This page moves on by itself once it's entered.";
        bool linked;
        try { linked = await _account.WaitForLinkAsync(pin, _now, waiting.Token); }
        catch (Exception ex)
        {
            _lasts.Text = "Signed in, but this PC could not keep the sign-in. Try again in a moment.";
            _account.Log.Warn($"plex: sign-in not kept ({ex.Message})");
            return;
        }
        // Signed in ends the wait too (the account's own news shows the servers, which cancels it), so it is asked first.
        if (linked)
        {
            if (TopLevel.GetTopLevel(this) is null) return;
            _toast.Show("Signed in to Plex", ToastKind.Success);
            Show();
            return;
        }
        if (waiting.IsCancellationRequested) return;
        if (pin.ExpiresUtc is { } over && over <= given)
        {
            // Dead on arrival by this PC's clock: another would be too, at once, without end.
            _account.Log.Warn("plex: the sign-in code had run out when it came; this PC's clock may be wrong");
            _lasts.Text = "Plex says this code has run out. Check this PC's date and time, then choose New code.";
            return;
        }
        // The code ran out unused: a fresh one, so the page never shows a dead code.
        _ = NewCode();
    }

    // ---- signed in: the account and its servers ----

    private void ShowAccount()
    {
        var kept = _shownSignedIn == true ? KeptFocus.Of(this) : null;
        _waiting?.Cancel();
        var rows = new StackPanel { Spacing = T.Space.M, Margin = EditorLayout.RowsMargin };
        string who = _account.AccountName is { } name ? $"Signed in as {name}." : "Signed in.";
        rows.Children.Add(Ui.Text(_account.Problem ?? (_account.Refreshing && _account.Servers.Count == 0 ? who + " Looking for your servers…" : who), "body secondary"));
        CouchListRow? first = null;
        foreach (var server in _account.Servers)
        {
            var row = new CouchListRow
            {
                Title = server.Name,
                Value = PlexRow.Whose(server),
                Icon = Ui.Icon("IconFilm"),
                ShowChevron = true,
                Tag = server.MachineId,
            };
            HintText.SetActivate(row, "Open");
            row.Click += (_, _) => _open(server);
            rows.Children.Add(row);
            first ??= row;
        }
        if (!_account.Refreshing && _account.Problem is null && _account.Servers.Count == 0)
            rows.Children.Add(Ui.Text("No servers are shared with this account yet. Once one is, it shows here and in Watch.", "body tertiary"));
        var signOut = new CouchButton { Content = "Sign out", Tag = "sign-out", HorizontalAlignment = HorizontalAlignment.Left };
        signOut.Click += (_, _) =>
        {
            _account.SignOut();
            _toast.Show("Signed out of Plex on this PC");
        };
        var refresh = new CouchButton { Content = "Look again", Tag = "look-again", HorizontalAlignment = HorizontalAlignment.Left };
        refresh.Click += (_, _) => _ = _account.RefreshAsync();
        rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { refresh, signOut } });
        foreach (var r in rows.Children) if (r is TextBlock t) t.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _body.Content = Ui.Scroller(rows, horizontal: false);
        Control focus = (Control?)first ?? refresh;
        // Made again at the start and end of every look: the cursor stays where it was.
        Dispatcher.UIThread.Post(() => KeptFocus.WhenInFront(this, () => { if (kept?.Back(this) != true) focus.Focus(Avalonia.Input.NavigationMethod.Directional); }), DispatcherPriority.Loaded);
    }
}
