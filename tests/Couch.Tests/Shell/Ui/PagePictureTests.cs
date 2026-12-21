using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Host;
using SkiaSharp;

namespace Couch.Tests.Shell.Ui;

/// <summary>Pictures that fill the page are not enlarged in memory, and a press's walk over the page finds what it did.</summary>
public sealed class PagePictureTests
{
    private static MemoryStream Picture(int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        var ms = new MemoryStream();
        bmp.Encode(ms, SKEncodedImageFormat.Png, 100);
        ms.Position = 0;
        return ms;
    }

    [Theory]
    [InlineData(1920, 3840, 1920)] // a game's screenshot: its own size, the graphics card enlarges it
    [InlineData(5000, 3840, 3840)] // larger than the TV: made smaller while decoding, as before
    [InlineData(3840, 3840, 3840)]
    [InlineData(300, 560, 560)]    // a tile's cover: what it asked for, as before
    public void Only_a_pages_picture_smaller_than_the_tv_keeps_its_own_width(int own, int asked, int expected)
    {
        using var picture = Picture(own, 4);
        Assert.Equal(expected, PagePicture.WidthFor(picture, asked));
        Assert.Equal(0, picture.Position); // left where the decoder starts
    }

    [Fact]
    public void Something_that_is_no_picture_is_asked_for_at_the_width_given()
    {
        using var words = new MemoryStream("not a picture"u8.ToArray());
        Assert.Equal(PagePicture.Pixels, PagePicture.WidthFor(words, PagePicture.Pixels));
    }

    [Fact]
    public void The_walk_for_focus_finds_the_same_controls_in_the_same_order() => Headless.Run(() =>
    {
        var page = new StackPanel
        {
            Children =
            {
                new Button { Content = "One" },
                new StackPanel { IsVisible = false, Children = { new Button { Content = "Hidden with its panel" } } },
                new Border { Child = new StackPanel { Children = { new Button { Content = "Two" }, new Button { Content = "Off", IsEnabled = false } } } },
                new ScrollViewer { Content = new Button { Content = "Three" } },
            },
        };
        Headless.Show(page);
        var buttons = FocusController.Candidates(page).OfType<Button>().Select(b => b.Content).ToList();
        Assert.Equal(["One", "Two", "Three"], buttons);
    });
}
