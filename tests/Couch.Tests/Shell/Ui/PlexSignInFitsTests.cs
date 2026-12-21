using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Secrets;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Plex;
using Couch.Tests.Library;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Plex's sign-in code (overnight sweep, 2026-12-14): at Larger text the steps beside the code wrap
/// tall, and New code was cut in half at the page's foot with nothing to scroll. Its part of the
/// page scrolls now, and focus on New code keeps it whole above the hint bar.
/// </summary>
public class PlexSignInFitsTests
{
    public static IEnumerable<object[]> LayoutLooks() => Looks.Layout.Select(l => new object[] { l });

    [Theory]
    [MemberData(nameof(LayoutLooks))]
    public void New_code_is_whole_and_above_the_hint_bar(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        bool animate = FocusScroller.Animate;
        FocusScroller.Animate = false;
        try
        {
            using var ui = new ShellUi();
            var account = new PlexAccount(new MemoryKeys(), new HttpClient(new RecordedHttp()), "1.0", a => a(), Serilog.Core.Logger.None);
            var page = ui.Show(new PlexSignInPage(account, _ => { }), "plex");
            Headless.Settle();
            var again = page.GetVisualDescendants().OfType<CouchButton>().Single(b => Equals(b.Content, "New code"));
            again.Focus(Avalonia.Input.NavigationMethod.Directional);
            Headless.Settle();
            var box = FocusController.LayoutBox(again, page)!.Value;
            var shown = FocusController.BoxOf(again, page);
            Assert.True(shown is { IsEmpty: false }, $"{look}: New code is not on screen");
            Assert.True(Math.Abs(shown!.Value.Height - box.Height) < 1, $"{look}: New code is cut: {shown.Value.Height:0} of {box.Height:0} shown");
            Assert.True(box.Bottom <= T.ReferenceHeight - T.Size.HintBarReserve + 0.5, $"{look}: New code ends at {box.Bottom:0}, under the hint bar");
        }
        finally { FocusScroller.Animate = animate; }
    }));

    private sealed class MemoryKeys : IApiKeys
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }
}
