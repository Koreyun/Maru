using Couch.Core.Design;

namespace Couch.Tests.Design;

public class AppGlyphTests
{
    [Fact]
    public void The_mark_sits_on_the_32_grid_white_on_wood()
    {
        Assert.All(AppGlyph.Shapes.SelectMany(s => s), p =>
        {
            Assert.InRange(p.X, 0, 32);
            Assert.InRange(p.Y, 0, 32);
        });
        Assert.Equal(MaruLook.Wood, AppGlyph.Tile);
        Assert.True(AppGlyph.Mark.ContrastOn(AppGlyph.Tile) >= 3.0); // white on wood: large-shape contrast
    }

    [Fact]
    public void The_mark_is_a_roof_over_a_floor_with_open_space_between()
    {
        // Roof first and on top, the floor's boards below it, nothing joining them (no posts: never a gate).
        var roof = AppGlyph.Shapes[0];
        var boards = AppGlyph.Shapes.Skip(1).ToList();
        float roofBottom = roof.Max(p => p.Y);
        Assert.All(boards, b => Assert.True(b.Min(p => p.Y) - roofBottom >= 4, "open space under the roof"));
        // The eaves lift: the roof's outermost points are higher than where the eave turns.
        Assert.True(roof.Where(p => p.X < 3).Min(p => p.Y) < roof.Where(p => p.X is > 3 and < 5).Min(p => p.Y));
        // The near board is longer and deeper than the far one (perspective).
        Assert.True(boards[^1].Max(p => p.X) - boards[^1].Min(p => p.X) > boards[0].Max(p => p.X) - boards[0].Min(p => p.X));
    }

    [Fact]
    public void The_shell_icon_is_the_same_shape_as_the_tray_and_program_icon()
    {
        string root = Repo.Root;
        string icons = File.ReadAllText(Path.Combine(root, "src", "Couch.Shell", "Design", "Icons.axaml"));
        Assert.Contains($"<StreamGeometry x:Key=\"IconMaru\">{AppGlyph.PathData}</StreamGeometry>", icons);
        Assert.DoesNotContain("IconCouch", icons);
        Assert.True(File.Exists(Path.Combine(root, "src", "Couch.Agent", "maru.ico")));
        Assert.False(File.Exists(Path.Combine(root, "src", "Couch.Agent", "couch.ico")));
    }
}
