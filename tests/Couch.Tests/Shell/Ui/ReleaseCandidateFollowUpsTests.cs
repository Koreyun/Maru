using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Core.Install;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using static Couch.Tests.Shell.Games.GamesTestData;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The release candidate check's follow-ups (docs/DESIGN-REVIEW.md, "Release candidate check
/// (1.0.0-rc.1)"), each as a rule of the design system.
/// </summary>
public class ReleaseCandidateFollowUpsTests
{
    private static List<Border> Items(int count, double height) =>
        Enumerable.Range(0, count).Select(_ => new Border { Height = height, Background = Brushes.Gray, Focusable = true }).ToList();

    private static ScrollViewer Scroller(Control content, double height) =>
        new() { Content = content, Height = height, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };

    // ---- 1. grids scroll by whole rows: nothing cut under the chips, no gap ----

    [Theory]
    // viewport 800, extent 3000, pitch 445 (381 + 64), rows start 64 down, foot reserve 96
    [InlineData(64, 445, 0)]        // the first row: no scroll
    [InlineData(509, 890, 445)]     // the second row: the anchor rounds to one whole row
    [InlineData(954, 1335, 890)]    // the third: two whole rows
    [InlineData(2289, 2670, 1780)]  // near the end: never past the last whole-row stop
    public void A_grid_stops_only_on_whole_rows(double top, double bottom, double expected)
    {
        double y = Couch.Core.Design.ScrollRule.GridRows(800, 3000, top, bottom, T.Motion.ScrollAnchorVertical, 445, 96);
        Assert.Equal(expected, y);
        Assert.Equal(0, y % 445);
    }

    [Theory]
    [InlineData(64, 445)]
    [InlineData(509, 890)]
    [InlineData(1399, 1780)]
    [InlineData(2289, 2670)]
    public void The_focused_row_is_always_wholly_in_view_above_the_foot(double top, double bottom)
    {
        const double viewport = 800, pitch = 445, foot = 96;
        double content = 64 + 6 * pitch - 64; // six rows
        double extent = content + Couch.Core.Design.ScrollRule.GridFoot(viewport, content, pitch, foot);
        Assert.Equal(0, (extent - viewport) % pitch, 6); // the end is a whole-row stop too
        double y = Couch.Core.Design.ScrollRule.GridRows(viewport, extent, top, bottom, T.Motion.ScrollAnchorVertical, pitch, foot);
        Assert.Equal(0, y % pitch);
        Assert.True(top >= y && bottom <= y + viewport - foot, $"row {top}-{bottom} at offset {y}");
    }

