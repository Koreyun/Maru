using Couch.Media.Versions;

namespace Couch.Tests.Media;

/// <summary>The badges beside a film's year (visual upgrade 6): read from its files' names, the best of its versions.</summary>
public class QualityBadgesTests
{
    [Fact]
    public void A_4K_Dolby_Vision_Atmos_release_says_all_three_in_order()
    {
        Assert.Equal(["4K", "Dolby Vision", "Dolby Atmos"],
            QualityBadges.For([(@"D:\Films\Dune.Part.Two.2024.2160p.UHD.BluRay.DV.HDR10.TrueHD.Atmos.7.1.mkv", 60L << 30)]));
    }

    [Fact]
    public void The_best_of_several_versions_counts_and_plain_HD_says_nothing()
    {
        Assert.Equal(["4K", "HDR10"], QualityBadges.For([
            (@"D:\Films\Heat (1995)\Heat.1995.1080p.BluRay.x264.mkv", 10L << 30),
            (@"D:\Films\Heat (1995)\Heat.1995.2160p.HDR10.DTS-HD.MA.mkv", 50L << 30)]));
        Assert.Empty(QualityBadges.For([(@"D:\Films\Alien (1979).mkv", 4L << 30)]));
        Assert.Equal(["DTS:X"], QualityBadges.For([(@"D:\Films\Film.2019.1080p.DTS-X.mkv", 1)]));
    }
}
