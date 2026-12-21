using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Setup's drawings (2026-12-13): every step has its own, it changes with the step, it is
/// never a focus target, and it shrinks rather than pushing the side list under the hint bar.
/// </summary>
public class SetupIllustrationTests
{
    [Fact]
    public void Every_step_has_its_own_drawing()
    {
        var scenes = Enum.GetValues<SetupStep>().Select(SetupPage.SceneFor).ToList();
        Assert.Equal(scenes.Count, scenes.Distinct().Count());
        Assert.Equal(Enum.GetValues<IllustrationScene>().Length, scenes.Count);
    }

    public static IEnumerable<object[]> LayoutLooks() => Looks.Layout.Select(l => new object[] { l });

    [Theory]
    [MemberData(nameof(LayoutLooks))]
    public void The_drawing_follows_the_step_and_stays_inside_the_side_column(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(), Capture = true };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        var window = Headless.Show(page, 3840 / 2, 2160 / 2);
        try
        {
            foreach (var step in Enum.GetValues<SetupStep>())
            {
                page.ShowStep(step);
                Headless.Settle();
                Assert.Equal(SetupPage.SceneFor(step), page.Picture.Scene);
                Assert.False(page.Picture.Focusable);
                Assert.False(page.Picture.IsHitTestVisible);
                var box = FocusController.BoxOf(page.Picture, page);
                Assert.True(box is { IsEmpty: false }, $"{look} {step}: the drawing is not shown");
                Assert.True(box!.Value.Width <= T.Size.SideColumnWidth + 0.5, $"{look} {step}: {box.Value.Width} wide");
                Assert.True(box.Value.Bottom <= T.ReferenceHeight - T.SafeArea.Vertical + 0.5, $"{look} {step}: ends at {box.Value.Bottom}");
            }
        }
        finally { window.Close(); }
    }));
}
