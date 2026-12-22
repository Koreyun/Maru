using Couch.Core.Install;
using Couch.Shell.Pages.Settings;

namespace Couch.Tests.Shell.Settings;

public class UpdatesModelTests
{
    [Fact]
    public async Task Check_shows_both_versions_and_offers_apply()
    {
        var asked = new List<UpdateStep>();
        var model = new UpdatesModel(step =>
        {
            asked.Add(step);
            return Task.FromResult(new UpdateReport(UpdateState.Available, "0.1.0", "0.1.1", "Couch 0.1.1 is available."));
        });
        Assert.False(model.CanApply);
        await model.Check();
        Assert.Equal([UpdateStep.Check], asked);
        Assert.Equal("Installed 0.1.0 · Available 0.1.1", model.VersionLine);
        Assert.True(model.CanApply);
        Assert.False(model.Closing);
    }

    [Fact]
    public async Task Apply_during_a_session_says_it_waits_and_keeps_the_shell_open()
    {
        var model = new UpdatesModel(_ => Task.FromResult(new UpdateReport(UpdateState.WaitingForDesk, "0.1.0", "0.1.1", UpdateRules.SessionWaitText)));
        await model.Apply();
        Assert.Equal(UpdateRules.SessionWaitText, model.Headline);
        Assert.False(model.Closing);
        Assert.False(model.CanApply);
    }

    [Fact]
    public async Task Applying_closes_the_shell()
    {
        var model = new UpdatesModel(_ => Task.FromResult(new UpdateReport(UpdateState.Applying, "0.1.0", "0.1.1", "Installing")));
        await model.Apply();
        Assert.True(model.Closing);
    }

    [Fact]
    public async Task An_answer_for_the_old_choice_is_forgotten()
    {
        var gate = new TaskCompletionSource<UpdateReport>();
        var model = new UpdatesModel(_ => gate.Task, "1.0.4");
        var check = model.Check();
        model.Forget(); // test versions switched off while the check was on its way
        gate.SetResult(new UpdateReport(UpdateState.Available, "1.0.4", "1.0.5-beta.1", ""));
        await check;
        Assert.False(model.CanApply);
        Assert.Equal(UpdatesModel.NotCheckedText, model.Headline);

        await model.Check(); // the next answer counts again
        Assert.True(model.CanApply);
        model.Forget();
        Assert.False(model.CanApply);
        Assert.Equal("Version 1.0.4", model.CurrentLine);
    }

    [Fact]
    public void A_test_version_says_so() =>
        Assert.Equal("Version 1.0.5-beta.1, a test version", new UpdatesModel(_ => throw new InvalidOperationException(), "1.0.5-beta.1").CurrentLine);

    [Fact]
    public async Task Nothing_runs_twice_at_once()
    {
        var gate = new TaskCompletionSource<UpdateReport>();
        int calls = 0;
        var model = new UpdatesModel(_ => { calls++; return gate.Task; });
        var first = model.Check();
        Assert.True(model.Busy);
        Assert.False(model.CanCheck);
        await model.Check();
        gate.SetResult(new UpdateReport(UpdateState.UpToDate, "0.1.0", null, "up to date"));
        await first;
        Assert.Equal(1, calls);
        Assert.False(model.Busy);
    }

    [Fact]
    public async Task A_failure_is_shown_not_thrown()
    {
        var model = new UpdatesModel(_ => throw new InvalidOperationException("agent missing"));
        await model.Check();
        Assert.StartsWith("The update did not work.", model.Headline); // why in plain words (PlainWords.Why); the raw text goes to the log
        Assert.False(model.CanApply);
    }

    [Fact]
    public async Task The_default_context_says_updates_are_off()
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore() };
        var report = await ctx.Updates(UpdateStep.Check);
        Assert.Equal(UpdateState.Off, report.State);
    }
}
