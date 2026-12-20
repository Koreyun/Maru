namespace Couch.Core.Settings;

/// <summary>
/// The accessibility settings (Look and feel): text size, reduced motion and high contrast.
/// Each is applied live by the shell (Couch.Shell.Design.ShellAppearance) and shown in the
/// gallery's Accessibility page; Core's AccessibilityLook turns them into tokens. Not in the
/// prototype.
/// </summary>
public sealed partial class CouchSettings
{
    /// <summary>Every step of the type scale at x1 (standard), x1.15 (large) or x1.3 (larger); pages reflow.</summary>
    [SettingInfo(SettingGroup.Look, "Text size", "Bigger words on every screen, for a big room or tired eyes. Pages make room for them.", Choices = ["standard|Standard", "large|Large", "larger|Larger"])]
    public string TextSize { get; init; } = "standard";

    /// <summary>No tilt, lift spring or slides: every change is a short cross-fade, and the loading spinner turns slowly.</summary>
    [SettingInfo(SettingGroup.Look, "Reduce motion", "No tilting, springing or sliding. Things fade quickly instead.")]
    public bool ReduceMotion { get; init; }

    /// <summary>Text at full white, stronger shade behind words over pictures, solid panels, an outline round the focus.</summary>
    [SettingInfo(SettingGroup.Look, "High contrast", "Brighter words, darker shade behind them, solid panels and an outline round what is chosen.")]
    public bool HighContrast { get; init; }
}
