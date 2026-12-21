namespace Couch.Tests.Branding;

/// <summary>
/// The documents people read use the names they will find on the PC (A-21): maru-agent, not
/// couch-agent; %LOCALAPPDATA%\Maru, not %LOCALAPPDATA%\Couch (copied once and then left alone).
/// </summary>
public class DocsWordingTests
{
    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/USER-GUIDE.md")]
    public void Docs_name_the_programs_and_folders_as_they_are_now(string file)
    {
        string text = File.ReadAllText(Path.Combine(Repo.Root, file));
        Assert.DoesNotContain("couch-agent", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"%LOCALAPPDATA%\Couch\", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("couch-YYYYMMDD", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Couch.Shell.exe", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_user_guide_covers_what_a_person_needs()
    {
        string text = File.ReadAllText(Path.Combine(Repo.Root, "docs", "USER-GUIDE.md"));
        foreach (var heading in new[] { "## Install", "## Setup", "## The buttons", "## Games", "## Watch and the player",
                     "## Settings and the tray", "## Updates", "## Going back to the desk", "## When something goes wrong", "## Where things are", "## Uninstalling" })
            Assert.Contains(heading, text);
        Assert.Contains("maru-agent.exe\" fixdesk --live", text);
        Assert.Contains(@"%LOCALAPPDATA%\Maru\logs", text);
    }
}
