using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Design;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Platform.Windows.Sound;
using Couch.Shell.Design.Controls;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// Applies the look-and-feel settings to the running shell, live: the theme and accent, the
/// interface sound levels and the stick tilt. Called at start-up and whenever the settings
/// screen changes one of them; calling it again with the same settings changes nothing.
/// </summary>
public static class ShellAppearance
{
    private static string? _applied;

    /// <summary>The settings whose change is applied at once (the settings screen re-applies on these).</summary>
    public static readonly string[] LiveSettings = ["Theme", "AccentColor", "UiSounds", "UiSoundVolume", "SplashSoundVolume", "FocusTilt", "ControllerRumble", "PadNavigationBeyondXbox", "QuickMenuChord", "QuickMenuButtons", "MusicTab",
        "TextSize", "ReduceMotion", "HighContrast"];

    public static void Apply(CouchSettings s, ILogger? log = null)
    {
        var look = AccessibilityLook.From(s);
        string key = $"{s.Theme}|{s.AccentColor}|{s.UiSounds}|{s.UiSoundVolume}|{s.SplashSoundVolume}|{s.FocusTilt}|{s.ControllerRumble}|{s.PadNavigationBeyondXbox}|{s.QuickMenuChord}|{s.QuickMenuButtons}|{s.MusicTab}|{look.Name}";
        if (key == _applied) return;
        string before = _applied ?? "(defaults)";
        _applied = key;
        ShellAccessibility.Apply(look, log);
        ShellTheme.Apply(T.Themes.Resolve(s.Theme, s.AccentColor));
        ShellSound.Apply(s);
        ShellAccessibility.TiltSetting = s.FocusTilt;
        ControllerFeel.Rumble = s.ControllerRumble;
        ControllerFeel.OtherPadsMove = s.PadNavigationBeyondXbox;
        ControllerFeel.QuickMenuButtons = Couch.Core.Input.PadCombo.ForQuickMenu(s);
        Host.ShellRoutes.MusicTab = s.MusicTab;
        log?.Line($"appearance: {before} -> theme, accent, sounds, tilt, rumble, other pads, music tab, accessibility applied -> {key}");
    }
}

/// <summary>
/// Applies the accessibility look (text size, reduced motion, high contrast) to the running
/// shell, live: the design resources (type scale, line limits, colours), the motion (CouchMotion,
/// the reduced-motion styles, the stick tilt) and the focus outline. Every change is logged
/// with the look before and after. Captures and tests call it directly.
/// </summary>
public static class ShellAccessibility
{
    private static bool _tilt = true;
    private static Avalonia.Styling.Styles? _reducedStyles;
    private static Application? _app;

    /// <summary>The look in use now.</summary>
    public static AccessibilityLook Current { get; private set; } = AccessibilityLook.Standard;

    /// <summary>The FocusTilt setting: the tile leans only when it is on and motion is not reduced.</summary>
    public static bool TiltSetting
    {
        get => _tilt;
        set
        {
            _tilt = value;
            FocusTilt.Enabled = value && Current.Moves;
        }
    }

    public static void Apply(AccessibilityLook look, ILogger? log = null)
    {
        // Applied again for a new application (tests start one per test): its resources start standard.
        if (look == Current && ReferenceEquals(Application.Current, _app)) return;
        if (!ReferenceEquals(Application.Current, _app)) _reducedStyles = null;
        _app = Application.Current;
        var before = Current;
        Current = look;
        CouchMotion.Reduced = look.ReduceMotion;
        FocusTilt.Enabled = _tilt && look.Moves;
        if (Application.Current is { } app)
        {
            foreach (var d in app.Resources.MergedDictionaries.OfType<DesignResources>()) d.ApplyLook(look);
            if (look.ReduceMotion && _reducedStyles is null)
            {
                _reducedStyles = ReducedMotionStyles.Create();
                app.Styles.Add(_reducedStyles);
            }
            else if (!look.ReduceMotion && _reducedStyles is not null)
            {
                app.Styles.Remove(_reducedStyles);
                _reducedStyles = null;
            }
        }
        log?.Line($"accessibility: {before.Name} -> type x{look.TextScale}, motion {(look.Moves ? "full" : "cross-fades only")}, contrast {(look.HighContrast ? "high (AAA, solid glass, focus outline)" : "standard")} -> {look.Name}");
    }
}

