using Couch.Core.Design;
using Couch.Shell.Design;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The accessibility looks the page tests run in (AccessibilityLook.Modes, by slug, so a theory
/// case names its look): each text size, high contrast, and all three settings at once.
/// </summary>
internal static class Looks
{
    /// <summary>The looks that change layout or colour: every text size, high contrast, and everything at once.</summary>
    public static readonly string[] Layout = ["standard", "large-text", "larger-text", "high-contrast", "larger-text-reduced-motion-high-contrast"];

    public static AccessibilityLook Find(string slug) => AccessibilityLook.Modes.Single(m => m.Slug == slug);

    /// <summary>Every page case in every look: the look's slug is the case's last argument.</summary>
    public static IEnumerable<object[]> Cross(IEnumerable<object[]> pages, IEnumerable<string>? looks = null) =>
        from p in pages from l in looks ?? Layout select (object[])[.. p, l];

    /// <summary>Runs a test with the look applied to the shell's resources and motion, then puts the standard look back.</summary>
    public static void With(string slug, Action test)
    {
        ShellAccessibility.Apply(Find(slug));
        try { test(); }
        finally { ShellAccessibility.Apply(AccessibilityLook.Standard); }
    }
}
