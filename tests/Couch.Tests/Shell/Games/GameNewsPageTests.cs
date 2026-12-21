using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Library.Metadata;
using Couch.Shell.Pages.Games;
using Couch.Tests.Shell.Ui;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>What's new on a game's page (SteamNewsClient, GameNews).</summary>
public class GameNewsPageTests
{
    [Fact]
    public void The_line_over_a_post_says_when_and_whether_it_came_after_you_last_played()
    {
        var now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);
        var patch = new SteamNewsItem("Patch 1.2", "Fixes", now.AddDays(-2), PatchNotes: true);
        Assert.Equal("2 days ago · Patch notes · New since you last played", GameNews.When(patch, now.AddDays(-5), now, TimeZoneInfo.Utc));
        Assert.Equal("2 days ago · Patch notes", GameNews.When(patch, now.AddDays(-1), now, TimeZoneInfo.Utc));
        Assert.False(GameNews.Applies(Steam("1145360", "Hades"), storeDetailsOn: false));
        Assert.True(GameNews.Applies(Steam("1145360", "Hades"), storeDetailsOn: true));
    }

    [Fact]
    public void Whats_new_shows_under_the_facts_once_steam_answers() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var ctx = new GamesContext { Library = State(Steam("1145360", "Hades", lastPlayed: Now.AddDays(-10))), Capture = true };
        var page = (GameDetailsPage)ui.Show(new GameDetailsPage(ctx, "steam:1145360"), "details");
        string Words() => string.Join(" | ", page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Assert.DoesNotContain("What's new", Words()); // nothing until Steam answers

        page.ShowNews([new SteamNewsItem("Hades II v1.0 is out", "The whole story is here.", Now.AddDays(-3), PatchNotes: false)], Now.AddDays(-10));
        Headless.Settle();
        string words = Words();
        Assert.Contains("What's new", words);
        Assert.Contains("Hades II v1.0 is out", words);
        Assert.Contains("New since you last played", words);
        Assert.True(words.IndexOf("What's new", StringComparison.Ordinal) > words.IndexOf("Last played", StringComparison.Ordinal), "under the facts on the floor");
    });

    [Fact]
    public void Your_captures_get_their_own_row_and_a_shows_one_in_the_hero() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var ctx = new GamesContext { Library = State(Steam("244210", "Assetto Corsa")), Capture = true };
        var page = (GameDetailsPage)ui.Show(new GameDetailsPage(ctx, "steam:244210"), "details");
        page.ShowCaptures([@"C:\shots\one.png", @"C:\shots\two.png"]);
        Headless.Settle();
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Your captures" && t.IsEffectivelyVisible);
        var tiles = page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchTile>().Where(t => (t.Tag as string)?.StartsWith("capture:") == true).ToList();
        Assert.Equal(2, tiles.Count);
        Assert.True(tiles[0].Focusable);

        page.ShowCaptures([]);
        Headless.Settle();
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Your captures" && t.IsEffectivelyVisible);
    });

    [Fact]
    public void Achievements_say_how_many_and_the_latest() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var ctx = new GamesContext { Library = State(Steam("1091500", "Cyberpunk 2077")), Capture = true };
        var page = (GameDetailsPage)ui.Show(new GameDetailsPage(ctx, "steam:1091500"), "details");
        page.ShowAchievements(new Couch.Library.Games.AchievementSummary(18, 57,
            [new Couch.Library.Games.Achievement("I Am The Law", "Finish the case.", Now.AddDays(-2))],
            [new Couch.Library.Games.Achievement("The World", "Complete the main storyline.", null)]));
        Headless.Settle();
        string words = string.Join(" | ", page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Assert.Contains("Achievements", words);
        Assert.Contains("18 of 57", words);
        Assert.Contains("I Am The Law", words);
        Assert.DoesNotContain("The World", words); // with some unlocked, the latest are shown, not what is left
        Assert.Equal(18.0 / 57, page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchProgressBar>().Single().Value, 3);
    });

    [Fact]
    public void A_on_a_post_reads_it_in_full_and_b_closes_it() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var ctx = new GamesContext { Library = State(Steam("1145360", "Hades")), Capture = true };
        var page = (GameDetailsPage)ui.Show(new GameDetailsPage(ctx, "steam:1145360"), "details");
        string body = string.Join(" ", Enumerable.Repeat("Every boon is rebalanced.", 20));
        page.ShowNews([new SteamNewsItem("Patch 1.6", "Every boon is rebalanced.", Now.AddDays(-1), PatchNotes: true, Body: body)], null);
        Headless.Settle();
        var row = page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchListRow>().Single(r => (r.Tag as string) == "news:Patch 1.6");
        Assert.True(row.Focusable);
        row.Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(Couch.Shell.Input.NavAction.Activate);
        Assert.True(ui.Frame.HasOverlay);
        Assert.Contains(ui.Frame.TopOverlay!.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == body);
        ui.Press(Couch.Shell.Input.NavAction.Back);
        Assert.False(ui.Frame.HasOverlay);
        Assert.Same(row, ui.Focused);
    });

    [Fact]
    public void A_on_a_capture_opens_them_full_screen_and_left_right_walk_through() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var ctx = new GamesContext { Library = State(Steam("244210", "Assetto Corsa")), Capture = true };
        var page = (GameDetailsPage)ui.Show(new GameDetailsPage(ctx, "steam:244210"), "details");
        page.ShowCaptures([@"C:\shots\one.png", @"C:\shots\two.png", @"C:\shots\three.png"]);
        Headless.Settle();
        var tiles = page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchTile>().Where(t => (t.Tag as string)?.StartsWith("capture:") == true).ToList();
        tiles[1].Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(Couch.Shell.Input.NavAction.Activate);
        var viewer = Assert.IsType<PictureViewer>(ui.Frame.TopOverlay);
        Assert.Equal(1, viewer.Index);
        Assert.StartsWith("2 of 3", viewer.Where);
        ui.Press(Couch.Shell.Input.NavAction.Right);
        Assert.Equal(2, viewer.Index);
        ui.Press(Couch.Shell.Input.NavAction.Right); // the end: a bump, it stays
        Assert.Equal(2, viewer.Index);
        ui.Press(Couch.Shell.Input.NavAction.Left, Couch.Shell.Input.NavAction.Left, Couch.Shell.Input.NavAction.Left);
        Assert.Equal(0, viewer.Index);
        Assert.Equal([new Couch.Shell.Design.Controls.ButtonHint(Couch.Shell.Design.Controls.HintButton.B, "Close")], ui.Hints);
        ui.Press(Couch.Shell.Input.NavAction.Back);
        Assert.False(ui.Frame.HasOverlay);
        Assert.Same(tiles[1], ui.Focused); // back where it was opened
    });
}
