using Avalonia.VisualTree;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.QuickMenu;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>The one menu's first cards fit in every look: Go to and Back to Maru in the dock, the places on one line.</summary>
public class OneMenuScreensTests
{
    public static IEnumerable<object[]> Cases() =>
        from look in Looks.Layout
        from what in new[] { "maru", "app", "places" }
        select new object[] { what, look };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_cards_stay_on_one_line_inside_the_safe_area(string what, string look) => Headless.Run(() => Looks.With(look, () =>
    {
        var model = what == "app" ? SampleQuickMenu.Model(null, full: true, app: "YouTube")
            : SampleQuickMenu.Model(null, full: true, places: true);
        var panel = new QuickMenuPanel(model);
        var window = Headless.Show(panel, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            Headless.Settle();
            if (what == "places") { model.Choose(QuickMenuItem.GoTo).GetAwaiter().GetResult(); Headless.Settle(); }
            var rows = panel.Pressables.OfType<CouchListRow>().ToList();
            Assert.Equal(what == "app" ? "Back to Maru" : what == "maru" ? "Go to" : "Home", rows[0].Title);
            if (what == "places") Assert.Equal(7, rows.Count);
            var boxes = rows.Select(r => FocusController.LayoutBox(r, window)!.Value).ToList();
            Assert.All(boxes, b => Assert.Equal(boxes[0].Top, b.Top, 1.0));
            Assert.True(boxes[^1].Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5, $"{what} ({look}): the last card ends at {boxes[^1].Right:0}");
        }
        finally { window.Close(); }
    }));
}
