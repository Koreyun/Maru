using System;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Couch.Shell.Host;

/// <summary>
/// The shell's one window: borderless and full screen on the main display (on the couch that
/// is the TV, the only display). Position is in physical pixels and the content in
/// device-independent ones, so it fills a 4K TV at any Windows scaling.
/// Focus rules: the window never makes itself always-on-top, and it only comes to
/// the front when the agent says ShowYourself, never by itself, so it cannot steal focus from
/// a game that is starting.
/// </summary>
public sealed class ShellWindow : Window
{
    private readonly bool _windowed;

    /// <param name="windowed">A desk test (ShellHost.DeskTestArg): an ordinary 1920 x 1080 window, never full screen.</param>
    public ShellWindow(NavigationFrame frame, bool windowed = false)
    {
        _windowed = windowed;
        Title = Couch.Core.Brand.AppName;
        Icon = LoadIcon();
        WindowDecorations = windowed ? WindowDecorations.Full : WindowDecorations.None;
        WindowStartupLocation = windowed ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        CanResize = windowed;
        Frame = frame;
        Content = frame;
        Styles.Add(FocusVisual.NoFocusRings());
        if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(this, KeepAppCommands);
        // The theme's base colour under everything, never the toolkit's grey: a frame drawn before
        // the pages (shown again after a game) is the same near-black as the pages.
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BgBase");
        if (windowed)
        {
            Width = Couch.Core.Design.DesignTokens.ReferenceWidth;
            Height = Couch.Core.Design.DesignTokens.ReferenceHeight;
        }
        else PlaceOnMainDisplay();
    }

    public NavigationFrame Frame { get; }

    /// <summary>A browser key the shell reads as a button was kept from Windows (the command, Core Input/AppCommands).</summary>
    public event Action<int>? AppCommandKept;

    /// <summary>
    /// Browser Search, Home and Back are buttons here (Input/KeyMap); answered by this window,
    /// Windows does not also open Windows Search or the web browser over Maru (AppCommands).
    /// </summary>
    private IntPtr KeepAppCommands(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!Couch.Core.Input.AppCommands.Keep(msg, lParam.ToInt64())) return IntPtr.Zero;
        handled = true;
        AppCommandKept?.Invoke(Couch.Core.Input.AppCommands.Command(lParam.ToInt64()));
        return new IntPtr(1);
    }

    /// <summary>Maru's mark (src/Couch.Agent/maru.ico, linked into the shell's assets), or none if it cannot be read.</summary>
    public static WindowIcon? LoadIcon()
    {
        try { return new WindowIcon(AssetLoader.Open(new Uri("avares://Maru/Assets/maru.ico"))); }
        catch { return null; }
    }

    /// <summary>Moves to the main display and goes full screen there (full screen covers the taskbar).</summary>
    public void PlaceOnMainDisplay()
    {
        if (_windowed) return;

        if (Screens.Primary is { } main)
        {
            // Already full screen there (shown again after a game or a web app): leave it. Going to
            // Normal and back resized the window on screen, a flash of the desk round a smaller window.
            var size = new Avalonia.PixelSize((int)Math.Round(ClientSize.Width * RenderScaling), (int)Math.Round(ClientSize.Height * RenderScaling));
            if (!NeedsPlacing(WindowState, Position, size, main.Bounds)) return;
            if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
            Position = main.Bounds.Position;
        }
        WindowState = WindowState.FullScreen;
    }

    /// <summary>
    /// Only a window that is not full screen covering the main display exactly is placed again (it
    /// goes Normal for a moment): after a display switch (the desk's 1440p to the TV's 4K at the
    /// same corner) the size differs, so it still is.
    /// </summary>
    public static bool NeedsPlacing(WindowState state, Avalonia.PixelPoint position, Avalonia.PixelSize size, Avalonia.PixelRect main) =>
        state != WindowState.FullScreen || position != main.Position || size != main.Size;

    /// <summary>ShowYourself from the agent: visible, full screen on the main display, in front.</summary>
    public void ShowFromAgent()
    {
        if (!IsVisible) Show();
        PlaceOnMainDisplay();
        Activate();
    }

    /// <summary>
    /// A game the shell launched is running: get out of its way. Hiding never takes focus and
    /// never makes anything topmost, so the starting game keeps the front.
    /// </summary>
    public void StepAsideForGame() => Hide();

    /// <summary>
    /// The game has ended (its processes, after the hand-off wait, not just its window), so
    /// there is nothing left to steal focus from: come back, full screen, in front.
    /// </summary>
    public void ReturnAfterGame() => ShowFromAgent();
}
