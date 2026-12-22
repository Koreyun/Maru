using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Setup;

namespace Couch.Tests.Setup;

public class SetupRehearsalTests
{
    private static readonly AudioDevice Desk = new("{desk}", "Speakers (Realtek(R) Audio)");
    private static readonly AudioDevice Tv = new("{tv}", "HISENSE (NVIDIA High Definition Audio)");

    private static IReadOnlyList<DetectedScreen> OwnersDesk() => SetupRules.Screens(SetupRulesTests.Desk());

    [Fact]
    public void The_owners_choices_pass_and_the_desk_comes_back_exactly()
    {
        var r = SetupRehearsal.Run(TestPc.Settings, OwnersDesk(), [Desk], "{desk}", minAnimate: 0);
        Assert.True(r.Passed, string.Join("\n", r.Problems.Concat(r.Log)));
        Assert.Empty(r.Problems);
        Assert.StartsWith("The rehearsal passed", r.Verdict);
        // The real session ran: the TV woke, the screens moved, and every change was a dry run.
        Assert.Contains(r.Log, l => l == DryRun.Prefix + "wake the TV and switch it to the PC's input");
        Assert.Contains(r.Log, l => l.StartsWith(DryRun.Prefix + "change the screens: /disable GSM5CE9 AOC2590", StringComparison.Ordinal));
        Assert.Contains(r.Log, l => l.StartsWith(DryRun.Prefix + "make {simulated-tv-sound}", StringComparison.Ordinal));
        Assert.Contains(r.Log, l => l.Contains("desk as before"));
    }

    [Fact]
    public void Window_animations_that_were_off_stay_off()
    {
        // The owner's desk baseline is animations off (0): "as before" means still 0.
        var r = SetupRehearsal.Run(TestPc.Settings, OwnersDesk(), [Desk, Tv], "{desk}", minAnimate: 0);
        Assert.True(r.DeskBack);
        Assert.Contains("animations 0", r.Log.Last());
    }

    [Fact]
    public void A_tv_windows_has_never_seen_is_named_as_the_problem()
    {
        var s = TestPc.After(new CouchSettings { TvMonitorId = "SAM7066" });
        var r = SetupRehearsal.Run(s, OwnersDesk(), [Desk], "{desk}");
        Assert.False(r.Passed);
        Assert.Contains("The TV is not one of the screens Windows has seen. Choose the TV again.", r.Problems);
        Assert.True(r.DeskBack); // and the desk is still left as it was
    }

    [Fact]
    public void No_sound_switch_and_no_tv_control_still_rehearse()
    {
        var s = TestPc.After(new CouchSettings { CouchAudioDevice = "", TvControl = false });
        var r = SetupRehearsal.Run(s, OwnersDesk(), [Desk], "{desk}");
        Assert.True(r.Passed, string.Join("\n", r.Problems));
        Assert.DoesNotContain(r.Log, l => l.Contains("wake the TV"));
    }

    [Fact]
    public void Missing_tools_are_named_in_plain_words_with_what_to_do()
    {
        var missing = SetupRules.MissingTools(TestPc.Settings, _ => false);
        // The way it names is a real one, and one everybody has: never the Tester page.
        var adb = SettingsCatalog.Get(nameof(CouchSettings.AdbPath));
        Assert.NotEqual(SettingTier.Tester, adb.Tier);
        Assert.Contains(missing.Single(m => m.Tool == "adb").WhatToDo, w => w.Contains($"{SettingsCatalog.GroupLabel(adb.Group)} › {SettingsCatalog.MoreTitle} › {adb.Label}"));
        Assert.Equal(["adb"], missing.Select(m => m.Tool));
        // An LG is reached without adb, and the screens move with no tool at all.
        Assert.Empty(SetupRules.MissingTools(TestPc.After(new CouchSettings { TvBrand = "lg" }), _ => false));
        Assert.Equal("Google's Android tool is missing", missing[0].Title);
        // The built-in connection is a Tester setting: nobody else could find it.
        Assert.DoesNotContain(missing[0].WhatToDo, s => s.Contains("Built in"));
        // Every step fits the TV's three lines: short sentences, one thing each.
        Assert.All(missing.SelectMany(m => m.WhatToDo.Append(m.Why)), s => Assert.InRange(s.Length, 1, 130));
    }

    [Fact]
    public void Tools_that_are_there_or_not_needed_are_not_named()
    {
        Assert.Empty(SetupRules.MissingTools(TestPc.Settings, _ => true));
        // The owner's case: adb.exe is not at the default path but on PATH (the TV connection finds it there).
        Assert.DoesNotContain(SetupRules.MissingTools(TestPc.Settings, _ => false, adbFound: _ => true), m => m.Tool == "adb");
        var noNeed = TestPc.After(new CouchSettings { CouchDisplay = "extend", TvAdbClient = "builtin" });
        Assert.Empty(SetupRules.MissingTools(noNeed, _ => false));
        Assert.Empty(SetupRules.MissingTools(TestPc.After(new CouchSettings { CouchDisplay = "none", TvControl = false }), _ => false));
    }
}