/// <summary>
/// The controller's own feel: an optional light rumble on select and at an edge (setting
/// ControllerRumble, off by default). The host gives it the pads' rumble; nothing rumbles while
/// it is off, and every rumble is logged once per kind so the log says it happened.
/// </summary>
public static class ControllerFeel
{
    /// <summary>On only when the setting says so.</summary>
    public static bool Rumble { get; set; }

    /// <summary>PlayStation and Switch pads move around too (setting PadNavigationBeyondXbox, on by default).</summary>
    public static bool OtherPadsMove { get; set; } = true;

    /// <summary>The buttons that open the quick menu, and come back from an app (setting QuickMenuButtons).</summary>
    public static Couch.Core.Input.GamepadButtons QuickMenuButtons { get; set; } = Couch.Core.QuickMenu.QuickMenuChord.Buttons;

    /// <summary>The pads (Platform.Windows XInputGamepad); null in tests and screenshots.</summary>
    public static Couch.Core.Input.IGamepadRumble? Pads { get; set; }

    /// <summary>Select: a firm, short pulse.</summary>
    public static bool Select() => Pulse(0.35, 45);

    /// <summary>An edge: a lighter, shorter one.</summary>
    public static bool Edge() => Pulse(0.2, 35);

    private static bool Pulse(double strength, int ms)
    {
        if (!Rumble || Pads is null) return false;
        Pads.Rumble(strength, System.TimeSpan.FromMilliseconds(ms));
        return true;
    }
}

/// <summary>Switches the application's design resources to a theme (Design/DesignResources).</summary>
public static class ShellTheme
{
    /// <summary>The theme chosen (before the accessibility look: DesignResources.Palette has that).</summary>
    public static T.ThemePalette Current { get; private set; } = T.Themes.Dark;

    public static void Apply(T.ThemePalette palette)
    {
        Current = palette;
        if (Application.Current?.Resources is not { } resources) return;
        foreach (var d in resources.MergedDictionaries.OfType<DesignResources>()) d.ApplyPalette(palette);
    }
}

/// <summary>
/// The shell's sounds: one mixer for every sound (Core MixingSoundPlayer) playing through
/// waveOut on the default device. If that device cannot be opened, the old one-at-a-time
/// PlaySound player takes over (and the log says so).
/// </summary>
public static class ShellSound
{
    private static MixingSoundPlayer? _mixing;
    private static CouchSettings _settings = new();

    /// <summary>Sets up real sound for the shell. Not called for screenshots or with --silent.</summary>
    public static void Install(ILogger log)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(5)) return;
        var output = new WaveOutAudioOutput(line => log.Line(line));
        _mixing = new MixingSoundPlayer(output);
        output.Failed += reason => Dispatcher.UIThread.Post(() =>
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(5)) return;
            log.Line("sound: the mixer could not open the default device; falling back to PlaySound (one sound at a time)");
            FallBack(new WindowsSoundPlayer());
        });
        CouchSounds.Player = _mixing;
        // Surround takes the TV's device in exclusive mode: the mixer lets go of it first, and comes back after.
        Couch.Core.Audio.Surround.SurroundNow.Claiming += () => output.Hold(true);
        Couch.Core.Audio.Surround.SurroundNow.Released += () => output.Hold(false);
        Apply(_settings);
        log.Line("sound: interface sounds go through the mixer (waveOut, default device)");
    }

    public static void Apply(CouchSettings s)
    {
        _settings = s;
        _mixing?.SetLevels(s.UiSounds, s.UiSoundVolume, s.SplashSoundVolume);
        if (_fallback is not null) CouchSounds.Player = s.UiSounds ? _fallback : SilentSoundPlayer.Instance;
    }

    // The player used once the mixer could not open; null while the mixer plays.
    private static ISoundPlayer? _fallback;

    /// <summary>The mixer could not open: this player instead, following Interface sounds as the mixer does.</summary>
    public static void FallBack(ISoundPlayer player)
    {
        _mixing = null;
        _fallback = player;
        Apply(_settings);
    }

    /// <summary>Closes the sound device (at exit).</summary>
    public static void Shutdown()
    {
        _mixing?.Dispose();
        _mixing = null;
        _fallback = null;
    }
}
