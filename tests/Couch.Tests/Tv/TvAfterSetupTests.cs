using Couch.Core.Audio;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tv;
using Couch.Tv.AndroidTv;

namespace Couch.Tests.Tv;

/// <summary>The agent already runs while setup picks the TV: what setup chose is used at once, with no restart (2026-12-17).</summary>
public sealed class TvAfterSetupTests
{
    private sealed class Driver(string name) : ITvDriver, ITvVolume
    {
        public List<string> Did { get; } = [];
        public string Name => name;
        public TvProbe Probe() => new(true, name);
        public void WakeAndShowPc() => Did.Add("wake");
        public void GoHome() => Did.Add("home");
        public void Sleep() => Did.Add("sleep");
        public void Press(TvVolumeKey key, int times) => Did.Add("volume " + times);
        public bool WaitIdle(TimeSpan limit) { Did.Add("wait"); return true; }
    }

    [Fact]
    public void The_TV_type_chosen_in_setup_is_used_by_the_running_agent()
    {
        var log = ListSink.Logger([]);
        string brand = "androidtv";
        var android = new Driver("androidtv");
        var lg = new Driver("lg");
        int made = 0;
        var tv = new ChosenTv(() => brand, b => { made++; return b == "lg" ? lg : android; }, log);

        tv.WakeAndShowPc();
        Assert.Equal("androidtv", tv.Name);
        brand = "lg";
        tv.WakeAndShowPc();
        tv.Press(TvVolumeKey.Up, 2);
        Assert.Equal("lg", tv.Name);
        Assert.Equal(["wake"], android.Did);
        Assert.Equal(["wake", "volume 2"], lg.Did);
        brand = "androidtv";
        tv.GoHome();
        Assert.Equal(2, made); // each driver is made once
        tv.WaitIdle(TimeSpan.FromSeconds(1));
        Assert.Contains("wait", lg.Did); // what the earlier one still has on its way is waited for too
        Assert.Contains("wait", android.Did);
    }

    [Fact]
    public void Adb_downloaded_after_the_start_is_found_without_a_restart()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maru-adb-late-" + Guid.NewGuid().ToString("N"));
        string configured = Path.Combine(dir, "adb.exe");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "elsewhere", "adb.exe");
            var adb = new AdbProcess(() => path);
            Assert.NotEqual(configured, adb.Path);
            File.WriteAllText(configured, "");
            path = configured; // the setting changed and the file is there now
            Assert.Equal(configured, adb.Path);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void What_setup_saves_about_the_TV_needs_no_restart()
    {
        foreach (var name in new[] { "AdbPath", "TvBrand", "TvControl", "TvHdmiPort", "TvInputShellCommand", "TvWebOsInputId", "TvMonitorId", "DeskMonitorIds", "CouchAudioDevice", "ControllerHardwareId" })
            Assert.DoesNotContain(LiveSettings.RestartOnes, d => d.Name == name);
    }
}
