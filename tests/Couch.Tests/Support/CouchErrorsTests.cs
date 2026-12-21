using System.Text.RegularExpressions;
using Couch.Core.Support;

namespace Couch.Tests.Support;

public class CouchErrorsTests
{
    [Fact]
    public void The_error_screens_exist_in_their_order()
    {
        // The brief's five first (their screenshots keep their numbers), then the states package's three.
        Assert.Equal(
            [CouchErrorKind.AgentNotRunning, CouchErrorKind.TvNotSetUp, CouchErrorKind.FrontendMissing, CouchErrorKind.LibMpvMissing, CouchErrorKind.LibraryScanFailed,
             CouchErrorKind.LibraryUnreadable, CouchErrorKind.GameLaunchFailed, CouchErrorKind.GameMissing, CouchErrorKind.GameNeedsAdmin],
            CouchErrors.All);
    }

    [Fact]
    public void Every_error_says_what_happened_and_what_to_do()
    {
        foreach (var kind in CouchErrors.All)
        {
            var e = CouchErrors.Describe(kind);
            Assert.Equal(kind, e.Kind);
            Assert.False(string.IsNullOrWhiteSpace(e.Title));
            Assert.EndsWith(".", e.WhatHappened);
            Assert.NotEmpty(e.WhatToDo);
            Assert.All(e.WhatToDo, step => Assert.EndsWith(".", step));
            Assert.False(string.IsNullOrWhiteSpace(e.ActionLabel));
            Assert.DoesNotContain("Exception", e.WhatHappened);
        }
    }

    [Fact]
    public void Titles_are_all_different()
    {
        Assert.Equal(CouchErrors.All.Count, CouchErrors.All.Select(k => CouchErrors.Describe(k).Title).Distinct().Count());
    }

    [Fact]
    public void Detail_is_carried_through()
    {
        Assert.Equal(@"D:\Maru\Maru.exe", CouchErrors.Describe(CouchErrorKind.FrontendMissing, @"D:\Maru\Maru.exe").Detail);
    }

    [Fact]
    public void The_tv_screen_leads_to_setup()
    {
        var e = CouchErrors.Describe(CouchErrorKind.TvNotSetUp);
        Assert.Equal(CouchErrorAction.OpenSetup, e.Action);
        Assert.Contains(e.WhatToDo, s => s.Contains("Allow USB debugging"));
        // An LG pairs too (setup's TV step): it asks to Accept, so the step names both.
        Assert.Contains(e.WhatToDo, s => s.Contains("Accept on LG"));
    }

    [Fact]
    public void A_missing_game_offers_a_refresh_and_a_failed_one_another_try()
    {
        Assert.Equal("Refresh library", CouchErrors.Describe(CouchErrorKind.GameMissing).ActionLabel);
        Assert.Equal("Try again", CouchErrors.Describe(CouchErrorKind.GameLaunchFailed).ActionLabel);
        Assert.Equal("Try again", CouchErrors.Describe(CouchErrorKind.LibraryUnreadable).ActionLabel);
    }

    /// <summary>The repository's src folder, found from the test's own folder.</summary>
    internal static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Couch.Core"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    /// <summary>
    /// No error screen exists only on paper (RELEASE-1.0 A-14): each kind is used by code that runs
    /// in the product, not just by the gallery, the capture modes or its own definition.
    /// </summary>
    [Fact]
    public void Every_error_kind_is_raised_somewhere_real()
    {
        char sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal)
                && !f.Contains($"{sep}Gallery{sep}", StringComparison.Ordinal)
                && !f.Contains($"{sep}Capture{sep}", StringComparison.Ordinal)
                && !f.EndsWith("Capture.cs", StringComparison.Ordinal)
                && !f.EndsWith("CouchErrors.cs", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();
        var never = CouchErrors.All
            .Where(kind => !files.Any(text => Regex.IsMatch(text, @"CouchErrorKind\." + kind + @"\b")))
            .ToList();
        Assert.True(never.Count == 0, "never raised outside the gallery and captures: " + string.Join(", ", never));
    }
}
