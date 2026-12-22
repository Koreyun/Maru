using System.Text.RegularExpressions;
using Avalonia.Controls;
using Couch.Core.Input;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Home;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// rc.11 hid the hint bar with no controller connected (its glyphs name buttons nobody holds).
/// The overnight UX sweep found the places it missed: the player's paused hints (a bar that never
/// fades counted as a gallery bar and always showed), the player's "B to keep watching", the
/// quick menu's footer, the web app shelf's "Hold View and Start", and two sentences that named
/// Xbox letters on any pad. And the bar now comes back the moment a pad connects.
/// </summary>
public class HintsWithoutControllerTests
{
    private static void WithPad(bool connected, Action test)
    {
        bool was = CouchHintBar.PadConnected, show = CouchHintBar.ShowWithoutPads;
        try
        {
            CouchHintBar.ShowWithoutPads = false;
            CouchHintBar.PadConnected = connected;
            test();
        }
        finally
        {
            CouchHintBar.PadConnected = was;
            CouchHintBar.ShowWithoutPads = show;
        }
    }

    private static readonly IReadOnlyList<ButtonHint> Some = [new(HintButton.A, "Play"), new(HintButton.B, "Back")];

    [Fact]
    public void The_bar_hides_with_no_controller_and_comes_back_at_once_when_one_connects() => Headless.Run(() => WithPad(false, () =>
    {
        var bar = new CouchHintBar { Hints = Some, Transitions = null };
        var window = Headless.Show(new Panel { Children = { bar } });
        try
        {
            Assert.False(bar.IsVisible);
            bar.Opacity = 0; // it had faded before the pad went
            CouchHintBar.PadConnected = true;
            Assert.True(bar.IsVisible);
            Assert.Equal(1, bar.Opacity); // back without waiting for a press
        }
        finally { window.Close(); }
    }));

    [Fact]
    public void The_players_paused_hints_never_fade_but_still_hide_with_no_controller() => Headless.Run(() => WithPad(false, () =>
    {
        // PlayerOverlayView's bar: FadeWhenIdle off (it shows and hides with the overlay).
        var bar = new CouchHintBar { FadeWhenIdle = false, Hints = Some };
        var window = Headless.Show(new Panel { Children = { bar } });
        try
        {
            Assert.False(bar.IsVisible);
            CouchHintBar.PadConnected = true;
            Assert.True(bar.IsVisible);
        }
        finally { window.Close(); }
    }));

    [Fact]
    public void Gallery_bars_and_captures_show_their_hints_whatever_is_connected() => Headless.Run(() => WithPad(false, () =>
    {
        var gallery = new CouchHintBar { FadeWhenIdle = false, IgnorePads = true, Hints = Some };
        var frame = new CouchHintBar { Hints = Some };
        var window = Headless.Show(new Panel { Children = { gallery, frame } });
        try
        {
            Assert.True(gallery.IsVisible);
            Assert.False(frame.IsVisible);
            CouchHintBar.ShowWithoutPads = true; // --capture-*, --gallery
            Assert.True(frame.IsVisible);
        }
        finally { window.Close(); }
    }));

    [Fact]
    public void A_line_that_names_a_button_follows_the_pad_and_its_family() => Headless.Run(() => WithPad(false, () =>
    {
        var line = CouchHintBar.PadOnly(new TextBlock(), f => $"{CouchButtonGlyph.WordFor(HintButton.B, f)} to keep watching");
        var window = Headless.Show(new Panel { Children = { line } });
        var family = CouchButtonGlyph.Family;
        try
        {
            Assert.False(line.IsVisible);
            CouchHintBar.PadConnected = true;
            Assert.True(line.IsVisible);
            CouchButtonGlyph.Family = PadFamily.PlayStation;
            CouchHintBar.FamilyChanged();
            Assert.Equal("Circle to keep watching", line.Text);
        }
        finally
        {
            CouchButtonGlyph.Family = family;
            window.Close();
        }
    }));

    [Fact]
    public void The_web_app_shelf_names_the_pads_own_buttons_and_none_with_no_controller()
    {
        Assert.Equal("Opens full screen.", HomePage.AppDescriptionFor(PadFamily.Xbox, padConnected: false));
        // No pad reports its Guide, PS or Home button to Maru, so no line may tell anyone to press it.
        foreach (var family in Enum.GetValues<PadFamily>())
            Assert.DoesNotMatch("Guide|PS button|Home button", HomePage.AppDescriptionFor(family, true));
        Assert.Contains("View and Start", HomePage.AppDescriptionFor(PadFamily.Xbox, true));
        Assert.Contains("Create and Options", HomePage.AppDescriptionFor(PadFamily.PlayStation, true));
    }

    [Fact]
    public void No_screen_sentence_names_a_button_by_a_fixed_letter()
    {
        // "Press X on a game", "press B to leave", "B to keep watching": Xbox letters on any pad,
        // shown with no pad at all. Such lines are built with CouchHintBar.PadOnly and WordFor.
        string root = Repo.Root;
        var rule = new Regex(@"""(?:[^""]*\b[Pp]ress (A|B|X|Y|LB|RB|Start|View)\b[^""]*|(A|B|X|Y) to [a-z][^""]*)""");
        var found = new List<string>();
        foreach (var folder in new[] { "Pages", "Host", "QuickMenu", "Controls" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Couch.Shell", folder), "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal)) continue;
                if (rule.IsMatch(lines[i])) found.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {code}");
            }
        }
        Assert.Empty(found);
    }

    [Fact]
    public void Glyphs_that_are_gone_are_not_remembered_without_end() => Headless.Run(() =>
    {
        // An evening of hint changes: every change makes new glyphs, and the old ones go.
        for (int round = 0; round < 20; round++)
        {
            MakeGlyphs(500);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        MakeGlyphs(1);
        Assert.True(CouchButtonGlyph.Remembered < 2000, $"{CouchButtonGlyph.Remembered} glyphs remembered after 10,001 were made and dropped");
    });

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void MakeGlyphs(int count)
    {
        for (int i = 0; i < count; i++) _ = new CouchButtonGlyph { Button = HintButton.A };
    }
}
