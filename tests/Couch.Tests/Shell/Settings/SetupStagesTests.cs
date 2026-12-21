using Couch.Shell.Pages.Setup;

namespace Couch.Tests.Shell.Settings;

/// <summary>Setup shows four stages, not nine steps (rc.44 UI review, 6), and every step is in exactly one.</summary>
public class SetupStagesTests
{
    [Fact]
    public void Every_step_after_Welcome_is_in_one_of_four_stages_in_order()
    {
        Assert.Equal(["Your screens", "Your TV", "Sound and controller", "Test and finish"], SetupStages.Shown.Select(SetupStages.Name));
        var inOrder = SetupStages.Shown.SelectMany(SetupStages.Steps).ToList();
        Assert.Equal(Enum.GetValues<SetupStep>().Where(s => s != SetupStep.Welcome), inOrder);
        Assert.Equal([SetupStep.TvScreen, SetupStep.DeskScreens, SetupStep.MainDesk], SetupStages.Steps(SetupStage.Screens));
    }

    [Fact]
    public void The_line_over_a_steps_title_says_which_stage()
    {
        Assert.Null(SetupStages.Eyebrow(SetupStep.Welcome));
        Assert.Equal("Step 1 of 4 · Your screens", SetupStages.Eyebrow(SetupStep.MainDesk));
        Assert.Equal("Step 3 of 4 · Sound and controller", SetupStages.Eyebrow(SetupStep.Controller));
        Assert.Equal("Step 4 of 4 · Test and finish", SetupStages.Eyebrow(SetupStep.Done));
    }
}
