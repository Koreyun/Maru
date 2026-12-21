using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The button hints without a box (D3 polish, 2026-12-17): always inside the safe area however their
/// words change, on a foot of ink that is even under every word, with none on Home's own ink.
/// </summary>
public class HintBarTests
{
    private sealed class FloorPage : UserControl, IWordsByHintBar, IInkFoot
    {
        public Rect? Words { get; set; } = new Rect(96, 970, 200, 32);
        Rect? IWordsByHintBar.WordsByHintBar => Words;
    }

    private static readonly ButtonHint[] Short = [new(HintButton.A, "Play"), new(HintButton.B, "Back")];
    private static readonly ButtonHint[] Long =
        [new(HintButton.A, "Details"), new(HintButton.B, "Exit to desktop"), new(HintButton.X, "Options"), new(HintButton.Y, "Search"), new(HintButton.Menu, "Menu")];

    private static Rect Box(Visual v, Visual page) => v.TransformToVisual(page) is { } m ? new Rect(v.Bounds.Size).TransformToAABB(m) : default;

    private static (double Left, double Right) Words(NavigationFrame frame)
    {
        var boxes = frame.Hints.GetVisualDescendants().Where(v => v is TextBlock or CouchButtonGlyph).Select(v => Box(v, frame)).ToList();
        return (boxes.Min(b => b.Left), boxes.Max(b => b.Right));
    }

    [Fact]
    public void Longer_hints_on_a_page_with_words_at_its_foot_never_run_off_the_screen() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new FloorPage());
        foreach (var hints in new[] { Short, Long, Short, Long })
        {
            ui.Frame.ShowHints(hints);
            Headless.Settle();
            var (left, right) = Words(ui.Frame);
            Assert.True(right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5, $"{hints.Length} hints end at {right}");
            Assert.True(right >= T.ReferenceWidth - T.SafeArea.Horizontal - 0.5, $"{hints.Length} hints end short, at {right}");
            Assert.True(left > 296);
        }
    });

    [Fact]
    public void The_foot_is_even_ink_under_every_word_and_a_page_with_its_own_goes_without() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new UserControl());
        ui.Frame.ShowHints(Long);
        Headless.Settle();
        Assert.True(ui.Frame.Hints.Ink);
        var ink = ui.Frame.Hints.GetVisualDescendants().OfType<Border>().Single(b => ReferenceEquals(b.Background, b.FindResource("HintsInk")));
        var box = Box(ink, ui.Frame);
        Assert.True(box.Left <= 0 && box.Right >= T.ReferenceWidth && box.Bottom >= T.ReferenceHeight - 0.5, $"the ink is {box}");
        Assert.True(T.Material.HintsWordsAt * T.ReferenceHeight <= box.Top + T.Material.HintsInkFull, "a page with its own ink is dark by where the words start");
        double words = ui.Frame.Hints.GetVisualDescendants().Where(v => v is TextBlock or CouchButtonGlyph).Min(v => Box(v, ui.Frame).Top);
        Assert.True(words >= box.Top + T.Material.HintsInkFull - 0.5, $"the words start at {words}, the even ink at {box.Top + T.Material.HintsInkFull}");
        ui.Show(new FloorPage());
        ui.Frame.ShowHints(Long);
        Assert.False(ui.Frame.Hints.Ink);
    });

    [Fact]
    public void The_corners_words_stand_on_even_ink_wherever_the_corner_is() => Headless.Run(() =>
    {
        foreach (double tabs in new[] { 600.0, 1600.0 }) // beside the tabs, and under them when they leave no room
        {
            var corner = new Border { Width = 410, Height = 110 };
            var row = new TabBarRow(new Border { Width = tabs, Height = 40 }, corner) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0), Ink = true };
            var page = new Panel { Children = { row } };
            var window = Headless.Show(page);
            try
            {
                Headless.Settle();
                var ink = Box(row.Children[0], page);
                Assert.Equal((0.0, T.ReferenceWidth), (Math.Round(ink.Top), Math.Round(ink.Right))); // from the screen's own corner
                var words = Box(corner, page);
                double x = (ink.Right - words.Left) / ink.Width, y = (words.Bottom - ink.Top) / ink.Height;
                Assert.True(tabs > 1000 || Math.Sqrt(x * x + y * y) <= 0.75, $"the corner's far end is at {Math.Sqrt(x * x + y * y):0.00} of the ink");
                Assert.True(row.Children.IndexOf(corner) > 0, "the ink is under the words");
            }
            finally { window.Close(); }
        }
    });
}
