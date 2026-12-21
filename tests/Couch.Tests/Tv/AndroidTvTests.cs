using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;

namespace Couch.Tests.Tv;

public class AndroidTvTests
{
    private const string CouchFile = @"C:\Users\test\AppData\Local\Maru\tv-address.txt";
    private const string OldScriptsFile = @"C:\Users\test\AppData\Local\CouchMode\tv-address.txt";

    private readonly FakeWorld _w = new();
    private readonly FakeAdb _adb = new();
    private TvAddressStore Store => new(_w.Files, CouchFile);
    private AdbExeTransport Exe => new(_adb, settleAfterConnect: TimeSpan.Zero);

    [Fact]
    public void Wake_command_is_the_prototypes_and_asks_for_the_input_twice_from_standby()
    {
        string expected =
            "w=$(dumpsys power | grep -c mWakefulness=Awake); input keyevent 224; sleep 3; " +
            "am start -a android.intent.action.VIEW -d content://android.media.tv/passthrough/com.hisense.tv.hitvinput%2F.hdmi.HdmiTvInputService%2FHW6" +
            "; [ $w -eq 0 ] && { sleep 6; " +
            "am start -a android.intent.action.VIEW -d content://android.media.tv/passthrough/com.hisense.tv.hitvinput%2F.hdmi.HdmiTvInputService%2FHW6" +
            "; }";
        Assert.Equal(expected, AndroidTvCommands.WakeAndShowPc(TestPc.Settings));
    }

    [Fact]
    public void The_second_input_request_is_a_setting_that_can_be_switched_off()
    {
        var s = TestPc.After(new CouchSettings { TvResendInputFromStandby = false, TvInputShellCommand = "" }, nameof(CouchSettings.TvInputShellCommand));
        Assert.Equal("input keyevent 224; sleep 3; input keyevent 245", AndroidTvCommands.WakeAndShowPc(s));
    }

    [Theory]
    [InlineData(1, "input keyevent 243")]
    [InlineData(3, "input keyevent 245")]
    [InlineData(4, "input keyevent 246")]
    public void Without_a_custom_command_the_standard_hdmi_key_is_used(int port, string expected)
    {
        Assert.Equal(expected, AndroidTvCommands.Input(TestPc.After(new CouchSettings { TvInputShellCommand = "", TvHdmiPort = port }, nameof(CouchSettings.TvInputShellCommand), nameof(CouchSettings.TvHdmiPort))));
    }

    [Fact]
    public void Commands_go_out_in_the_background_as_connect_then_shell()
    {
        _w.Files.Files[CouchFile] = "192.168.1.50:5555\r\n";
        var tv = new AndroidTv(TestPc.Settings, Exe, Store, _w.Log);

        tv.GoHome();

        var batch = Assert.Single(_adb.Background);
        Assert.Equal(["connect", "192.168.1.50:5555"], batch[0]);
        Assert.Equal(["-s", "192.168.1.50:5555", "shell", "input keyevent 3"], batch[1]);
        Assert.Contains("tv: home screen", _w.LogLines());
    }

    [Fact]
    public void Wake_is_logged_like_the_prototype()
    {
        _w.Files.Files[CouchFile] = "192.168.1.50:5555";
        new AndroidTv(TestPc.Settings, Exe, Store, _w.Log).WakeAndShowPc();
        Assert.Contains("tv: wake + HDMI 3", _w.LogLines());
    }

    [Fact]
    public void Only_marus_own_address_file_is_read()
    {
        _w.Files.Files[OldScriptsFile] = "192.168.1.77:5555";
        Assert.Equal(("", ""), Store.Read());
        Assert.Empty(_w.Files.Writes);
    }

    [Fact]
    public void Not_set_up_means_nothing_is_sent()
    {
        new AndroidTv(TestPc.Settings, Exe, Store, _w.Log).Sleep();
        Assert.Empty(_adb.Background);
        Assert.Contains("tv: not set up yet (run maru-agent tv setup); skipping", _w.LogLines());
    }

    [Fact]
    public void Tv_control_off_sends_nothing_and_logs_nothing()
    {
        _w.Files.Files[CouchFile] = "192.168.1.50:5555";
        new AndroidTv(TestPc.After(new CouchSettings { TvControl = false }), Exe, Store, _w.Log).GoHome();
        Assert.Empty(_adb.Background);
        Assert.Empty(_w.LogLines());
    }

    [Theory]
    [InlineData("192.168.1.50", "192.168.1.50:5555")]
    [InlineData(" 192.168.1.50:5556 ", "192.168.1.50:5556")]
    public void Setup_saves_the_address_with_the_adb_port(string given, string saved)
    {
        Assert.Equal(saved, Store.Save(given));
        Assert.Equal(saved, _w.Files.Files[CouchFile]);
    }

    [Fact]
    public void Setup_explains_the_permission_prompt()
    {
        _w.Files.Files[CouchFile] = "192.168.1.50:5555";
        _adb.Replies["devices"] = "List of devices attached\n192.168.1.50:5555\tunauthorized";
        var lines = new AndroidTvSetup(TestPc.Settings, Exe, Store, _w.Log).Run(null, "folder").ToList();
        Assert.Contains(lines, l => l.Contains("Always allow from this computer"));
        Assert.DoesNotContain(_adb.Ran, a => a.Contains("shell"));
    }

    [Fact]
    public void Setup_without_adb_says_where_to_put_it()
    {
        var noAdb = new FakeAdb { Path = null };
        var lines = new AndroidTvSetup(TestPc.Settings, new AdbExeTransport(noAdb, TimeSpan.Zero), Store, _w.Log).Run("192.168.1.50", "C:\\x").ToList();
        Assert.StartsWith("adb.exe not found", lines[0]);
    }

    internal sealed class FakeAdb : IAdb
    {
        public string? Path { get; init; } = @"C:\platform-tools\adb.exe";
        public List<IReadOnlyList<string>[]> Background { get; } = [];
        public List<IReadOnlyList<string>> Ran { get; } = [];
        public Dictionary<string, string> Replies { get; } = [];

        public (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Ran.Add(arguments);
            return (0, Replies.GetValueOrDefault(arguments[0], ""));
        }

        /// <summary>What the next background run ends with (a TV still busy waking).</summary>
        public Queue<Task> Busy { get; } = [];

        public Task RunInBackground(params IReadOnlyList<string>[] commands)
        {
            Background.Add(commands);
            return Busy.TryDequeue(out var t) ? t : Task.CompletedTask;
        }
    }
}
