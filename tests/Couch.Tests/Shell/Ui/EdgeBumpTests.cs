using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The edge bump nudges the focused control and lets it go again (seen on a TV, 2026-12-15: a
/// direction that went nowhere left the button standing off to that side, and made an episode
/// row grow as a tile does).
/// </summary>
public sealed class EdgeBumpTests
{
    /// <summary>Runs the interface on real time for this long: timers, frames and transitions.</summary>
    private static void Wait(int ms, Action? each = null)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < ms)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            each?.Invoke();
            Thread.Sleep(8);
        }
    }

    public static TheoryData<string> Controls => ["button", "chip", "row", "episode"];

    private static CouchPressable Make(string kind) => kind switch
    {
        "button" => new CouchButton { Content = "Play" },
        "chip" => new CouchChip { Content = "Season 1" },
        "row" => new CouchListRow { Title = "Sound" },
        _ => new CouchEpisodeRow { Title = "1 · Arrival", Width = T.Size.EpisodeRowMaxWidth },
    };

    [Theory, MemberData(nameof(Controls))]
    public void A_bump_nudges_and_comes_all_the_way_back(string kind) => Headless.Run(() =>
    {
        var control = Make(kind);
        Headless.Show(new StackPanel { Children = { control } });
        control.Focus(NavigationMethod.Directional);
        Wait(500);
        var rest = control.RenderTransform!.Value;

        double most = 0, widest = 0;
        // Three quick presses, the second and third while the nudge before is still on its way.
        for (int i = 0; i < 3; i++)
        {
            FocusFeedback.Bump(control, NavAction.Left);
            Wait(60, () =>
            {
                most = Math.Min(most, control.RenderTransform!.Value.M31);
                widest = Math.Max(widest, control.RenderTransform!.Value.M11);
            });
        }
        Wait(700);
        var after = control.RenderTransform!.Value;
        Assert.True(most < -1, $"never nudged ({most})");
        Assert.True(Math.Abs(after.M31) < 0.01 && Math.Abs(after.M11 - rest.M11) < 0.001, $"rest {rest}, after {after}");
        Assert.True(widest < rest.M11 + 0.02, $"grew from {rest.M11} to {widest}");
    });
}
