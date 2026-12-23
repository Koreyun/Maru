using Couch.Core.QuickMenu;

namespace Couch.Tests.QuickMenu;

/// <summary>Whether what Windows gave as the game's picture is worth showing behind the quick menu.</summary>
public sealed class GamePictureTests
{
    [Fact]
    public void An_all_black_picture_is_blank_and_one_with_something_in_it_is_not()
    {
        var black = new GamePicture(320, 180, new byte[320 * 180 * 4]);
        Assert.True(black.Blank);
        var lit = new byte[320 * 180 * 4];
        for (int i = lit.Length / 2; i < lit.Length; i += 4) lit[i + 1] = 90; // the lower half is green
        Assert.False(new GamePicture(320, 180, lit).Blank);
    }
}
