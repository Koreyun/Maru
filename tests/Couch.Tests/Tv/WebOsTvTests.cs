using System.Collections.Concurrent;
using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tv;
using Couch.Tv.WebOs;

namespace Couch.Tests.Tv;

/// <summary>The LG webOS driver against a fake TV: nothing here touches the network or a real TV.</summary>
public class WebOsTvTests
{
    private const string PairingFile = @"C:\Users\test\AppData\Local\Maru\lg-tv.json";
    private const string Key = "0123456789abcdef0123456789abcdef";

    private readonly FakeWorld _w = new();
    private readonly MemoryFileSystem _files = new();
    private readonly FakeLg _tv = new();
    private WebOsPairingStore Store => new(_files, PairingFile);

    private void Paired(string mac = "02:00:5e:10:00:02") =>
        Store.Save(new WebOsPairing("192.168.1.50", mac, Key));

    private WebOsTv Driver(CouchSettings? s = null) => new(s ?? TestPc.Settings, _tv, Store, _w.Log)
    {
        Delay = _ => Task.CompletedTask,
        ConnectTimeout = TimeSpan.FromSeconds(1),
        RetryGap = TimeSpan.FromSeconds(1),
        RequestTimeout = TimeSpan.FromMilliseconds(500),
    };

    private static async Task Run(WebOsTv tv, Action act)
    {
        act();
        Assert.True(await Task.WhenAny(tv.Pending, Task.Delay(TimeSpan.FromSeconds(10))) == tv.Pending, "the driver's job did not finish");
    }

    [Fact]
    public async Task Wakes_registers_with_the_saved_key_and_switches_to_the_pcs_input()
    {
        Paired();
        _tv.Foreground.Enqueue("com.webos.app.home");
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);

