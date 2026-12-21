using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Media.Spotify;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Music;

/// <summary>
/// Settings › Spotify, and where the Music tab sends a person who is signed out. Done once at the
/// desk: Spotify's own page opens in this PC's browser, so no password is typed here or passes
/// through Maru, and this page notices by itself when it is done. A public build has no client ID
/// (Spotify lets only a few people use each), so the steps to make one come first there.
/// </summary>
public sealed class MusicSignInPage : UserControl, Couch.Shell.Host.IInkFoot
{
    public const string Help = "Play your Spotify from the Music tab. Sign in once, at the desk, in this PC's browser. It needs Spotify Premium.";

    private readonly MusicSession _music;
    private readonly IApiKeys _keys;
    private readonly SettingsContext? _settings;
    private readonly Action<string> _open;
    private readonly PageToast _toast = new();
    private readonly ContentControl _body = new();
    private readonly TextBlock _status = Ui.Text("", "body secondary");
    private CancellationTokenSource? _waiting;

    /// <param name="settings">For typing the client ID (null: screenshots).</param>
    /// <param name="open">Opens a web address in the browser; a fake in tests.</param>
    public MusicSignInPage(MusicSession music, IApiKeys keys, SettingsContext? settings, Action<string>? open = null)
    {
        _music = music;
        _keys = keys;
        _settings = settings;
        _open = open ?? (address => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose());
        Content = ScreenCanvas.Wrap(new Panel { Children = { EditorLayout.Layout(MusicRoute.SignInName, Help, _body), _toast.View } });
        Ui.KeepFocusInView(this);
    }

    /// <summary>What the page says about the sign-in now (tests).</summary>
    public string Status => _status.Text ?? "";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Leaving the page ends the wait, and with it the one-answer web server.
        _waiting?.Cancel();
        _waiting = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Show()
    {
        var rows = new StackPanel { Spacing = T.Space.M, Margin = EditorLayout.RowsMargin };
        Grid.SetIsSharedSizeScope(rows, true); // the steps' words start on one line
        bool hasId = _music.Client.ClientId is not null;
        CouchButton first;
        _status.Text = "";
        if (_music.SignedIn)
        {
            _status.Text = "Signed in. Spotify asks for this again about every six months.";
            first = Button("Sign in again", SignIn);
            rows.Children.Add(_status);
            rows.Children.Add(Row(first, Button("Sign out", () => { _music.SignOut(); _toast.Show("Signed out of Spotify on this PC"); Show(); }), ClientId("Client ID")));
        }
        else if (hasId)
        {
            first = Button("Open the browser", SignIn, primary: true);
            rows.Children.Add(new CouchNumberedStep("1.", "Sit at the desk and choose Open the browser."));
            rows.Children.Add(new CouchNumberedStep("2.", "Sign in to Spotify there and choose Agree."));
            rows.Children.Add(new CouchNumberedStep("3.", "Open Spotify's own app on this PC once, with the same account. Maru plays through it."));
            rows.Children.Add(Row(first, ClientId("Client ID")));
            rows.Children.Add(_status);
        }
        else
        {
            first = ClientId("Type the client ID");
            rows.Children.Add(new CouchNumberedStep("1.", "Spotify wants everyone to bring a client ID of their own. On a computer, go to developer.spotify.com/dashboard and choose Create app."));
            rows.Children.Add(new CouchNumberedStep("2.", "Any name will do. As the redirect URI, add " + SpotifySignIn.RegisteredRedirect + " and tick Web API."));
            rows.Children.Add(new CouchNumberedStep("3.", "Copy the client ID from the app's settings and type or paste it here."));
            rows.Children.Add(Row(first));
            rows.Children.Add(_status);
        }
        _body.Content = Ui.Scroller(rows, horizontal: false);
        Dispatcher.UIThread.Post(() => first.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    private CouchButton ClientId(string words) => Button(words, () =>
    {
        // What is typed is checked and kept; the ID itself is never logged or shown again.
        if (_settings is null) return;
        TextEntry.Ask(_settings, "Spotify client ID", "", text =>
        {
            string id = text.Trim();
            if (!SpotifyClientId.LooksRight(id)) return "A client ID is 32 letters and numbers";
            try { _keys.Set(ApiKeyNames.SpotifyClientId, id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "This PC could not keep it. Try again"; }
            // A sign-in belongs to the ID it was made with.
            if (_music.SignedIn) _music.SignOut();
            _music.Log.Line("spotify: a client ID was saved");
            return null;
        }, placeholder: "Paste or type the client ID");
    });

    private async void SignIn()
    {
        if (_music.Client.ClientId is not { } id) { Show(); return; }
        _waiting?.Cancel();
        var waiting = _waiting = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        _status.Text = "Waiting for the browser. This page moves on by itself.";
        try
        {
            using var callback = new SpotifyCallback(_music.Log);
            var signIn = new SpotifySignIn(id, callback.Port);
            _open(signIn.Address);
            _music.Log.Line("spotify: the sign-in page was opened in the browser");
            string? code = await callback.WaitAsync(signIn, waiting.Token);
            if (code is null) { _status.Text = "It was turned down in the browser. Nothing was changed."; return; }
            await _music.Client.SignInAsync(signIn, code, waiting.Token);
            if (!ReferenceEquals(_waiting, waiting)) return;
            _toast.Show("Signed in to Spotify", ToastKind.Success);
            Show();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_waiting, waiting)) _status.Text = "That took too long. Choose Open the browser to try again.";
        }
        catch (Exception ex) when (MusicSession.Expected(ex) || ex is SocketException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _music.Log.Warn($"spotify: the sign-in did not work ({ex.GetType().Name}: {ex.Message})");
            _status.Text = ex switch
            {
                SpotifyHttpException or SpotifySignedOutException => "Spotify did not accept the sign-in. Check the client ID and its redirect URI, then try again.",
                System.ComponentModel.Win32Exception or InvalidOperationException => "The browser could not be opened.",
                _ => "Spotify could not be reached. Check the internet connection, then try again.",
            };
        }
    }

    private static CouchButton Button(string words, Action press, bool primary = false)
    {
        var b = Ui.Button(words, press, primary);
        HintText.SetActivate(b, words);
        return b;
    }

    private static StackPanel Row(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Margin = new Thickness(0, T.Space.M, 0, 0) };
        row.Children.AddRange(buttons);
        return row;
    }
}
