using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tv;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;

namespace Couch.Tests.Tv;

/// <summary>The two adb transports, the key store and the TV driver choice. No network, no real files.</summary>
public class AdbTransportTests
{
    private const string CouchFile = @"C:\Users\test\AppData\Local\Maru\tv-address.txt";
    private const string KeyFile = @"C:\Users\test\AppData\Local\Maru\adbkey";
    private const string SdkKeyFile = @"C:\Users\test\.android\adbkey";
    private const string Tv = "192.168.1.50:5555";

    private readonly FakeWorld _w = new();
    private TvAddressStore Store => new(_w.Files, CouchFile);

    private static readonly AdbNativeTimeouts Fast = new()
    {
        Connect = TimeSpan.FromSeconds(1),
        Reply = TimeSpan.FromSeconds(2),
        BackgroundAuthWait = TimeSpan.FromMilliseconds(300),
        BackgroundShell = TimeSpan.FromSeconds(2),
    };

    /// <summary>Couch's key store already holding the shared test key, so no slow key generation.</summary>
    private AdbKeyStore Keys()
    {
        _w.Files.Files[KeyFile] = AdbProtocolTests.TestKey.ExportPkcs8PrivateKeyPem();
        _w.Files.Files[KeyFile + ".pub"] = AdbProtocolTests.TestPublicKey;
        return new AdbKeyStore(_w.Files, KeyFile, readOnly: false, "couch@test", _w.Log);
    }

    private FakeAdbDevice TrustingTv() => new() { TrustedKeys = { AdbProtocolTests.TestKey } };

    // ---- the same commands either way ----

    [Fact]
    public async Task AndroidTv_sends_identical_shell_commands_through_adb_exe_and_the_builtin_client()
    {
        _w.Files.Files[CouchFile] = Tv;
        var settings = TestPc.Settings;

        var exe = new AndroidTvTests.FakeAdb();
        var viaExe = new AndroidTv(settings, new AdbExeTransport(exe), Store, _w.Log);
        var connector = new FakeConnector(TrustingTv);
        var native = new AdbNative(Keys(), connector, _w.Log, Fast);
        var viaNative = new AndroidTv(settings, native, Store, _w.Log);

        foreach (var tv in new[] { viaExe, viaNative })
        {
            tv.WakeAndShowPc();
            tv.GoHome();
            tv.Sleep();
        }
        await native.Pending;

        var exeShell = exe.Background.Select(batch => batch[1][3]).ToList();
        var nativeShell = connector.Devices.SelectMany(d => d.ShellCommands).ToList();
        Assert.Equal([AndroidTvCommands.WakeAndShowPc(settings), AndroidTvCommands.Home, AndroidTvCommands.Sleep], exeShell);
        Assert.Equal(exeShell, nativeShell);
        Assert.All(connector.Asked, a => Assert.Equal(Tv, a));
    }

    [Fact]
    public void Adb_exe_transport_runs_the_prototypes_connect_then_shell()
    {
        var exe = new AndroidTvTests.FakeAdb();
        new AdbExeTransport(exe).ShellInBackground(Tv, "input keyevent 3");
        var batch = Assert.Single(exe.Background);
        Assert.Equal(["connect", Tv], batch[0]);
        Assert.Equal(["-s", Tv, "shell", "input keyevent 3"], batch[1]);
    }

    // ---- built-in client: background sends ----

    [Fact]
    public async Task Background_sends_do_not_block_and_go_out_in_order()
    {
        var gate = new ManualResetEventSlim(false);
        // The connection is held for up to 30 s; the two calls must return long before it is let go.
        // Judged by whether they return while it is held, not by a stopwatch, so a busy PC cannot fail it.
        var connector = new FakeConnector(() => { gate.Wait(TimeSpan.FromSeconds(30)); return TrustingTv(); });
        var native = new AdbNative(Keys(), connector, _w.Log, Fast);

        var calls = Task.Run(() =>
        {
            native.ShellInBackground(Tv, "first");
            native.ShellInBackground(Tv, "second");
        });
        Assert.Same(calls, await Task.WhenAny(calls, Task.Delay(TimeSpan.FromSeconds(10)))); // "ShellInBackground must return at once, not wait for the connection"
        Assert.False(gate.IsSet);

        gate.Set();
        await native.Pending;
        Assert.Equal(["first", "second"], connector.Devices.SelectMany(d => d.ShellCommands));
        Assert.All(connector.Devices, d => Assert.True(d.Disposed)); // one connection per command, always closed
    }

