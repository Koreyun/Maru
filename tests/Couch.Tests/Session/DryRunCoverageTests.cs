using Couch.Core.Session;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

public class DryRunCoverageTests
{
    // Ports that only read or wait. Anything else in SessionPorts can change the PC or the TV
    // and must be wrapped by DryRun.
    private static readonly HashSet<string> ReadOnly = ["Controller", "Idle", "Clock", "Lock", "Files"];

    [Fact]
    public void Nothing_is_asked_in_a_dry_run()
    {
        var w = new FakeWorld();
        Assert.Null(DryRun.Wrap(w.Ports with { PictureAnswer = new Answers() }, w.Log).PictureAnswer);
    }

    private sealed class Answers : IPictureAnswer { public bool Pressed() => false; }

    [Fact]
    public void Every_port_that_can_change_something_is_wrapped_in_a_dry_run()
    {
        var w = new FakeWorld();
        var dry = DryRun.Wrap(w.Ports, w.Log);

        foreach (var prop in typeof(SessionPorts).GetProperties())
        {
            if (ReadOnly.Contains(prop.Name) || prop.Name == nameof(SessionPorts.PictureAnswer)) continue;
            var value = prop.GetValue(dry)!;
            Assert.True(value.GetType().DeclaringType == typeof(DryRun),
                $"SessionPorts.{prop.Name} is not wrapped by DryRun (it is {value.GetType().Name}). " +
                "A new port that can change something needs a DryRun decorator.");
        }
    }
}
