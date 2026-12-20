namespace Couch.Core.Settings;

/// <summary>
/// Whether this is a tester build. Tester builds show the Tester settings page (SettingTier.Tester:
/// engine tuning, timing and workarounds). The tester repository turns on the tester tools
/// define in Directory.Build.props; scripts/export-release.ps1 takes it out, and cuts the block
/// below, in the public release copy, so the public build has no Tester page. (The define's name
/// is written only on the #if line: the export refuses a file that still names it after the cut.)
/// </summary>
public static class BuildFlavor
{
    public static bool Tester { get; } = IsTester();

    private static bool IsTester()
    {
        bool tester = false;
        return tester;
    }
}