        Assert.Single(_tv.WakePackets);
        Assert.Equal(Key, _tv.RegisteredWith);
        var switches = _tv.Requests.Where(r => r.Uri == WebOsProtocol.SwitchInput).ToList();
        Assert.Single(switches);
        Assert.Equal("HDMI_1", switches[0].Payload.GetProperty("inputId").GetString());
        Assert.Contains(_w.LogLines(), l => l.Contains("state before: power Active, showing com.webos.app.home"));
        Assert.Contains(_w.LogLines(), l => l.Contains("after: showing com.webos.app.hdmi1"));
        Assert.DoesNotContain(_w.LogLines(), l => l.Contains(Key)); // the pairing key is a secret
    }

    [Fact]
    public async Task An_empty_app_mid_switch_is_read_again_and_not_taken_for_a_dropped_request()
    {
        Paired();
        _tv.FailConnects = 1; // waking, so a dropped request would be sent again
        _tv.Foreground.Enqueue("amazon");
        _tv.Foreground.Enqueue(""); // what the LG answered 2.8 s after switchInput
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.SwitchInput);
        Assert.Contains(_w.LogLines(), l => l.Contains("after: showing com.webos.app.hdmi1"));
    }

    [Fact]
    public void Exiting_waits_a_bounded_time_for_the_home_screen_command()
    {
        // Leave couch mode, then the process exits (tray Quit, maru-agent desk): the job must not die with it.
        Paired();
        var slow = new WebOsTv(TestPc.Settings, _tv, Store, _w.Log) { Delay = _ => Task.Delay(200) };
        Assert.True(slow.WaitIdle(TimeSpan.FromSeconds(1))); // nothing on its way: no wait

        _tv.FailConnects = 1; // the home screen job is quick; a waking TV takes a retry gap first
        slow.WakeAndShowPc();
        Assert.False(slow.WaitIdle(TimeSpan.FromMilliseconds(20)));
        Assert.Contains(_w.LogLines(), l => l.Contains("not done in time"));

        Assert.True(slow.WaitIdle(TimeSpan.FromSeconds(10)));
        slow.GoHome();
        Assert.True(slow.WaitIdle(TimeSpan.FromSeconds(10)));
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.Launch);
    }

    [Fact]
    public async Task Already_on_the_pcs_input_it_is_not_switched_again()
    {
        Paired();
        _tv.Foreground.Enqueue("com.webos.app.hdmi1");
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.DoesNotContain(_tv.Requests, r => r.Uri == WebOsProtocol.SwitchInput);
        Assert.Contains(_w.LogLines(), l => l.Contains("already showing HDMI_1"));
    }

    [Fact]
    public async Task From_standby_it_retries_the_connection_and_asks_for_the_input_again()
    {
        Paired();
        _tv.FailConnects = 3;
        _tv.Foreground.Enqueue("com.webos.app.home"); // before
        _tv.Foreground.Enqueue("com.webos.app.home"); // the first switch was dropped
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);

        Assert.Equal(4, _tv.ConnectAttempts);
        Assert.Equal(2, _tv.Requests.Count(r => r.Uri == WebOsProtocol.SwitchInput));
        Assert.Contains(_w.LogLines(), l => l.Contains("TvResendInputFromStandby"));
    }

    [Theory]
    [InlineData(WebOsProtocol.SwitchInput, "silent")] // still starting: no answer in time
    [InlineData(WebOsProtocol.SwitchInput, "closed")] // the connection dropped
    [InlineData(WebOsProtocol.SwitchInput, "error")]
    [InlineData("register", "silent")]
    public async Task A_waking_tv_that_does_not_answer_is_asked_again_on_a_new_connection(string what, string how)
    {
        Paired();
        _tv.FailConnects = 1;
        _tv.FailOnce = (what, how);
        _tv.Foreground.Enqueue("com.webos.app.home");
        if (what != "register") _tv.Foreground.Enqueue("com.webos.app.home");
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.Contains(_w.LogLines(), l => l.Contains("after: showing com.webos.app.hdmi1"));
        Assert.Equal(3, _tv.ConnectAttempts);
        Assert.DoesNotContain(_w.LogLines(), l => l.Contains("did not accept the saved pairing key"));
    }

    [Fact]
    public async Task A_screen_that_will_not_turn_on_by_request_is_still_switched()
    {
        Paired();
        _tv.Power = "Screen Off";
        _tv.FailOnce = (WebOsProtocol.TurnOnScreen, "error");
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.SwitchInput);
        Assert.Equal(1, _tv.ConnectAttempts);
    }

    [Fact]
    public async Task Pairing_is_kept_when_the_tv_hangs_up_right_after_accept()
    {
        _tv.FailOnce = (WebOsProtocol.ConnectionInfo, "closed");
        var r = await Pairer().PairAsync("192.168.1.50");
        Assert.Equal(FakeLg.IssuedKey, r.Pairing?.ClientKey);
        Assert.Equal(FakeLg.IssuedKey, Store.Read()?.ClientKey);
    }

    [Fact]
    public void The_volume_watch_connects_again_when_the_connection_died_without_a_word()
    {
        Paired();
        using var watch = new WebOsVolumeWatch(Store.Read()!, _tv, _w.Log)
        {
            Timeout = TimeSpan.FromMilliseconds(100), RetryGap = TimeSpan.FromMilliseconds(10), Quiet = TimeSpan.FromMilliseconds(50),
        };
        // Checks are answered: one connection lasts.
        Assert.True(SpinWait.SpinUntil(() => _tv.Requests.Count(r => r.Uri == WebOsProtocol.GetVolume) >= 4, TimeSpan.FromSeconds(20)));
        int before = _tv.ConnectAttempts;
        _tv.Dead = true; // the router restarted: nothing is answered, nothing is closed
        Assert.True(SpinWait.SpinUntil(() => _tv.ConnectAttempts > before, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void A_refused_key_stops_the_volume_watch_instead_of_asking_every_few_seconds()
    {
        // Each register with a key the TV no longer takes can bring its Accept prompt over the film.
        Paired();
        _tv.AcceptKey = false;
        using var watch = new WebOsVolumeWatch(Store.Read()!, _tv, _w.Log)
        {
            Timeout = TimeSpan.FromMilliseconds(100), RetryGap = TimeSpan.FromMilliseconds(10), Quiet = TimeSpan.FromMilliseconds(50),
        };
        Assert.True(SpinWait.SpinUntil(() => _tv.ConnectAttempts >= 1, TimeSpan.FromSeconds(10)));
        Thread.Sleep(300);
        Assert.Equal(1, _tv.ConnectAttempts);
    }

    [Fact]
    public async Task The_second_request_is_the_named_workaround_and_can_be_switched_off()
    {
        Paired();
        _tv.FailConnects = 1;
        _tv.Foreground.Enqueue("com.webos.app.home");
        _tv.Foreground.Enqueue("com.webos.app.home");
        var tv = Driver(TestPc.After(new CouchSettings { TvResendInputFromStandby = false }));
        await Run(tv, tv.WakeAndShowPc);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.SwitchInput);
    }

    [Fact]
    public async Task A_tv_that_never_answers_is_given_up_on_after_the_wake_time()
    {
        Paired();
        _tv.FailConnects = int.MaxValue;
        var tv = Driver(TestPc.After(new CouchSettings { TvWebOsWakeSeconds = 10 }));
        await Run(tv, tv.WakeAndShowPc);
        Assert.Equal(5, _tv.ConnectAttempts); // 10 s / (1 s connect + 1 s gap)
        Assert.Contains(_w.LogLines(), l => l.Contains("no answer from 192.168.1.50") && l.Contains("the input was not switched"));
    }

    [Fact]
    public async Task A_refused_key_switches_nothing_and_says_how_to_pair_again()
    {
        Paired();
        _tv.AcceptKey = false;
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.Empty(_tv.Requests);
        Assert.Contains(_w.LogLines(), l => l.Contains("did not accept the saved pairing key"));
    }

    [Fact]
    public async Task Without_a_mac_it_tries_once_and_says_it_cannot_wake_the_tv()
    {
        Paired(mac: "");
        _tv.FailConnects = int.MaxValue;
        var tv = Driver();
        await Run(tv, tv.WakeAndShowPc);
        Assert.Empty(_tv.WakePackets);
        Assert.Equal(1, _tv.ConnectAttempts);
        Assert.Contains(_w.LogLines(), l => l.Contains("no usable MAC"));
    }

    [Fact]
    public void Not_set_up_or_switched_off_it_sends_nothing()
    {
        var tv = Driver();
        tv.WakeAndShowPc();
        Assert.Equal(0, _tv.ConnectAttempts);
        Assert.Contains(_w.LogLines(), l => l.Contains("not paired yet"));
        Assert.False(tv.Probe().Ready);

        Paired();
        var off = Driver(TestPc.After(new CouchSettings { TvControl = false }));
        off.WakeAndShowPc();
        off.GoHome();
        off.Sleep();
        Assert.Equal(0, _tv.ConnectAttempts);
        Assert.Contains("TvControl is off", off.Probe().Summary);
    }

    [Fact]
    public async Task Home_launches_the_home_app_without_waking_and_sleep_turns_an_active_tv_off()
    {
        Paired();
        var tv = Driver();
        await Run(tv, tv.GoHome);
        Assert.Empty(_tv.WakePackets);
        var launch = Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.Launch);
        Assert.Equal("com.webos.app.home", launch.Payload.GetProperty("id").GetString());

        await Run(tv, tv.Sleep);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.TurnOff);

        _tv.Power = "Active Standby";
        await Run(tv, tv.Sleep);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.TurnOff); // not sent again: it could wake the TV
    }

    [Fact]
    public async Task A_slow_status_read_does_not_cost_the_home_or_sleep_command()
    {
        // A read given up on ends the connection (ClientWebSocket): the command after it went on a dead one.
        Paired();
        var tv = Driver();
        _tv.FailOnce = (WebOsProtocol.ForegroundApp, "silent");
        await Run(tv, tv.GoHome);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.Launch);

        _tv.FailOnce = (WebOsProtocol.PowerState, "silent");
        await Run(tv, tv.Sleep);
        Assert.Single(_tv.Requests, r => r.Uri == WebOsProtocol.TurnOff);
    }

    [Fact]
    public void Probe_reads_the_pairing_without_contacting_the_tv()
    {
        Paired();
        var p = Driver().Probe();
        Assert.True(p.Ready);
        Assert.Contains("192.168.1.50", p.Summary);
        Assert.Contains("HDMI_1", p.Summary);
        Assert.DoesNotContain(Key, p.Summary);
        Assert.Equal(0, _tv.ConnectAttempts);
    }

    [Fact]
    public void The_pairing_is_imported_from_the_lg_tool_folder()
    {
        _files.WriteAllText(@"C:\repo\tools\lg-tv\tv.json", """{ "ip": "192.168.1.50", "mac": "02:00:5e:10:00:02" }""");
        Assert.Null(WebOsPairingStore.FromToolFolder(_files, @"C:\repo\tools\lg-tv", out string missing));
        Assert.Contains("client-key.json not found", missing);

        _files.WriteAllText(@"C:\repo\tools\lg-tv\client-key.json", $$"""{ "192.168.1.50": "{{Key}}" }""");
        var p = WebOsPairingStore.FromToolFolder(_files, @"C:\repo\tools\lg-tv", out _);
        Assert.Equal(new WebOsPairing("192.168.1.50", "02:00:5e:10:00:02", Key), p);
        Store.Save(p!);
        Assert.Equal(p, Store.Read());
    }

    [Fact]
    public void Protocol_pieces()
    {
        var packet = WebOsProtocol.MagicPacket("02:00:5e:10:00:02")!;
        Assert.Equal(102, packet.Length);
        Assert.All(packet.Take(6), b => Assert.Equal(0xFF, b));
        Assert.Equal(new byte[] { 0x02, 0x00, 0x5e, 0x10, 0x00, 0x02 }, packet.Skip(96).ToArray());
        Assert.Equal(packet, WebOsProtocol.MagicPacket("02-00-5E-10-00-02"));
        Assert.Null(WebOsProtocol.MagicPacket(""));
        Assert.Null(WebOsProtocol.MagicPacket("02:00:5e:10:00"));
        Assert.Equal("com.webos.app.hdmi3", WebOsProtocol.InputApp("HDMI_3"));

        using var reg = JsonDocument.Parse(WebOsProtocol.Register(Key));
        Assert.Equal("register", reg.RootElement.GetProperty("type").GetString());
        Assert.Equal(Key, reg.RootElement.GetProperty("payload").GetProperty("client-key").GetString());
        var manifest = reg.RootElement.GetProperty("payload").GetProperty("manifest");
        Assert.Equal("com.maru.couch", manifest.GetProperty("appId").GetString());
        // Unsigned: the TV blacklisted LG's public test-signed manifest (2026-11-29).
        Assert.False(manifest.TryGetProperty("signatures", out _));
        Assert.Contains("CONTROL_INPUT_TV", manifest.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }


    [Fact]
    public void TvBrand_lg_picks_the_lg_driver()
    {
        var lg = Driver();
        var picked = TvDrivers.Create(TestPc.After(new CouchSettings { TvBrand = "LG" }), () => throw new InvalidOperationException("not Android"), _w.Log, () => lg);
        Assert.Same(lg, picked);
        Assert.Equal("lg", picked.Name);
    }

    private WebOsPairer Pairer() => new(_tv, Store, _w.Log)
    {
        ConnectTimeout = TimeSpan.FromSeconds(1),
        AcceptWait = TimeSpan.FromMilliseconds(300),
        RequestTimeout = TimeSpan.FromMilliseconds(500),
    };

    [Fact]
    public async Task Pairing_asks_the_tv_without_a_key_and_saves_the_key_and_mac_it_gives()
    {
        var said = new List<string>();
        var r = await Pairer().PairAsync("192.168.1.50", said.Add);

        Assert.True(r.Ok);
        Assert.True(_tv.RegisteredWithoutKey);
        Assert.Contains("Choose Accept on the TV.", said);
        var saved = Store.Read()!;
        Assert.Equal(("192.168.1.50", "02:00:5e:10:00:02", FakeLg.IssuedKey), (saved.Address, saved.Mac, saved.ClientKey));
        Assert.Contains(_w.LogLines(), l => l.Contains("pairing: before: not paired"));
        Assert.Contains(_w.LogLines(), l => l.Contains("pairing: after: paired with 192.168.1.50"));
        Assert.DoesNotContain(_w.LogLines(), l => l.Contains(FakeLg.IssuedKey)); // the key is a secret
    }

    [Theory]
    [InlineData("decline", "refused")]
    [InlineData("ignore", "nobody chose Accept")]
    public async Task Pairing_that_the_tv_refuses_or_nobody_accepts_saves_nothing(string answer, string why)
    {
        _tv.PromptAnswer = answer;
        var r = await Pairer().PairAsync("192.168.1.50");
        Assert.False(r.Ok);
        Assert.Contains(why, r.Message);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task Pairing_with_a_tv_that_does_not_answer_says_so_and_saves_nothing()
    {
        _tv.FailConnects = 1;
        var r = await Pairer().PairAsync("192.168.1.50");
        Assert.False(r.Ok);
        Assert.Contains("did not answer", r.Message);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task Pairing_the_same_tv_again_keeps_its_mac_when_the_tv_does_not_say()
    {
        Paired("02:00:5e:10:00:09");
        _tv.ConnectionInfo = """{"returnValue":true}""";
        var r = await Pairer().PairAsync("192.168.1.50");
        Assert.True(r.Ok);
        Assert.Equal("02:00:5e:10:00:09", Store.Read()!.Mac);
        Assert.Equal(FakeLg.IssuedKey, Store.Read()!.ClientKey);
    }

    [Fact]
    public void The_mac_is_the_one_for_the_address_paired_with()
    {
        using var doc = JsonDocument.Parse("""{"wiredInfo":{"status":"connected","ipAddress":"192.168.1.60","macAddress":"aa"},"wifiInfo":{"status":"connected","ipAddress":"192.168.1.50","macAddress":"bb"}}""");
        Assert.Equal("bb", WebOsProtocol.MacFrom(doc.RootElement, "192.168.1.50"));
        Assert.Equal("aa", WebOsProtocol.MacFrom(doc.RootElement, "10.0.0.9"));
    }

    [Fact]
    public void Registering_without_a_key_leaves_the_key_out()
    {
        Assert.DoesNotContain("client-key", WebOsProtocol.Register(null));
        Assert.Contains("client-key", WebOsProtocol.Register(Key));
    }

    /// <summary>A fake LG TV: answers SSAP requests the way webOS does.</summary>
    private sealed class FakeLg : IWebOsNetwork
    {
        private int _attempts;
        public int FailConnects { get; set; }
        public bool AcceptKey { get; set; } = true;

        /// <summary>What the person does at the TV's Accept prompt when Maru registers without a key.</summary>
        public string PromptAnswer { get; set; } = "accept";
        public const string IssuedKey = "fedcba9876543210fedcba9876543210";
        public bool RegisteredWithoutKey { get; private set; }

        /// <summary>What getinfo answers (the TV's network facts).</summary>
        public string ConnectionInfo { get; set; } =
            """{"returnValue":true,"wiredInfo":{"status":"disconnected"},"wifiInfo":{"status":"connected","ipAddress":"192.168.1.50","macAddress":"02:00:5e:10:00:02"}}""";
        public string Power { get; set; } = "Active";

        /// <summary>What getForegroundAppInfo answers, in turn; once empty, the last switched-to input's app.</summary>
        public ConcurrentQueue<string> Foreground { get; } = new();
        private string _showing = "com.webos.app.home";

        public int ConnectAttempts => _attempts;
        public List<byte[]> WakePackets { get; } = [];
        public string? RegisteredWith { get; private set; }
        public ConcurrentQueue<(string Uri, JsonElement Payload)> RequestLog { get; } = new();
        public List<(string Uri, JsonElement Payload)> Requests => RequestLog.ToList();

        public Task<IWebOsSocket> ConnectAsync(string address, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _attempts) <= FailConnects) throw new System.Net.Sockets.SocketException(10060);
            return Task.FromResult<IWebOsSocket>(new Socket(this));
        }

        public string WakeOnLan(byte[] packet, string address)
        {
            lock (WakePackets) WakePackets.Add(packet);
            return "Wake-on-LAN (fake)";
        }

        /// <summary>The first such request ("register" or an address) gets no answer, a closed connection or an error.</summary>
        public (string What, string How)? FailOnce { get; set; }

        /// <summary>Nothing is answered any more, on any connection.</summary>
        public volatile bool Dead;

        private string[] Answer(string text)
        {
            if (Dead) return [];
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            string id = root.GetProperty("id").GetString()!;
            string asked = root.TryGetProperty("uri", out var u) ? u.GetString()! : root.GetProperty("type").GetString()!;
            if (FailOnce is { } fail && fail.What == asked)
            {
                FailOnce = null;
                return fail.How switch
                {
                    "silent" => [],
                    "closed" => [Socket.Closed],
                    _ => ["{\"type\":\"error\",\"id\":\"" + id + "\",\"error\":\"500 not now\",\"payload\":{}}"],
                };
            }
            if (root.GetProperty("type").GetString() == "register")
            {
                const string prompt = """{"type":"response","id":"register_0","payload":{"pairingType":"PROMPT"}}""";
                if (!root.GetProperty("payload").TryGetProperty("client-key", out var given))
                {
                    RegisteredWithoutKey = true;
                    return PromptAnswer switch
                    {
                        "accept" => [prompt, "{\"type\":\"registered\",\"id\":\"register_0\",\"payload\":{\"client-key\":\"" + IssuedKey + "\"}}"],
                        "decline" => [prompt, """{"type":"error","id":"register_0","error":"403 User denied access","payload":{}}"""],
                        _ => [prompt],
                    };
                }
                if (!AcceptKey) return [prompt];
                RegisteredWith = given.GetString();
                return ["{\"type\":\"registered\",\"id\":\"register_0\",\"payload\":{\"client-key\":\"" + RegisteredWith + "\"}}"];
            }
            string uri = root.GetProperty("uri").GetString()!;
            if (uri != WebOsProtocol.PowerState && uri != WebOsProtocol.ForegroundApp)
                RequestLog.Enqueue((uri, root.TryGetProperty("payload", out var sent) ? sent.Clone() : default));
            string payload = uri switch
            {
                WebOsProtocol.PowerState => $$"""{"returnValue":true,"state":"{{Power}}"}""",
                WebOsProtocol.ForegroundApp => $$"""{"returnValue":true,"appId":"{{(Foreground.TryDequeue(out var a) ? a : _showing)}}"}""",
                WebOsProtocol.SwitchInput => Switched(root.GetProperty("payload").GetProperty("inputId").GetString()!),
                WebOsProtocol.ConnectionInfo => ConnectionInfo,
                _ => """{"returnValue":true}""",
            };
            return ["{\"type\":\"response\",\"id\":\"" + id + "\",\"payload\":" + payload + "}"];
        }

        private string Switched(string input)
        {
            _showing = WebOsProtocol.InputApp(input);
            return """{"returnValue":true}""";
        }

        private sealed class Socket(FakeLg tv) : IWebOsSocket
        {
            private readonly ConcurrentQueue<string> _replies = new();
            private readonly SemaphoreSlim _ready = new(0);
            public const string Closed = "(closed)";
            private bool _gone;

            public Task SendAsync(string text, CancellationToken ct)
            {
                if (_gone) throw new System.Net.WebSockets.WebSocketException("the connection is gone");
                if (tv.Dead) return Task.CompletedTask;
                // An unrelated message first, as a real TV may send: the driver must skip it.
                _replies.Enqueue("""{"type":"response","id":"other","payload":{}}""");
                var answers = tv.Answer(text);
                foreach (var a in answers) _replies.Enqueue(a);
                _ready.Release(1 + answers.Length);
                return Task.CompletedTask;
            }

            public async Task<string> ReceiveAsync(CancellationToken ct)
            {
                // As ClientWebSocket: a receive given up on ends the connection.
                try { await _ready.WaitAsync(ct); }
                catch (OperationCanceledException) { _gone = true; throw; }
                string r = _replies.TryDequeue(out var next) ? next : throw new InvalidOperationException();
                if (r != Closed) return r;
                _gone = true;
                throw new System.Net.WebSockets.WebSocketException("the TV closed the connection");
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
