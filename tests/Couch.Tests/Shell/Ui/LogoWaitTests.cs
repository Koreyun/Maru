using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;

namespace Couch.Tests.Shell.Ui;

/// <summary>seen on a TV, 2026-12-15: a show's name flashed in words before its logo came.</summary>
public sealed class LogoWaitTests
{
    private static WriteableBitmap Logo() => new(new PixelSize(40, 10), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static bool NameShown(TopShelf shelf) => shelf.GetVisualDescendants().OfType<CouchTitleText>().Single().IsVisible;

    [Fact]
    public void The_name_stays_unseen_while_its_logo_is_on_its_way() => Headless.Run(() =>
    {
        var shelf = new TopShelf { Title = "Severance", Width = 1920, Height = 600 };
        var window = Headless.Show(shelf);
        try
        {
            Assert.True(NameShown(shelf));
            var arrived = shelf.AwaitLogo();
            Headless.Settle();
            Assert.False(NameShown(shelf));
            arrived(Logo());
            Assert.NotNull(shelf.Logo);
            Assert.False(NameShown(shelf));

            // No logo could be read: the words.
            shelf.AwaitLogo()(null);
            Assert.True(NameShown(shelf));

            // On to an item without one while the last one's is still coming: its words at once, and
            // the late logo is not put on it.
            var late = shelf.AwaitLogo();
            shelf.Logo = null;
            Assert.True(NameShown(shelf));
            late(Logo());
            Assert.Null(shelf.Logo);
            Assert.True(NameShown(shelf));
        }
        finally { window.Close(); }
    });
}
