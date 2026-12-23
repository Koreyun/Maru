using Couch.Core.QuickMenu;

namespace Couch.Tests.QuickMenu;

public class HdrPictureTests
{
    [Theory]
    [InlineData(1.0)] // 80 nits
    [InlineData(2.5)] // 200 nits
    [InlineData(6.0)] // 480 nits
    public void An_ordinary_colour_comes_back_as_it_was_whatever_the_screens_white(double white)
    {
        foreach (int c in new[] { 0, 16, 64, 128, 200, 230 })
        {
            double s = c / 255.0, linear = s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            Assert.Equal(c, HdrPicture.ToSdr(linear * white, white));
        }
    }

    [Fact]
    public void Brighter_than_white_is_still_told_apart_and_never_darker()
    {
        byte last = 0;
        for (double v = 0; v <= 1.6; v += 0.05)
        {
            byte now = HdrPicture.ToSdr(v * 2.5, 2.5);
            Assert.True(now >= last);
            last = now;
        }
        Assert.True(HdrPicture.ToSdr(1.0 * 2.5, 2.5) < HdrPicture.ToSdr(1.3 * 2.5, 2.5));
        Assert.Equal(255, HdrPicture.ToSdr(125, 2.5));
    }

    [Fact]
    public void What_is_no_light_is_black()
    {
        Assert.Equal(0, HdrPicture.ToSdr(-0.5, 2.5));
        Assert.Equal(0, HdrPicture.ToSdr(double.NaN, 2.5));
    }

    [Fact]
    public void A_row_turns_red_first_into_blue_first()
    {
        ushort H(double v) => BitConverter.HalfToUInt16Bits((Half)v);
        var to = new byte[4];
        HdrPicture.Row([H(0), H(0.5), H(2), H(1)], to, HdrPicture.Table(1));
        Assert.Equal(0, to[2]);
        Assert.Equal(HdrPicture.ToSdr(0.5, 1), to[1]);
        Assert.Equal(HdrPicture.ToSdr(2, 1), to[0]);
        Assert.Equal(255, to[3]);
    }
}
