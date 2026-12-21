using Couch.Core.Session;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

public abstract class SessionTestBase
{
    protected const string DeskLine =
        @"MONITOR\GSM5CE9\{4d36e96e-e325-11ce-bfc1-08002be10318}\0006|1|1|\\.\DISPLAY1|3  ;  " +
        @"MONITOR\AOC2590\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001|1|0|\\.\DISPLAY2|3";

    protected const string TvLine =
        @"MONITOR\HEC002F\{4d36e96e-e325-11ce-bfc1-08002be10318}\0000|1|1|\\.\DISPLAY3|3";

    protected readonly FakeWorld W = new();

    /// <summary>A TV-only capture from earlier in this Windows session, as on the real PC.</summary>
    protected void HaveTvSnapshotFromThisBoot()
    {
        W.Files.Binary[W.Paths.TvSnapshot] = System.Text.Encoding.ASCII.GetBytes("tv".PadRight(208));
        W.Files.Files[W.Paths.TvSnapshotBoot] = W.Clock.BootTimeUtc.Ticks.ToString();
    }

    /// <summary>The step-by-step switch acting on the fake screens the way the real one does.</summary>
    protected void StepsWork()
    {
        W.Steps.Effect = args =>
        {
            if (args == "/enable HEC002F") W.Displays.Arrangement = "desk+tv";
            else if (args == "/SetPrimary HEC002F") W.Displays.Arrangement = "desk+tvmain";
            else if (args == "/disable GSM5CE9 AOC2590") W.Displays.Arrangement = "tv";
            else if (args.StartsWith("/LoadConfig") && args.Contains("desk-layout")) W.Displays.Arrangement = "desk+tv";
            else if (args.StartsWith("/disable \\\\.\\DISPLAY3")) W.Displays.Arrangement = "desk";
        };
    }

    protected CouchState State => W.State.Load();

    protected ControllerWatcher Watcher(CouchSession s) => new(W.Settings, W.Ports, s, W.Log);

    /// <summary>The journal's log lines from the first one that starts with <paramref name="first"/>.</summary>
    protected List<string> LogFrom(string first)
    {
        var lines = W.LogLines();
        int i = lines.FindIndex(l => l.StartsWith(first));
        Assert.True(i >= 0, $"no log line starts with '{first}'. Log:\n" + string.Join("\n", lines));
        return lines.Skip(i).ToList();
    }
}
