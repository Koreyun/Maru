using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// The design system at the desk scale (DesignTokens.Desk), for the one window used with a mouse
/// and keyboard: the tray's settings window (Couch.Shell/Desk). Merged into that window's own
/// resources, it overrides the type, space and radius keys the TV's styles read (Theme.axaml
/// uses them as DynamicResource), so <c>TextBlock.body</c> inside the window is Body at the desk
/// scale and nothing outside it changes. Colours stay the application's (the theme and accent);
/// the desktop controls (Fluent's switch, dropdown, text box, list) are given the same colours,
/// corners and type through Fluent's own keys.
/// </summary>
public sealed class DeskResources : ResourceDictionary
{
    public DeskResources() : this(ShellTheme.Current) { }

    public DeskResources(T.ThemePalette palette)
    {
        foreach (var step in T.Desk.Type)
        {
            this[$"Type{step.Name}Size"] = step.Size;
            this[$"Type{step.Name}LineHeight"] = step.LineHeight;
            this[$"Type{step.Name}Tracking"] = step.TrackingEm * step.Size;
        }
        foreach (var s in T.Desk.Space) this["Space" + s.Name] = s.Value;
        foreach (var r in T.Desk.Radius) this["Radius" + r.Name] = new CornerRadius(r.Value);

        // Fluent's controls: the body size, the desk's small corner, the theme's layers and accent.
        var body = T.Desk.Step(T.Type.Body);
        this["ControlContentThemeFontSize"] = body.Size;
        this["ControlCornerRadius"] = new CornerRadius(T.Desk.Corner.Cover);
        this["OverlayCornerRadius"] = new CornerRadius(T.Desk.Corner.Card);
        ApplyPalette(palette);
    }

    /// <summary>The theme's colours for Fluent's controls (called again when Theme or AccentColor changes).</summary>
    public void ApplyPalette(T.ThemePalette palette)
    {
        var accent = DesignResources.ToColor(palette.Accent);
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
                     "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
            this[key] = accent;
        var control = new SolidColorBrush(DesignResources.ToColor(palette.BgControl));
        var overlay = new SolidColorBrush(DesignResources.ToColor(palette.BgOverlay));
        var raised = new SolidColorBrush(DesignResources.ToColor(palette.BgRaised));
        var edge = new SolidColorBrush(DesignResources.ToColor(palette.GlassEdge));
        foreach (var key in new[] { "TextControlBackground", "ComboBoxBackground", "ButtonBackground", "NumericUpDownBackground" }) this[key] = control;
        foreach (var key in new[] { "TextControlBackgroundPointerOver", "ComboBoxBackgroundPointerOver", "ButtonBackgroundPointerOver" }) this[key] = overlay;
        this["TextControlBackgroundFocused"] = raised;
        this["ComboBoxDropDownBackground"] = overlay;
        foreach (var key in new[] { "TextControlBorderBrush", "ComboBoxBorderBrush", "ButtonBorderBrush" }) this[key] = edge;
        // The list of sections on the left: the selected one in the raised layer with the accent's bar.
        this["DeskSelectedFill"] = raised;
        this["DeskRule"] = edge;
    }
}
