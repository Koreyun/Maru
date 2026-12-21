using System.Runtime.Versioning;
using Couch.Platform.Windows.Input;

namespace Couch.Tests.Platform;

[SupportedOSPlatform("windows10.0.17763")]
public class PowercfgTests
{
    [Fact]
    public void The_ac_screen_off_time_is_read_from_powercfg_output()
    {
        const string output = """
            Power Scheme GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (Balanced)
              Subgroup GUID: 7516b95f-f776-4464-8c53-06167f40cc99  (Display)
                Power Setting GUID: 3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e  (Turn off display after)
                  Current AC Power Setting Index: 0x00000258
                  Current DC Power Setting Index: 0x0000012c
            """;
        Assert.Equal(600, WindowsIdle.ParsePowercfg(output));
    }

    [Fact]
    public void Powercfg_is_read_in_another_Windows_language_too()
    {
        const string output = """
            GUID des Energieschemas: 381b4222-f694-41f0-9685-ff5bb260df2e  (Ausbalanciert)
              GUID der Untergruppe: 7516b95f-f776-4464-8c53-06167f40cc99  (Bildschirm)
                GUID der Energieeinstellung: 3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e  (Bildschirm ausschalten nach)
                  Minimal mögliche Einstellung: 0x00000000
                  Maximal mögliche Einstellung: 0xffffffff
                  Inkrement möglicher Einstellungen: 0x00000001
                  Einheiten möglicher Einstellungen: Sekunden
                Index der aktuellen Wechselstromeinstellung: 0x00000258
                Index der aktuellen Gleichstromeinstellung: 0x0000012c
            """;
        Assert.Equal(600, WindowsIdle.ParsePowercfg(output));
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", Couch.Platform.Windows.Performance.WindowsProcessorPower.ParseScheme(output));
    }

    [Fact]
    public void Unreadable_output_gives_nothing()
    {
        Assert.Null(WindowsIdle.ParsePowercfg("Access denied"));
    }

    [Fact]
    public void The_active_power_plan_is_read_from_powercfg_output()
    {
        Assert.Equal("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            Couch.Platform.Windows.Performance.WindowsProcessorPower.ParseScheme("Power Scheme GUID: 8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C  (High performance)"));
        Assert.Null(Couch.Platform.Windows.Performance.WindowsProcessorPower.ParseScheme("Access denied"));
    }
}
