using Couch.Core.Power;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Power;

/// <summary>
/// Quiet playback: while a film plays the processor's boost is off and its lowest state lowered,
/// and the plan's own values come back on every way out (the player closing, the shell closing,
/// the next start after a crash). Nothing with the setting off; never anything but those two limits.
/// </summary>
public class QuietPlaybackTests
{
    private const string Plan = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string Marker = @"C:\data\quiet-playback.json";

    private sealed class FakePower : IProcessorPower
    {
        public ProcessorLimits? Now = new(Plan, BoostMode: 2, MinPercent: 100);
        public bool Refuse;
        public List<ProcessorLimits> Applied { get; } = [];

        public ProcessorLimits? Read() => Now;

        public bool Apply(ProcessorLimits limits)
        {
            if (Refuse) return false;
            Applied.Add(limits);
            Now = limits;
            return true;
        }
    }

    private readonly FakePower _power = new();
    private readonly FakeFileSystem _files = new();
    private readonly List<string> _log = [];
    private CouchSettings _settings = new();

    private QuietPlayback Make() => new(() => _settings, _power, _files, Marker, ListSink.Logger(_log));

    [Fact]
    public void It_is_on_by_default_and_lowers_the_state_to_five_percent()
    {
        Assert.True(TestPc.Settings.QuietPlayback);
        Assert.Equal(5, TestPc.Settings.QuietPlaybackLowestProcessorPercent);
    }

    [Fact]
    public void A_marker_another_program_holds_is_kept_so_the_next_stop_puts_the_plan_back()
    {
        var q = Make();
        q.Begin("Alien");
        _files.FailNextReads = 1;
        q.End("the film stopped");
        Assert.True(_files.FileExists(Marker));
        q.Recover();
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
        Assert.False(_files.FileExists(Marker));
    }

    [Fact]
    public void A_film_turns_boost_off_and_its_end_puts_the_plan_back()
    {
        var q = Make();
        q.Begin("Alien");
        Assert.Equal(new ProcessorLimits(Plan, 0, 5), _power.Now);
        Assert.True(q.Active);

        q.End("the player closed");
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
        Assert.False(q.Active);
        Assert.Contains(_log, l => l.Contains("before") && l.Contains("boost mode 2"));
        Assert.Contains(_log, l => l.Contains("after") && l.Contains("boost mode 0 (off)"));
    }

    [Fact]
    public void The_plan_is_saved_before_anything_changes()
    {
        _power.Refuse = true; // a refused change: the marker was written first, and stays for a later restore
        var q = Make();
        q.Begin("Alien");
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
        Assert.Contains(Marker, _files.Writes);
    }

    [Fact]
    public void With_the_setting_off_nothing_changes()
    {
        _settings = TestPc.After(new CouchSettings { QuietPlayback = false });
        Make().Begin("Alien");
        Assert.Empty(_power.Applied);
        Assert.False(_files.FileExists(Marker));
        Assert.Contains(_log, l => l.Contains("QuietPlayback is off"));
    }

    [Fact]
    public void A_plan_already_lower_is_left_lower()
    {
        _power.Now = new ProcessorLimits(Plan, 2, 0);
        Assert.Equal(new ProcessorLimits(Plan, 0, 0), QuietPlayback.Quiet(_power.Now, 5));
        _power.Now = new ProcessorLimits(Plan, 0, 5);
        Make().Begin("Alien");
        Assert.Empty(_power.Applied);
        Assert.False(_files.FileExists(Marker));
    }

    [Fact]
    public void A_second_film_keeps_the_first_films_saved_values()
    {
        var q = Make();
        q.Begin("Episode 1");
        q.Begin("Episode 2");
        q.End("the player closed");
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
    }

    [Fact]
    public void After_a_crash_the_next_start_puts_the_plan_back()
    {
        Make().Begin("Alien"); // and the shell dies here
        Assert.Equal(0, _power.Now!.BoostMode);

        var next = Make();
        next.Recover();
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
        Assert.False(next.Active);
    }

    [Fact]
    public void Nothing_to_put_back_changes_nothing()
    {
        var q = Make();
        q.End("the player closed");
        q.Recover();
        Assert.Empty(_power.Applied);
    }

    [Fact]
    public void A_refused_restore_keeps_the_marker_for_the_next_try()
    {
        var q = Make();
        q.Begin("Alien");
        _power.Refuse = true;
        q.End("the player closed");
        Assert.True(q.Active);
        _power.Refuse = false;
        q.Recover();
        Assert.Equal(new ProcessorLimits(Plan, 2, 100), _power.Now);
        Assert.False(q.Active);
    }

    [Fact]
    public void An_unreadable_plan_changes_nothing()
    {
        _power.Now = null;
        Make().Begin("Alien");
        Assert.Empty(_power.Applied);
        Assert.False(_files.FileExists(Marker));
    }
}
