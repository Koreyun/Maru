using Couch.Core.Design;

namespace Couch.Tests.Design;

public class LogoContrastTests
{
    private static byte[] Image(params (byte R, byte G, byte B, byte A)[] pixels) =>
        [.. pixels.SelectMany(p => new[] { p.B, p.G, p.R, p.A })];

    [Fact]
    public void A_light_logo_reads_on_the_dark_shelf() =>
        Assert.True(LogoContrast.Readable(Image((240, 230, 210, 255), (250, 245, 235, 255), (0, 0, 0, 0))));

    [Fact]
    public void A_black_and_red_logo_does_not_and_the_shelf_shows_the_name()
    {
        // Assetto Corsa's logo: black lettering and a red mark.
        Assert.False(LogoContrast.Readable(Image((10, 10, 10, 255), (20, 20, 20, 255), (200, 30, 40, 255))));
    }

    [Fact]
    public void Transparent_pixels_do_not_count()
    {
        Assert.Null(LogoContrast.MeanLuminance(Image((255, 255, 255, 0), (0, 0, 0, 20))));
        Assert.False(LogoContrast.Readable(Image((255, 255, 255, 0))));
    }
}