    [Fact]
    public void The_games_grid_rests_with_a_whole_row_under_the_chips_and_hides_nothing() => Headless.Run(() =>
    {
        // Screen 10: a row cut by a hard edge under the chips, then a row-sized gap where it was hidden.
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(new GamesContext { Library = State(Enumerable.Range(1, 60).Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"))).ToArray()) }), ShellRoutes.Games);
        var sv = page.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is WrapPanel);
        var grid = (WrapPanel)sv.Content!;
        double pitch = FocusScroller.RowPitch(sv);
        Assert.Equal(T.Size.GridTileHeight + T.Size.TileRowGap, pitch);
        bool moved = false;
        for (int i = 0; i < 14; i++)
        {
            bool down = i < 10;
            ui.Press(down ? NavAction.Down : NavAction.Up);
            Headless.Settle();
            moved |= sv.Offset.Y > 0;
            Assert.True(Math.Abs(sv.Offset.Y / pitch - Math.Round(sv.Offset.Y / pitch)) < 1e-6, $"offset {sv.Offset.Y} is a whole number of rows");
            foreach (var tile in grid.Children)
            {
                double top = tile.TranslatePoint(default, sv)!.Value.Y;
                Assert.False(ScrollEdgeFade.IsCutAt(top, top + tile.Bounds.Height, 0), $"a cover cut at the top at offset {sv.Offset.Y}");
                Assert.Equal(1, tile.Opacity); // nothing hidden: no gap
            }
            var focused = (Control)ui.Focused!;
            double ft = focused.TranslatePoint(default, sv)!.Value.Y;
            Assert.True(ft >= 0 && ft + focused.Bounds.Height <= sv.Viewport.Height - T.Size.HintBarFade + 0.5, $"the focused cover is in view at offset {sv.Offset.Y}");
        }
        Assert.True(moved, "the grid scrolled");
        Assert.Equal(0, (sv.Extent.Height - sv.Viewport.Height) % pitch, 3); // its end is a whole-row stop
    });
    // ---- 2. a list's foot: the row cut at the bottom ----

    [Fact]
    public void A_row_cut_at_the_bottom_of_a_list_is_hidden_unless_it_has_the_focus() => Headless.Run(() =>
    {
        // Screen 29: the last row faded, but its letters were still sliced by the list's end.
        var items = Items(8, T.Size.RowHeight);
        var list = new StackPanel { Spacing = T.Space.S };
        foreach (var i in items) list.Children.Add(i);
        double pitch = T.Size.RowHeight + T.Space.S;
        var sv = Scroller(list, 3.5 * pitch);
        ScrollEdgeFade.Attach(sv);
        var window = Headless.Show(sv);
        try
        {
            Headless.Settle();
            Assert.All(items.Take(3), i => Assert.Equal(1, i.Opacity));
            Assert.Equal(0, items[3].Opacity); // half in the viewport: hidden, not sliced
            Assert.All(items.Skip(4), i => Assert.Equal(1, i.Opacity)); // wholly below: not this rule's
            // The cursor moving onto it shows it at once, before any scroll brings it in.
            items[3].Focus();
            Headless.Settle();
            Assert.Equal(1, items[3].Opacity);
            // Scrolled to the end: nothing is cut, everything shows.
            items[0].Focus();
            sv.Offset = new Vector(0, sv.Extent.Height - sv.Viewport.Height);
            Headless.Settle();
            foreach (var i in items)
            {
                double top = i.TranslatePoint(default, sv)!.Value.Y;
                bool cut = ScrollEdgeFade.IsCutAt(top, top + i.Bounds.Height, 0) || ScrollEdgeFade.IsCutAt(top, top + i.Bounds.Height, sv.Viewport.Height);
                Assert.Equal(cut ? 0 : 1, i.Opacity);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_section_taller_than_the_list_shows_its_lines_and_hides_only_the_cut_one() => Headless.Run(() =>
    {
        // Setup's "Show the details" (overnight UI polish moved setup to this rule, 2026-12-08): the
        // details are one section of 20 lines, taller than the list, so the section was cut at all
        // times and hidden whole; the button opened nothing to see.
        var toggle = new Border { Height = T.Size.RowHeight, Focusable = true };
        var lines = Items(20, 30);
        var details = new StackPanel { Spacing = T.Space.S };
        foreach (var l in lines) { l.Focusable = false; details.Children.Add(l); }
        var list = new StackPanel { Spacing = T.Space.S, Children = { toggle, details } };
        double pitch = 30 + T.Space.S;
        var sv = Scroller(list, T.Size.RowHeight + T.Space.S + 6.5 * pitch);
        ScrollEdgeFade.Attach(sv);
        var window = Headless.Show(sv);
        try
        {
            toggle.Focus();
            Headless.Settle();
            Assert.Equal(1, details.Opacity);
            Assert.All(lines.Take(6), l => Assert.Equal(1, l.Opacity));
            Assert.Equal(0, lines[6].Opacity); // the one the list's end cuts
            // Scrolled half way: the lines in view show, the ones cut at either end do not.
            sv.Offset = new Vector(0, (sv.Extent.Height - sv.Viewport.Height) / 2);
            Headless.Settle();
            Assert.Equal(1, details.Opacity);
            Assert.Contains(lines, l => l.Opacity == 1 && l.TranslatePoint(default, sv)!.Value.Y >= 0);
            foreach (var l in lines)
            {
                double top = l.TranslatePoint(default, sv)!.Value.Y;
                bool cut = ScrollEdgeFade.IsCutAt(top, top + l.Bounds.Height, 0) || ScrollEdgeFade.IsCutAt(top, top + l.Bounds.Height, sv.Viewport.Height);
                if (cut) Assert.Equal(0, l.Opacity);
                else if (top >= 0 && top + l.Bounds.Height <= sv.Viewport.Height) Assert.Equal(1, l.Opacity);
            }
        }
        finally { window.Close(); }
    });

    // ---- 3. Settings: the open group is in view ----

    [Fact]
    public void The_settings_groups_scroll_so_the_open_group_shows() => Headless.Run(() =>
    {
        // Screens 30 and 33: Look and feel and Advanced were open, below the end of the list.
        foreach (var group in Enum.GetValues<SettingGroup>())
        {
            using var ui = new ShellUi();
            var page = new SettingsPage(new SettingsContext { Store = new MemorySettingsStore(TestPc.Settings), Capture = true });
            page.ShowGroup(group); // as a screenshot or a remembered group opens it: no cursor on it
            ui.Show(page, ShellRoutes.Settings);
            Headless.Settle();
            Assert.True(page.GroupInView(group, clearOfFades: true), $"{group} is open and in clear view");
        }
    });

    [Fact]
    public void Opening_a_group_from_its_rows_keeps_it_in_view() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = new SettingsPage(new SettingsContext { Store = new MemorySettingsStore(TestPc.Settings), Capture = true });
        ui.Show(page, ShellRoutes.Settings);
        page.ShowGroup(SettingGroup.Profiles);
        Headless.Settle();
        Assert.True(page.GroupInView(SettingGroup.Profiles));
        page.ShowGroup(SettingGroup.PictureAndTv);
        Headless.Settle();
        Assert.True(page.GroupInView(SettingGroup.PictureAndTv));
    });

    // ---- 4. Setup: a row's note at its right ----

    [Fact]
    public void A_toggle_rows_note_sits_at_its_right_as_a_list_rows_value_does() => Headless.Run(() =>
    {
        // Screen 40 put "Main display now" beside the name; 39 and 41 put it at the right.
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(), Capture = true };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        page.ShowStep(SetupStep.DeskScreens);
        using var ui = new ShellUi();
        ui.Show(page, ShellRoutes.Settings);
        Headless.Settle();
        var rows = page.GetVisualDescendants().OfType<CouchToggleRow>().ToList();
        Assert.NotEmpty(rows);
        var noted = rows.Where(r => !string.IsNullOrEmpty(r.Value)).ToList();
        Assert.NotEmpty(noted);
        foreach (var row in noted)
        {
            Assert.DoesNotContain(row.Value!, row.Title); // the note is not part of the name
            var title = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == row.Title);
            var note = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Value");
            Assert.True(note.IsEffectivelyVisible);
            // At the right: it ends where the switch begins (one inset apart), after the name's column.
            double noteLeft = note.TranslatePoint(default, row)!.Value.X, noteRight = noteLeft + note.Bounds.Width;
            var toggle = (Control)row.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Track").GetVisualParent()!;
            double toggleLeft = toggle.TranslatePoint(default, row)!.Value.X;
            Assert.True(Math.Abs(toggleLeft - toggle.Margin.Left - noteRight) < 1, $"the note \"{row.Value}\" ends at {noteRight:0}, the switch starts at {toggleLeft:0}");
            Assert.True(noteLeft >= title.TranslatePoint(default, row)!.Value.X + title.Bounds.Width, "after the name's column");
        }
        // A toggle row with no note shows nothing there (the settings toggles).
        var plain = new CouchToggleRow { Title = "Control the TV", Width = T.Size.RowMaxWidth };
        var window = Headless.Show(plain);
        try { Assert.False(plain.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Value").IsVisible); }
        finally { window.Close(); }
    });

    // ---- 5. the video player's words ----

    [Fact]
    public void The_video_player_is_named_in_plain_words_and_only_the_by_hand_steps_name_its_parts()
    {
        // Screens 22, 50 and 59 said "mpv" before anything else.
        var error = CouchErrors.Describe(CouchErrorKind.LibMpvMissing);
        string[] plain = [error.Title, error.WhatHappened, .. error.WhatToDo, error.ActionLabel,
            VideoPlayerGuide.Title, VideoPlayerGuide.Text, VideoPlayerGuide.InstallLabel, VideoPlayerGuide.ByHandTitle, VideoPlayerGuide.ActionLabel];
        Assert.All(plain, line => Assert.DoesNotContain("mpv", line, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("video player", error.WhatHappened);
        Assert.Contains("video player", VideoPlayerGuide.Text);
        // The by-hand steps still name what to download, after saying what it is.
        Assert.Contains(VideoPlayerGuide.Steps, s => s.Contains("mpv.io") && s.IndexOf("video player", StringComparison.Ordinal) < s.IndexOf("mpv", StringComparison.Ordinal));
        Assert.Contains(VideoPlayerGuide.Steps, s => s.Contains("libmpv-2"));
    }

    // ---- 6. the staged update answer ----

    [Theory]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.2")]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("0.1.9", "0.1.10")]
    [InlineData("1.0.0-rc.1+abc123", "1.0.0-rc.2")]
    [InlineData("2.0.0-beta", "2.0.1-beta")]
    [InlineData("unknown", "unknown.1")]
    public void The_version_after_this_one_raises_its_last_number(string version, string next) =>
        Assert.Equal(next, UpdateReport.NextVersion(version));

    [Fact]
    public void The_staged_update_answer_starts_from_the_builds_own_version()
    {
        string version = AboutInfo.Version();
        var report = UpdateReport.Staged(version);
        Assert.Equal(UpdateState.Available, report.State);
        Assert.Equal(version, report.Current);
        Assert.Equal(UpdateReport.NextVersion(version), report.Available);
        Assert.Contains(report.Available!, report.Message);
        Assert.True(report.CanApply);
        Assert.NotEqual("0.1.0", report.Current);
    }
}
