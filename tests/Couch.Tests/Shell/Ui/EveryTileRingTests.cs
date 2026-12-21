using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Every kind of tile shows focus the same way: the thin ring and the
/// dim over the others. Films, shows, episodes (CouchMediaTile) and web apps (CouchAppTile) have
/// their own templates and had neither, so on Watch the focused poster only lifted (overnight
/// sweep, 2026-12-14).
/// </summary>
public class EveryTileRingTests
{
    private static Border Part(Control tile, string name) =>
        tile.GetVisualDescendants().OfType<Border>().First(b => b.Name == name);

    [Fact]
    public void Film_and_app_tiles_take_the_ring_and_the_dim_like_a_game_tile() => Headless.Run(() =>
    {
        CouchTile[] tiles =
        [
            new CouchTile { Title = "Ember" },
            new CouchMediaTile { Title = "Harbour Lights", Subtitle = "2021" },
            new CouchMediaTile { Title = "Lighthouse Keepers", Progress = 0.4 },
            new CouchAppTile { Title = "YouTube" },
        ];
        using var ui = new ShellUi();
        var page = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { tiles[0], tiles[1], tiles[2], tiles[3] } };
        ui.Show(page);
        foreach (var tile in tiles)
            foreach (var b in tile.GetVisualDescendants().OfType<Border>().Where(b => b.Name is "PART_Ring" or "PART_Dim"))
                b.Transitions = null;

        // The ring and the lift's shadow stand outside the tile: a tile that clips to its bounds cut
        // them off (films' posters were cut flat along the top when lifted).
        Assert.All(tiles, t => Assert.False(t.ClipToBounds));

        foreach (var focused in tiles)
        {
            focused.Focus(Avalonia.Input.NavigationMethod.Directional);
            Headless.Settle();
            Assert.Equal(1, Part(focused, "PART_Ring").Opacity, 2);
            Assert.Equal(0, Part(focused, "PART_Dim").Opacity, 2);
            foreach (var other in tiles.Where(t => t != focused))
            {
                Assert.Equal(0, Part(other, "PART_Ring").Opacity, 2);
                Assert.Equal(1, Part(other, "PART_Dim").Opacity, 2);
            }
        }
    });
}
