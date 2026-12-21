using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The premium polish pass (night/premium-polish, 2026-11-19), each rule on the real controls:
/// focus colours fade with the lift, A dips the control, tiles
/// without art take their title's hue and art arriving late fades in, progress eases, empty
/// states say what is missing, and every transition's timing is a motion token.
/// </summary>
public class PremiumPolishTests
{
    private static WriteableBitmap Art() => new(new PixelSize(16, 24), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static T Part<T>(Control c, string name) where T : Visual =>
        c.GetVisualDescendants().OfType<T>().First(v => (v as StyledElement)?.Name == name);

    [Fact]
    public void A_focused_controls_fill_and_words_fade_with_the_lift_never_in_one_frame() => Headless.Run(() =>
    {
        var button = new CouchButton { Content = "Play" };
        var window = Headless.Show(new StackPanel { Children = { button } });
        try
        {
            var fills = (button.Transitions ?? []).OfType<BrushTransition>().ToList();
            Assert.Contains(fills, t => t.Property == Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty);
            Assert.Contains(fills, t => t.Property == Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty);
            Assert.All(fills, t =>
            {
                Assert.Equal(T.Motion.FocusFill.Duration, t.Duration);
                Assert.False(t.Easing is CouchEasing { Kind: T.Easing.Spring }, "a colour never springs");
            });
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_toggle_track_takes_the_accent_with_a_fade() => Headless.Run(() =>
    {
        var row = new CouchToggleRow { Title = "Reduce motion", Width = 600 };
        var window = Headless.Show(new StackPanel { Children = { row } });
        try
        {
            var track = Part<Border>(row, "PART_Track");
            var t = Assert.Single((track.Transitions ?? []).OfType<BrushTransition>());
            Assert.Equal(T.Motion.FocusFill.Duration, t.Duration);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_dips_the_focused_control_and_it_lifts_again() => Headless.Run(() =>
    {
        var button = new CouchButton { Content = "Play" };
        button.Classes.Add("focus-preview");
        var resting = new CouchButton { Content = "Details" };
        var window = Headless.Show(new StackPanel { Children = { button, resting } });
        try
        {
            Assert.True(FocusFeedback.Press(button));
            Assert.True(button.IsPressing);
            Headless.Settle();
            // A control without the focus look never dips.
            Assert.False(FocusFeedback.Press(resting));
            Assert.False(resting.IsPressing);
            Headless.Until(() => !button.IsPressing);
            Assert.False(button.IsPressing); // the dip is gone: the style's lift again
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_tile_without_art_is_an_ink_card_with_its_name_under_a_wood_mark() => Headless.Run(() =>
    {
        var tile = new CouchTile { Title = "Hollow Knight" };
        var media = new CouchMediaTile { Title = "Hollow Knight" };
        var action = new CouchTile { Title = "Surprise me" };
        action.Classes.Add("action");
        var loading = EmptyStateView.Placeholder(new CouchTile());
        var window = Headless.Show(new StackPanel { Children = { tile, media, action, loading } });
        try
        {
            foreach (var t in new CouchTile[] { tile, media })
            {
                Assert.Same(t.FindResource("TilePlaceholder"), t.Background);
                var mark = Part<Border>(t, "PART_Mark");
                Assert.True(mark.IsVisible);
                Assert.Same(t.FindResource("WoodBrush"), mark.Background);
                Assert.True(Part<TextBlock>(t, "PART_Title").IsEffectivelyVisible);
            }
            Assert.False(Part<Border>(action, "PART_Mark").IsVisible); // an action tile has its icon there
            Assert.False(Part<Border>(loading, "PART_Mark").IsVisible); // a first-scan placeholder is bare ink: loading, not a game
            tile.Source = Art();
            Headless.Settle();
            Assert.False(Part<Border>(tile, "PART_Mark").IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Art_there_when_a_tile_is_built_shows_at_once_and_art_arriving_later_fades_in() => Headless.Run(() =>
    {
        var ready = new CouchTile { Title = "Ready", Source = Art() };
        var late = new CouchTile { Title = "Late" };
        var window = Headless.Show(new StackPanel { Children = { ready, late } });
        try
        {
            Assert.Null(Part<Image>(ready, "PART_Art").Transitions);
            Thread.Sleep(80); // on screen a few frames with its placeholder
            late.Source = Art();
            var fade = Assert.Single(Part<Image>(late, "PART_Art").Transitions ?? []);
            Assert.Equal(CouchMotion.ArtInTime, ((TransitionBase)fade).Duration);
            // Past its end in one go, not looked at in between: here a timer goes off at the first look after it
            // is due, or not at all (no loop runs), so however slow the PC is the fade is over by then.
            Thread.Sleep(T.Motion.ArtIn.Duration + TimeSpan.FromMilliseconds(120));
            Headless.Settle();
            var art = Part<Image>(late, "PART_Art");
            Assert.Null(art.Transitions); // done: the style's opacity again
            Assert.Equal(1, art.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void The_players_bar_follows_the_film_at_once_and_reduced_motion_never_eases() => Headless.Run(() =>
    {
        var player = new CouchProgressBar { Width = 400, Value = 0.2, Eases = false };
        var tileBar = new CouchProgressBar { Width = 400, Value = 0.2 };
        var window = Headless.Show(new StackPanel { Children = { player, tileBar } });
        try
        {
            player.Value = 0.8;
            Assert.Equal(0.8, player.ShownValue, 6);
            Looks.With("reduced-motion", () =>
            {
                tileBar.Value = 0.6;
                Assert.Equal(0.6, tileBar.ShownValue, 6);
            });
        }
        finally { window.Close(); }
    });

    [Fact]
    public void An_empty_page_says_what_is_missing_in_its_medallion() => Headless.Run(() =>
    {
        Assert.Equal("IconLibrary", States.NothingYet(canRefresh: true).IconKey);
        Assert.Equal("IconMaru", States.NothingYet(canRefresh: false).IconKey);
        Assert.Equal("IconSearch", States.NoSearchResults("zz").IconKey);
        Assert.Equal("IconFilm", new EmptyState("No media folders yet", "Add one in Settings.", NoticeKind.Info, EmptyAction.OpenSettings).IconKey);
        var notice = EmptyStateView.Build(States.NothingYet(canRefresh: true), _ => { });
        var window = Headless.Show(new Panel { Children = { notice } });
        try
        {
            var icon = Part<PathIcon>(notice, "PART_Icon");
            Assert.Same(notice.FindResource("IconLibrary"), icon.Data);
            Assert.Equal(T.Size.NoticeMedallion, Part<Border>(notice, "PART_Medallion").Bounds.Width);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Toasts_menus_and_the_hint_bar_fade_with_an_ease_and_only_movement_springs() => Headless.Run(() =>
    {
        static bool Springs(Transitions? ts, AvaloniaProperty p) =>
            (ts ?? []).OfType<TransitionBase>().Any(t => t.Property == p && t.Easing is CouchEasing { Kind: T.Easing.Spring });
        var toast = new CouchToast { Content = "Controller 2 connected" };
        var sheet = new CouchSheet("Menu", "Maru", [new MenuChoice("Home", null, () => { })]);
        var bar = new CouchHintBar();
        var window = Headless.Show(new Panel { Children = { toast, sheet, bar } });
        try
        {
            toast.IsOpen = true;
            sheet.Open();
            Assert.False(Springs(toast.Transitions, Visual.OpacityProperty));
            Assert.True(Springs(toast.Transitions, Visual.RenderTransformProperty)); // it still grows on the spring
            Assert.False(Springs(sheet.Transitions, Visual.OpacityProperty));
            Assert.True(Springs(sheet.Transitions, Visual.RenderTransformProperty));
            Assert.False(Springs(bar.Transitions, Visual.OpacityProperty));
            // A dialog too: its spring past 1 drew the card almost clear, a black flash on every message box.
            var dialog = new CouchDialog { Title = "Exit to desktop?" };
            dialog.IsOpen = true;
            Assert.False(Springs(dialog.Transitions, Visual.OpacityProperty));
            Assert.True(Springs(dialog.Transitions, Visual.RenderTransformProperty));
            foreach (var t in dialog.Transitions!.OfType<TransitionBase>().Where(t => t.Property == Visual.OpacityProperty))
                for (double p = 0; p <= 1; p += 0.01) Assert.InRange(t.Easing.Ease(p), 0, 1); // never past fully shown
        }
        finally { window.Close(); }
    });

    [Fact]
    public void The_shelf_lays_a_logo_by_its_ink_and_a_logo_not_yet_judged_as_it_is() => Headless.Run(() =>
    {
        var shelf = new TopShelf();
        var judged = Art();
        LogoTrim.Record(judged, new PixelRect(2, 3, 10, 12));
        shelf.Logo = judged;
        var crop = Assert.IsType<CroppedBitmap>(shelf.ShownLogo);
        Assert.Equal(new PixelRect(2, 3, 10, 12), crop.SourceRect);
        Assert.Same(crop, LogoTrim.Of(judged)); // one crop per picture, made once
        var unjudged = Art();
        shelf.Logo = unjudged;
        Assert.Same(unjudged, shelf.ShownLogo);
        shelf.Logo = null;
        Assert.Null(shelf.ShownLogo);
    });

    [Fact]
    public void Times_that_count_use_tabular_figures() => Headless.Run(() =>
    {
        var text = new TextBlock { Text = "1:09:11" };
        text.Classes.Add("caption");
        text.Classes.Add("numeric");
        var window = Headless.Show(new StackPanel { Children = { text } });
        try
        {
            var features = Assert.IsType<FontFeatureCollection>(text.FontFeatures);
            Assert.Contains(features, f => f.Tag == "tnum" && f.Value == 1);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Every_transition_in_the_shell_takes_its_timing_from_the_motion_tokens()
    {
        // A duration or curve written on a screen or control is a one-off motion: every one comes
        // from CouchMotion (the tokens). The page change's fallback curve and the frame's scrim
        // (driven frame by frame, owned by the "Return home?" work) are the two known exceptions.
        string shell = Path.Combine(Repo.Root, "src", "Couch.Shell");
        var rule = new Regex(@"Duration\s*=\s*(TimeSpan\.|new\s)|Duration=""\d|\b(Cubic|Sine|Quadratic|Quartic|Quintic|Circular|Exponential|Back|Elastic|Bounce|Linear|Spline)Eas\w*\(");
        string[] allowed = [Path.Combine("Design", "CouchMotion.cs"), Path.Combine("Host", "PageFadeTransition.cs"), Path.Combine("Host", "NavigationFrame.cs")];
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(shell, "*.*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(shell, file);
            if (rel.StartsWith("obj", StringComparison.Ordinal) || rel.StartsWith("bin", StringComparison.Ordinal) || allowed.Contains(rel)) continue;
            if (!file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".axaml", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i];
                int comment = code.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0 && !code[..comment].Contains('"')) code = code[..comment];
                if (rule.IsMatch(code)) found.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
                // XAML transitions: Duration and Easing from CouchMotion only.
                if (file.EndsWith(".axaml", StringComparison.Ordinal) && Regex.IsMatch(code, @"\b(Duration|Easing)=""") && !code.Contains("CouchMotion.", StringComparison.Ordinal))
                    found.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.Empty(found);
    }
}
