using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Speaker sync's map (overnight sweep, 2026-12-14): a surround with no device of its own read
/// "Plays from th…". Its line now wraps, whole, in every look.
/// </summary>
public class SpeakerMapTextTests
{
    public static IEnumerable<object[]> LayoutLooks() => Looks.Layout.Select(l => new object[] { l });

    [Theory]
    [MemberData(nameof(LayoutLooks))]
    public void A_surround_with_no_device_says_so_whole(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        var map = new CouchSpeakerMap { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        map[SpeakerPlace.Front].Title = "Front";
        map[SpeakerPlace.Front].Detail = "60 ms · 0 dB";
        map[SpeakerPlace.Left].Title = "Left";
        map[SpeakerPlace.Left].Detail = "Plays from the front";
        map[SpeakerPlace.Right].Title = "Right";
        map[SpeakerPlace.Right].Detail = "320 ms · -3 dB";
        var window = Headless.Show(map, 3840 / 2, 2160 / 2);
        try
        {
            Headless.Settle();
            foreach (var place in new[] { SpeakerPlace.Front, SpeakerPlace.Left, SpeakerPlace.Right })
            {
                var tile = map[place];
                var detail = tile.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tile.Detail);
                Assert.All(detail.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{look} {place}: \"{tile.Detail}\" is cut short"));
                Assert.True(detail.Bounds.Width <= tile.Bounds.Width, $"{look} {place}: wider than its tile");
            }
        }
        finally { window.Close(); }
    }));
}
