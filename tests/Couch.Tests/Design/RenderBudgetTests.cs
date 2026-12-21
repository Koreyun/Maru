using Couch.Core.Design;
using Couch.Core.Settings;

namespace Couch.Tests.Design;

public class RenderBudgetTests
{
    [Fact]
    public void Avalonias_default_cannot_hold_one_4K_picture() =>
        Assert.True(RenderBudget.AvaloniaDefaultBytes < RenderBudget.FourKPictureBytes);

    [Fact]
    public void The_default_setting_holds_the_shelf_art_crossfading_and_a_screen_of_tiles()
    {
        long bytes = RenderBudget.BytesFor(TestPc.Settings.ShellGpuPictureMemoryMb)!.Value;
        // Three shelf layers mid cross-fade, two full-screen layers for the fades, and room for tiles.
        Assert.True(bytes >= 5 * RenderBudget.FourKPictureBytes + 128L * 1024 * 1024);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(512, 512L * 1024 * 1024)]
    public void Zero_means_avalonias_default(int mb, long? bytes) => Assert.Equal(bytes, RenderBudget.BytesFor(mb));
}
