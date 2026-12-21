using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Search;
using Couch.Shell.Pages.Settings;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// New content in the same scroller (another settings group, another search) opens at its start,
/// wherever the old content was left; and search lays out a long row a few tiles a frame.
/// </summary>
public sealed class OpensAtTheStartTests
{
    private static SearchContext Many(int count = 40) => new()
    {
        Items = () => Enumerable.Range(1, count).Select(i => new SearchItem(SearchKind.Game, "g" + i, "Game " + i.ToString("00"))),
    };

    private static List<CouchTile> Tiles(SearchPage page) => [.. page.GetVisualDescendants().OfType<CouchTile>()];

    [Fact]
    public void A_settings_group_opens_at_its_first_row_wherever_the_last_one_was_left() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = new SettingsPage(new SettingsContext { Store = new MemorySettingsStore(), Capture = true });
        ui.Show(page, ShellRoutes.Settings);
        // The pages are short now; a search with many results is the long list left scrolled.
        page.ShowFound("the");
        Headless.Settle();
        var row = page.RowFor(SettingsCatalog.Find("the", page.ViewModel.Settings)[^1].Name)!;
        var scroll = row.FindAncestorOfType<ScrollViewer>()!;
        row.Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.True(scroll.Offset.Y > 0, "the results should be longer than the screen");
        page.GroupRow(SettingGroup.Watching).Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.Equal(0, scroll.Offset.Y);
    });

    [Fact]
    public void New_results_start_at_the_best_match_wherever_the_last_row_was_left() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (SearchPage)ui.Show(new SearchPage(Many()), ShellRoutes.Search);
        page.TypeText("game");
        Headless.Settle();
        var tiles = Tiles(page);
        var scroll = tiles[0].FindAncestorOfType<ScrollViewer>()!;
        tiles[20].Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.True(scroll.Offset.X > 0);
        page.Keyboard.FocusKey();
        page.TypeText(" 1"); // another row, long enough to have kept the offset
        Headless.Settle();
        Assert.Equal(0, scroll.Offset.X);
    });

    [Fact]
    public void A_long_row_of_results_is_laid_out_in_steps_and_ends_whole() => Headless.Run(() =>
    {
        bool was = StagedTiles.Enabled;
        StagedTiles.Enabled = true;
        try
        {
            using var ui = new ShellUi();
            var page = new SearchPage(Many());
            // Before it is on screen nothing has been staged back: only what fits across is laid out.
            Assert.True(page.Staged.Pending > 1);
            ui.Show(page, ShellRoutes.Search);
            Headless.Settle(); // a few tiles a frame, so more frames than one settle
            for (int i = 0; i < 20 && page.Staged.Pending > 0; i++) Headless.Settle();
            Assert.Equal(0, page.Staged.Pending);
            Assert.Equal(40, Tiles(page).Count);
            Assert.All(Tiles(page), t => Assert.True(t.IsVisible));
            // A kept tile that was hidden when the row changed again comes back whole.
            page.TypeText("game 3");
            page.TypeText("9");
            for (int i = 0; i < 20; i++) Headless.Settle();
            Assert.True(Assert.Single(Tiles(page)).IsVisible);
        }
        finally { StagedTiles.Enabled = was; }
    });
}
