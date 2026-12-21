using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Couch.Shell.Design.Controls;
using Couch.Shell.Design.Glass;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The shelf's ambient backdrop arrives from the blur's worker. On a full-bleed shelf the worker
/// read FullBleed (a styled property) off the interface thread, threw "a different thread owns
/// it", and the backdrop and the art's tint never came: 143 crash reports in the owner's logs from
/// 2026-12-01 to 12-07 (TaskScheduler.UnobservedTaskException in TopShelf.RequestAmbient).
/// </summary>
// Alone, after the parallel tests: it swaps the process-wide BlurCache.Shared.
[Collection(Couch.Tests.Performance.PerformanceCollection.Name)]
public sealed class TopShelfAmbientTests
{
    private static WriteableBitmap Art() => new(new PixelSize(64, 36), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_ambient_backdrop_arrives_on_a_shelf_full_bleed_or_not(bool fullBleed) => Headless.Run(() =>
    {
        var was = BlurCache.Shared;
        BlurCache.Shared = new BlurCache(null); // nothing written to the real cache
        try
        {
            var shelf = new TopShelf { Ambient = true, FullBleed = fullBleed };
            Headless.Show(new Panel { Width = T.ReferenceWidth, Height = T.ReferenceHeight, Children = { shelf } });
            shelf.ArtworkPath = "art-ambient-" + fullBleed;
            shelf.Source = Art();
            for (int i = 0; i < 500 && !shelf.AmbientReady; i++)
            {
                Thread.Sleep(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(shelf.AmbientReady, "the blurred backdrop never reached the shelf");
        }
        finally { BlurCache.Shared = was; }
    });
}
