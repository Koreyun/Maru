using Couch.Core.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Core.Design;

/// <summary>The text size setting's three steps.</summary>
public enum TextSize { Standard, Large, Larger }

/// <summary>
/// The three accessibility settings as one look, and what each does to the tokens: the type
/// scale (text size), the motion tokens (reduced motion) and the theme (high contrast). The
/// shell applies it live (Couch.Shell.Design.ShellAccessibility); the agent's loading screen
/// reads <see cref="ReduceMotion"/> only. Nothing here changes a layout length: the safe area,
/// the hint bar's band, tile sizes and their aspect stay; pages make room by measuring their text.
/// </summary>
public sealed record AccessibilityLook(TextSize TextSize = TextSize.Standard, bool ReduceMotion = false, bool HighContrast = false)
{
    public static readonly AccessibilityLook Standard = new();

    /// <summary>Every combination worth testing on its own: each text size, reduced motion, high contrast, and all three at once.</summary>
    public static readonly IReadOnlyList<AccessibilityLook> Modes =
    [
        Standard,
        new(TextSize.Large),
        new(TextSize.Larger),
        new(ReduceMotion: true),
        new(HighContrast: true),
        new(TextSize.Larger, true, true),
    ];

    public static AccessibilityLook From(CouchSettings s) => new(ParseTextSize(s.TextSize), s.ReduceMotion, s.HighContrast);

    /// <summary>The setting's value ("standard", "large", "larger"); anything else is Standard.</summary>
    public static TextSize ParseTextSize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "large" => TextSize.Large,
        "larger" => TextSize.Larger,
        _ => TextSize.Standard,
    };

    /// <summary>The setting's value for a text size.</summary>
    public static string Id(TextSize size) => size.ToString().ToLowerInvariant();

    /// <summary>A short name for logs, captures and the gallery ("larger, reduced motion, high contrast").</summary>
    public string Name
    {
        get
        {
            var parts = new List<string>();
            if (TextSize != TextSize.Standard) parts.Add(Id(TextSize) + " text");
            if (ReduceMotion) parts.Add("reduced motion");
            if (HighContrast) parts.Add("high contrast");
            return parts.Count == 0 ? "standard" : string.Join(", ", parts);
        }
    }

    /// <summary>The file-name form of <see cref="Name"/> ("larger-text-reduced-motion").</summary>
    public string Slug => Name.Replace(", ", "-").Replace(' ', '-');

    // ---- text size ----

    public double TextScale => TextSize switch
    {
        TextSize.Large => T.Accessibility.LargeScale,
        TextSize.Larger => T.Accessibility.LargerScale,
        _ => 1,
    };

    /// <summary>A type step at this size: size and line height scaled to whole design pixels; weight and tracking (in em) as they are.</summary>
    public T.TypeStep Step(T.TypeStep step) => TextScale == 1 ? step
        : step with { Size = Math.Round(step.Size * TextScale), LineHeight = Math.Round(step.LineHeight * TextScale) };

    /// <summary>The type scale at this size (Caption ... Display).</summary>
    public IReadOnlyList<T.TypeStep> Type => [.. T.Type.All.Select(Step)];

    /// <summary>
    /// A line limit for text in a box of fixed height: the standard limit, or fewer when bigger
    /// lines no longer fit (the shelf's two-line name in its 160 high box is one line at Large).
    /// </summary>
    public int Lines(int standard, double boxHeight, T.TypeStep step) =>
        Math.Clamp((int)Math.Floor((boxHeight + 0.5) / Step(step).LineHeight), 1, standard);

    // ---- motion ----

    /// <summary>
    /// A motion token in this look. With reduced motion every interface motion is the short
    /// cross-fade (ReducedFade: 120 ms, ease-out, never a spring); the loading screen's fades
    /// stay as they are (they are fades already, and they cover the desk).
    /// </summary>
    public T.MotionToken Motion(T.MotionToken token)
    {
        if (!ReduceMotion || token == T.Motion.LoadingIn || token == T.Motion.LoadingOut) return token;
        var fade = T.Accessibility.ReducedFade;
        return token with { Milliseconds = Math.Min(token.Milliseconds, fade.Milliseconds), Easing = fade.Easing };
    }

    /// <summary>Things move in space (lift spring, tilt, slides, grows, glides): off with reduced motion.</summary>
    public bool Moves => !ReduceMotion;

    /// <summary>The busy spinner's speed: slower with reduced motion.</summary>
    public double SpinnerDegreesPerSecond => ReduceMotion ? T.Accessibility.ReducedSpinnerDegreesPerSecond : T.Motion.SpinnerDegreesPerSecond;

    // ---- contrast ----

    /// <summary>The theme in this look (high contrast: ThemePalette.WithHighContrast).</summary>
    public T.ThemePalette Palette(T.ThemePalette theme) => HighContrast && !theme.HighContrast ? theme.WithHighContrast() : theme;

    /// <summary>The outline round the focused control, besides its fill: 4 px in high contrast, none otherwise.</summary>
    public double FocusOutline => HighContrast ? T.Accessibility.FocusOutlineWidth : 0;

    /// <summary>The least contrast body text must reach on everything it is drawn on: AAA in high contrast, AA otherwise.</summary>
    public double BodyContrast => HighContrast ? T.Accessibility.ContrastAAA : 4.5;
}
