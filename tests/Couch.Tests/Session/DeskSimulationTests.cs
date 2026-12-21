using Couch.Core.Session;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

public class DeskSimulationTests
{
    [Fact]
    public void Only_the_loading_screen_and_the_frontend_are_real()
    {
        var w = new FakeWorld();
        var real = w.Ports;
        var sim = DeskSimulation.Wrap(real, w.Log);

        Assert.Same(real.Curtain, sim.Curtain);
        Assert.Same(real.Frontend, sim.Frontend);
        // The screens, HDR, sound, TV and the desk's windows stay dry runs.
        foreach (var port in new object[] { sim.Displays, sim.DisplaySteps, sim.Hdr, sim.Audio, sim.Tv, sim.Desktop })
            Assert.Equal(typeof(DryRun), port.GetType().DeclaringType);
    }

    [Fact]
    public void A_simulated_session_changes_nothing_but_shows_the_loading_screen()
    {
        var w = new FakeWorld();
        var session = w.Session(DeskSimulation.Wrap(w.Ports, w.Log));
        session.Enter();
        var hw = w.Hardware();
        // Only reads (a snapshot of the arrangement) reach the screens; nothing switches.
        Assert.DoesNotContain(hw, c => c.StartsWith("restore", StringComparison.Ordinal) || c.StartsWith("topology", StringComparison.Ordinal) || c.StartsWith("steps", StringComparison.Ordinal));
        Assert.DoesNotContain(hw, c => c.StartsWith("tv ", StringComparison.Ordinal) || c.StartsWith("audio", StringComparison.Ordinal) || c.StartsWith("hdr", StringComparison.Ordinal));
        Assert.DoesNotContain(hw, c => c.StartsWith("min animate", StringComparison.Ordinal) || c.Contains("cursor", StringComparison.Ordinal) || c == "wake display");
        Assert.Contains(hw, c => c.StartsWith("curtain show", StringComparison.Ordinal));
        Assert.Contains(hw, c => c.StartsWith("frontend start", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, null, @"C:\scratch", false, "couch", "MARU_INSTANCE")]
    [InlineData("test", null, null, false, "couch", "MARU_DATA_ROOT")]
    [InlineData("test", null, @"C:\scratch", true, "couch", "--live")]
    [InlineData("test", null, @"C:\scratch", false, "tray", "not `tray`")]
    [InlineData(null, "MARU_INSTANCE=\"Bad\" is not used", @"C:\scratch", false, "couch", "is not used")]
    public void It_runs_only_for_an_isolated_test_copy(string? instance, string? problem, string? root, bool live, string command, string why)
    {
        var refusal = DeskSimulation.Refusal(instance, problem, root, live, command);
        Assert.NotNull(refusal);
        Assert.Contains(why, refusal);
    }

    [Theory]
    [InlineData("couch")]
    [InlineData("curtain")]
    [InlineData("fixdesk")]
    [InlineData("desk")]
    public void It_runs_for_a_test_instance_with_its_own_data(string command) =>
        Assert.Null(DeskSimulation.Refusal("test", null, @"C:\scratch", false, command));
}