    [Fact]
    public async Task Every_background_send_is_logged_before_and_after()
    {
        var native = new AdbNative(Keys(), new FakeConnector(TrustingTv), _w.Log, Fast);
        native.ShellInBackground(Tv, "input keyevent 3");
        await native.Pending;
        var lines = _w.LogLines();
        Assert.Contains($"tv: builtin adb: sending to {Tv}: input keyevent 3", lines);
        Assert.Contains(lines, l => l.StartsWith("tv: builtin adb: done in ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_tv_is_logged_and_nothing_throws()
    {
        var native = new AdbNative(Keys(), new FakeConnector(TrustingTv) { Fail = new TimeoutException() }, _w.Log, Fast);
        native.ShellInBackground(Tv, "input keyevent 3");
        await native.Pending;
        Assert.Contains(_w.LogLines(), l => l.Contains("not sent (Unreachable"));
    }

    [Fact]
    public async Task A_tv_that_has_not_allowed_this_pc_is_logged_with_what_to_do()
    {
        var native = new AdbNative(Keys(), new FakeConnector(() => new FakeAdbDevice()), _w.Log, Fast);
        native.ShellInBackground(Tv, "input keyevent 3");
        await native.Pending;
        Assert.Contains(_w.LogLines(), l => l.Contains("not sent (Unauthorized") && l.Contains("tv setup --live"));
    }

    [Theory]
    [InlineData("10.0.0.9", "10.0.0.9", 5555)]
    [InlineData(" 10.0.0.9:5556 ", "10.0.0.9", 5556)]
    [InlineData("tv.local", "tv.local", 5555)]
    public void Addresses_take_adbs_port_by_default(string given, string host, int port)
    {
        Assert.True(AdbNative.TryParse(given, out string h, out int p));
        Assert.Equal((host, port), (h, p));
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.0.9:x")]
    [InlineData("10.0.0.9:70000")]
    public void Bad_addresses_are_refused(string given) => Assert.False(AdbNative.TryParse(given, out _, out _));

    // ---- built-in client: setup ----

    [Fact]
    public void Setup_with_the_builtin_client_explains_the_prompt_when_the_tv_does_not_allow()
    {
        _w.Files.Files[CouchFile] = Tv;
        var connector = new FakeConnector(() => new FakeAdbDevice { Silent = false, Prompt = FakeAdbDevice.PromptAnswer.Close });
        var native = new AdbNative(Keys(), connector, _w.Log, Fast);

        var lines = new AndroidTvSetup(TestPc.Settings, native, Store, _w.Log).Run(null, "folder").ToList();

        Assert.Contains(lines, l => l.Contains("Always allow from this computer"));
        Assert.Empty(connector.Devices.SelectMany(d => d.ShellCommands));
    }

    [Fact]
    public void Setup_with_the_builtin_client_wakes_the_tv_once_connected()
    {
        _w.Files.Files[CouchFile] = Tv;
        var connector = new FakeConnector(() => new FakeAdbDevice { Prompt = FakeAdbDevice.PromptAnswer.Allow });
        var native = new AdbNative(Keys(), connector, _w.Log, Fast);

        var lines = new AndroidTvSetup(TestPc.Settings, native, Store, _w.Log).Run(null, "folder").ToList();

        Assert.Contains(lines, l => l.StartsWith("Connected.", StringComparison.Ordinal));
        Assert.Equal([AndroidTvCommands.WakeAndShowPc(TestPc.Settings), "dumpsys tv_input"],
            connector.Devices.SelectMany(d => d.ShellCommands));
    }

    // ---- keys ----

    [Fact]
    public void A_missing_key_is_made_once_in_adbs_formats_and_never_logged()
    {
        var store = new AdbKeyStore(_w.Files, KeyFile, readOnly: false, "couch@test", _w.Log);

        var key = store.Key();

        Assert.Equal(2048, key.KeySize);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", _w.Files.Files[KeyFile]);
        Assert.Equal(store.PublicKeyText() + "\n", _w.Files.Files[KeyFile + ".pub"]);
        Assert.Same(key, store.Key());
        Assert.Equal([KeyFile, KeyFile + ".pub"], _w.Files.Writes);
        Assert.DoesNotContain(_w.LogLines(), l => l.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase) || l.Contains("MII", StringComparison.Ordinal));

        var again = new AdbKeyStore(_w.Files, KeyFile, readOnly: false, "couch@test", _w.Log);
        Assert.Equal(store.PublicKeyText(), again.PublicKeyText()); // loaded, not made anew
    }

    [Fact]
    public void The_sdk_key_is_only_used_when_asked_and_is_never_written()
    {
        _w.Files.Files[SdkKeyFile] = AdbProtocolTests.TestKey.ExportPkcs8PrivateKeyPem();

        var off = AdbKeyStore.Choose(_w.Files, useSdkKey: false, KeyFile, SdkKeyFile, "couch@test", _w.Log);
        Assert.Equal(KeyFile, off.PrivateKeyPath);

        var on = AdbKeyStore.Choose(_w.Files, useSdkKey: true, KeyFile, SdkKeyFile, "couch@test", _w.Log);
        Assert.Equal(SdkKeyFile, on.PrivateKeyPath);
        Assert.True(on.ReadOnly);
        Assert.Equal(TestPublicKeyFor("couch@test"), on.PublicKeyText());
        Assert.Empty(_w.Files.Writes); // no adbkey.pub written next to the SDK's key
    }

    [Fact]
    public void A_missing_sdk_key_falls_back_to_couchs_own_and_says_so()
    {
        var store = AdbKeyStore.Choose(_w.Files, useSdkKey: true, KeyFile, SdkKeyFile, "couch@test", _w.Log);
        Assert.Equal(KeyFile, store.PrivateKeyPath);
        Assert.Contains(_w.LogLines(), l => l.Contains("TvAdbUseSdkKey is on but"));
    }

    private static string TestPublicKeyFor(string name) => AdbPublicKey.FileText(AdbProtocolTests.TestKey.ExportParameters(false), name);

    // ---- choosing the transport and the driver ----

    [Theory]
    [InlineData("adb.exe", "adb.exe")]
    [InlineData("builtin", "builtin")]
    [InlineData("BUILTIN", "builtin")]
    [InlineData("something", "adb.exe")]
    public void TvAdbClient_picks_the_transport(string setting, string expected)
    {
        var t = AdbTransports.Create(TestPc.After(new CouchSettings { TvAdbClient = setting }), new AndroidTvTests.FakeAdb(),
            () => new AdbNative(Keys(), new FakeConnector(TrustingTv), _w.Log), _w.Log);
        Assert.Equal(expected, t.Name);
    }

    [Fact]
    public void The_default_transport_is_adb_exe_and_the_builtin_one_is_not_even_built()
    {
        bool built = false;
        var t = AdbTransports.Create(TestPc.Settings, new AndroidTvTests.FakeAdb(), () => { built = true; return null!; }, _w.Log);
        Assert.IsType<AdbExeTransport>(t);
        Assert.False(built);
    }

    [Fact]
    public void TvBrand_picks_the_driver_and_none_leaves_the_tv_alone()
    {
        var exe = new AndroidTvTests.FakeAdb();
        ITvDriver Make(string brand) => TvDrivers.Create(TestPc.After(new CouchSettings { TvBrand = brand }),
            () => new AndroidTv(TestPc.Settings, new AdbExeTransport(exe), Store, _w.Log), _w.Log);

        Assert.Equal("androidtv", Make("androidtv").Name);
        Assert.Equal("androidtv", Make("AndroidTV").Name);

        var none = Make("none");
        Assert.Equal("none", none.Name);
        none.WakeAndShowPc();
        none.GoHome();
        Assert.False(none.Probe().Ready);
        Assert.Empty(exe.Background);

        Assert.Equal("none", Make("webos").Name);
        Assert.Contains(_w.LogLines(), l => l.Contains("TvBrand 'webos' is not a known TV driver"));
    }

    [Fact]
    public void Probe_says_what_is_missing_without_contacting_the_tv()
    {
        var exe = new AndroidTvTests.FakeAdb();
        var tv = new AndroidTv(TestPc.Settings, new AdbExeTransport(exe), Store, _w.Log);
        Assert.Contains("not set up", tv.Probe().Summary);

        _w.Files.Files[CouchFile] = Tv;
        var p = tv.Probe();
        Assert.True(p.Ready);
        Assert.Contains("via adb.exe", p.Summary);
        Assert.Empty(exe.Ran);
        Assert.Empty(exe.Background);
    }
}
