using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Tv.WebOs;

/// <summary>The TV's address, MAC (for Wake-on-LAN) and pairing key. The key is a secret: never logged.</summary>
public sealed record WebOsPairing(string Address, string Mac, string ClientKey);

/// <summary>
/// %LOCALAPPDATA%\Maru\lg-tv.json: {"ip": ..., "mac": ..., "clientKey": ...}. Written by pairing
/// (setup's TV step, or "maru-agent tv pair --address &lt;ip&gt; --live"), or copied from a folder
/// with tv.json and client-key.json by "maru-agent tv setup --from &lt;folder&gt;".
/// </summary>
public sealed class WebOsPairingStore(IFileSystem files, string file)
{
    public string File => file;

    public WebOsPairing? Read()
    {
        try
        {
            if (!files.FileExists(file)) return null;
            using var doc = JsonDocument.Parse(files.ReadAllText(file));
            var root = doc.RootElement;
            string ip = WebOsProtocol.Text(root, "ip") ?? "";
            string key = WebOsProtocol.Text(root, "clientKey") ?? "";
            if (ip.Length == 0 || key.Length == 0) return null;
            return new WebOsPairing(ip, WebOsProtocol.Text(root, "mac") ?? "", key);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(WebOsPairing p)
    {
        files.CreateDirectory(Path.GetDirectoryName(file)!);
        files.WriteAllText(file, new JsonObject { ["ip"] = p.Address, ["mac"] = p.Mac, ["clientKey"] = p.ClientKey }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Reads a folder's tv.json ({"ip", "mac"}) and client-key.json ({"&lt;ip&gt;": "&lt;key&gt;"}).
    /// Returns null and says why when something is missing. Reads files only; nothing goes to the TV.
    /// </summary>
    public static WebOsPairing? FromToolFolder(IFileSystem files, string folder, out string problem)
    {
        string tv = Path.Combine(folder, "tv.json"), keys = Path.Combine(folder, "client-key.json");
        problem = "";
        try
        {
            if (!files.FileExists(tv)) { problem = $"{tv} not found"; return null; }
            if (!files.FileExists(keys)) { problem = $"{keys} not found"; return null; }
            using var t = JsonDocument.Parse(files.ReadAllText(tv));
            string ip = WebOsProtocol.Text(t.RootElement, "ip") ?? "";
            string mac = WebOsProtocol.Text(t.RootElement, "mac") ?? "";
            if (ip.Length == 0) { problem = $"{tv} has no \"ip\""; return null; }
            using var k = JsonDocument.Parse(files.ReadAllText(keys));
            string key = WebOsProtocol.Text(k.RootElement, ip) ?? "";
            if (key.Length == 0) { problem = $"{keys} has no key for {ip}"; return null; }
            return new WebOsPairing(ip, mac, key);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return null;
        }
    }
}

/// <summary>
/// The LG webOS driver (TvBrand = lg). Wake: a Wake-on-LAN packet (the WebSocket is off in
/// standby), then connect, register with the saved key and ssap://tv/switchInput. All work runs
/// in the background, one job at a time, with short timeouts: a TV that is off or away never
/// holds up couch mode. Does nothing until lg-tv.json exists.
/// </summary>
public sealed class WebOsTv(CouchSettings settings, IWebOsNetwork net, WebOsPairingStore pairing, ILogger log) : ITvDriver
{
    private readonly object _gate = new();
    private Task _queue = Task.CompletedTask;

    public string Name => TvDrivers.WebOs;

    /// <summary>One connection attempt; a TV that is on answers in well under a second.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Register and each request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Between connection attempts while the TV wakes.</summary>
    public TimeSpan RetryGap { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>After switching, before reading what the TV shows.</summary>
    public TimeSpan VerifyDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Waits (tests use no delay).</summary>
    public Func<TimeSpan, Task> Delay { get; init; } = Task.Delay;

    /// <summary>The job running or queued last; done when the driver is idle. For setup and tests.</summary>
    public Task Pending { get { lock (_gate) return _queue; } }

    /// <summary>The jobs run on the thread pool and die with the process, so an exit waits for them (bounded).</summary>
    public bool WaitIdle(TimeSpan limit)
    {
        var pending = Pending;
        if (pending.IsCompleted) return true;
        log.Line($"tv: lg: a TV command is still on its way; waiting up to {limit.TotalSeconds:0} s before exiting");
        bool done = pending.Wait(limit);
        log.Line(done ? "tv: lg: done; exiting" : "tv: lg: not done in time; exiting anyway (the TV may not have got it)");
        return done;
    }

    public void WakeAndShowPc() => Queue($"wake + {settings.TvWebOsInputId}", WakeAndShowPcAsync);
    public void GoHome() => Queue("home screen", GoHomeAsync);
    public void Sleep() => Queue("sleep", SleepAsync);

    public TvProbe Probe()
    {
        if (!settings.TvControl) return new(false, "TvControl is off");
        var p = pairing.Read();
        if (p is null) return new(false, $"not paired yet ({pairing.File} missing; pair in setup's TV step, or maru-agent tv pair --address <ip> --live)");
        string wake = WebOsProtocol.MagicPacket(p.Mac) is null ? "no usable MAC, so it cannot wake the TV from standby" : $"Wake-on-LAN to {p.Mac}";
        return new(true, $"LG webOS TV at {p.Address}, input {settings.TvWebOsInputId}, {wake}");
    }

    private void Queue(string what, Func<WebOsPairing, Task> work)
    {
        if (!settings.TvControl) return;
        var p = pairing.Read();
        if (p is null)
        {
            log.Line($"tv: lg: not paired yet ({pairing.File} missing; pair in setup's TV step); skipping {what}");
            return;
        }
        lock (_gate)
        {
            _queue = _queue.ContinueWith(async _ =>
            {
                try { await work(p).ConfigureAwait(false); }
                catch (Exception ex) { log.Line($"tv: lg: {what} failed: {ex.Message}"); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task WakeAndShowPcAsync(WebOsPairing p)
    {
        var sw = Stopwatch.StartNew();
        string input = settings.TvWebOsInputId;
        log.Line($"tv: lg: before: waking the TV at {p.Address} and switching it to {input}");

        // A TV that is on ignores the packet, so it always goes first: no wait to find out.
        var packet = WebOsProtocol.MagicPacket(p.Mac);
        if (packet is null) log.Line($"tv: lg: no usable MAC in {pairing.File} ('{p.Mac}'); a TV in standby will not wake");
        else log.Line("tv: lg: " + net.WakeOnLan(packet, p.Address));

        int attempts = packet is null ? 1 : Math.Max(1, (int)Math.Ceiling(settings.TvWebOsWakeSeconds / (ConnectTimeout + RetryGap).TotalSeconds));
        var (session, tries) = await ConnectAsync(p, attempts).ConfigureAwait(false);
        if (session is null)
        {
            log.Line($"tv: lg: after: no answer from {p.Address} in {sw.Elapsed.TotalSeconds:0.0} s ({tries} tries); the input was not switched");
            return;
        }
        bool woke = tries > 1;
        try
        {
            await ShowPcAsync(session, p, packet is not null, attempts, woke, sw).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (settings.TvResendInputFromStandby && ex is WebOsException or System.Net.WebSockets.WebSocketException or IOException)
        {
            // Still starting, the TV takes a connection and then says nothing, or drops it. A
            // connection given up on is dead (ClientWebSocket), so it is asked again on a new one.
            log.Line($"tv: lg: {ex.Message}; asking again on a new connection (TvResendInputFromStandby)");
        }
        await Delay(RetryGap).ConfigureAwait(false);
        (session, _) = await ConnectAsync(p, attempts).ConfigureAwait(false);
        if (session is null)
        {
            log.Line($"tv: lg: after: no answer from {p.Address} any more; the input was not switched");
            return;
        }
        await ShowPcAsync(session, p, packet is not null, attempts, woke: true, sw).ConfigureAwait(false);
    }

    /// <summary>On one connection, which it closes: the TV on and showing the PC. Throws when the TV stops answering.</summary>
    private async Task ShowPcAsync(WebOsSession session, WebOsPairing p, bool canWake, int attempts, bool woke, Stopwatch sw)
    {
        string input = settings.TvWebOsInputId;
        string inputApp = WebOsProtocol.InputApp(input);
        await using (session)
        {
            if (!await session.RegisterAsync(p.ClientKey).ConfigureAwait(false)) { RefusedKey(); return; }

            string? power = await TryText(session, WebOsProtocol.PowerState, "state").ConfigureAwait(false);
            // Answering but not on yet (standby with the network kept up): give the packet time.
            for (int i = 0; canWake && power is not null && power != "Active" && power != "Screen Off" && i < attempts; i++)
            {
                woke = true;
                await Delay(RetryGap).ConfigureAwait(false);
                power = await TryText(session, WebOsProtocol.PowerState, "state").ConfigureAwait(false);
            }
            string? before = await TryText(session, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            log.Line($"tv: lg: state before: power {power ?? "unknown"}, showing {before ?? "unknown"}{(woke ? " (it was waking)" : "")}");

            if (power == "Screen Off")
            {
                try
                {
                    var screen = await session.RequestAsync(WebOsProtocol.TurnOnScreen).ConfigureAwait(false);
                    log.Line($"tv: lg: the screen was off; turnOnScreen: {Answer(screen)}");
                }
                catch (WebOsException ex) { log.Line($"tv: lg: the screen was off; {ex.Message}"); } // the switch itself often wakes it
            }
            if (string.Equals(before, inputApp, StringComparison.OrdinalIgnoreCase))
            {
                log.Line($"tv: lg: after: already showing {input}; not switched again ({sw.ElapsedMilliseconds} ms)");
                return;
            }

            // A status read with no answer ended the connection: the switch goes on a new one.
            await using var fresh = session.Broken ? await ReopenAsync(p, "the switch to the PC").ConfigureAwait(false) : null;
            var on = fresh ?? session;
            if (on.Broken) throw new WebOsException("the TV stopped answering before the switch");
            var r = await on.RequestAsync(WebOsProtocol.SwitchInput, WebOsProtocol.InputPayload(input)).ConfigureAwait(false);
            log.Line($"tv: lg: switchInput {input}: {Answer(r)}");
            await Delay(VerifyDelay).ConfigureAwait(false);
            string? after = await TryText(on, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            // Mid-switch webOS answers with an empty appId: look once more.
            if (after is { Length: 0 })
            {
                await Delay(VerifyDelay).ConfigureAwait(false);
                after = await TryText(on, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            }

            // The TvResendInputFromStandby workaround: a TV just out of standby may drop the first request.
            if (!string.Equals(after, inputApp, StringComparison.OrdinalIgnoreCase) && woke && settings.TvResendInputFromStandby)
            {
                log.Line($"tv: lg: showing {after ?? "unknown"}, not {inputApp}, after waking; asking again (TvResendInputFromStandby)");
                r = await on.RequestAsync(WebOsProtocol.SwitchInput, WebOsProtocol.InputPayload(input)).ConfigureAwait(false);
                log.Line($"tv: lg: switchInput {input} again: {Answer(r)}");
                await Delay(VerifyDelay).ConfigureAwait(false);
                after = await TryText(on, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            }
            log.Line($"tv: lg: after: showing {after ?? "unknown"} ({sw.ElapsedMilliseconds} ms)");
        }
    }

    private async Task GoHomeAsync(WebOsPairing p)
    {
        string home = settings.TvWebOsHomeAppId;
        log.Line($"tv: lg: before: sending the TV at {p.Address} to its home screen ({home})");
        var (session, _) = await ConnectAsync(p, 1).ConfigureAwait(false);
        if (session is null) { log.Line($"tv: lg: after: no answer from {p.Address}; left as it is"); return; }
        await using (session)
        {
            if (!await session.RegisterAsync(p.ClientKey).ConfigureAwait(false)) { RefusedKey(); return; }
            string? before = await TryText(session, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            await using var fresh = session.Broken ? await ReopenAsync(p, "the home screen").ConfigureAwait(false) : null;
            var on = fresh ?? session;
            if (on.Broken) return;
            var r = await on.RequestAsync(WebOsProtocol.Launch, new JsonObject { ["id"] = home }).ConfigureAwait(false);
            string? after = await TryText(on, WebOsProtocol.ForegroundApp, "appId").ConfigureAwait(false);
            log.Line($"tv: lg: after: launch {home}: {Answer(r)}; showing {before ?? "unknown"} before, {after ?? "unknown"} now");
        }
    }

    private async Task SleepAsync(WebOsPairing p)
    {
        log.Line($"tv: lg: before: putting the TV at {p.Address} to sleep");
        var (session, _) = await ConnectAsync(p, 1).ConfigureAwait(false);
        if (session is null) { log.Line($"tv: lg: after: no answer from {p.Address}; it is probably off already"); return; }
        await using (session)
        {
            if (!await session.RegisterAsync(p.ClientKey).ConfigureAwait(false)) { RefusedKey(); return; }
            string? power = await TryText(session, WebOsProtocol.PowerState, "state").ConfigureAwait(false);
            if (power is not null && power != "Active" && power != "Screen Off")
            {
                log.Line($"tv: lg: after: power is {power}; not sent (turnOff could wake it)");
                return;
            }
            await using var fresh = session.Broken ? await ReopenAsync(p, "sleep").ConfigureAwait(false) : null;
            var on = fresh ?? session;
            if (on.Broken) return;
            var r = await on.RequestAsync(WebOsProtocol.TurnOff).ConfigureAwait(false);
            log.Line($"tv: lg: after: turnOff (power was {power ?? "unknown"}): {Answer(r)}");
        }
    }

    /// <summary>A new registered session after a status read timed out and ended the first; null (logged) when there is none.</summary>
    private async Task<WebOsSession?> ReopenAsync(WebOsPairing p, string forWhat)
    {
        log.Line($"tv: lg: a status read got no answer and ended the connection; connecting again for {forWhat}");
        var (session, _) = await ConnectAsync(p, 1).ConfigureAwait(false);
        if (session is null) return null;
        if (await session.RegisterAsync(p.ClientKey).ConfigureAwait(false)) return session;
        await session.DisposeAsync().ConfigureAwait(false);
        RefusedKey();
        return null;
    }

    private async Task<(WebOsSession? Session, int Tries)> ConnectAsync(WebOsPairing p, int attempts)
    {
        string last = "";
        for (int i = 1; i <= attempts; i++)
        {
            using var cts = new CancellationTokenSource(ConnectTimeout);
            try
            {
                var socket = await net.ConnectAsync(p.Address, cts.Token).ConfigureAwait(false);
                if (i > 1) log.Line($"tv: lg: answered on try {i}");
                return (new WebOsSession(socket, RequestTimeout), i);
            }
            catch (Exception ex) { last = ex is OperationCanceledException ? "timed out" : ex.Message; }
            if (i < attempts) await Delay(RetryGap).ConfigureAwait(false);
        }
        log.Line($"tv: lg: could not connect to {p.Address}: {last}");
        return (null, attempts);
    }

    private static async Task<string?> TryText(WebOsSession s, string uri, string field)
    {
        if (s.Broken) return null; // only for the log: nothing more goes on an ended connection
        try { return WebOsProtocol.Text(await s.RequestAsync(uri).ConfigureAwait(false), field); }
        catch (Exception ex) when (ex is WebOsException or System.Net.WebSockets.WebSocketException or IOException) { return null; }
    }

    private static string Answer(JsonElement payload) => WebOsProtocol.ReturnValue(payload) switch
    {
        true => "ok",
        false => "refused (" + (WebOsProtocol.Text(payload, "errorText") ?? "no reason given") + ")",
        null => "answered",
    };

    private void RefusedKey() =>
        log.Line("tv: lg: the TV did not accept the saved pairing key; pair again in setup's TV step (or maru-agent tv pair --address <ip> --live)");
}

/// <summary>
/// "maru-agent tv setup --from &lt;folder&gt;" for LG: copies the address, MAC and pairing key from
/// a folder into lg-tv.json (nothing goes to the TV). With --live it then wakes the TV and
/// switches it to the PC once, so the person can watch it work.
/// </summary>
public static class WebOsSetup
{
    /// <summary>Says each line as it goes; the driver's own log lines show too when the caller's logger echoes them.</summary>
    public static async Task<int> RunAsync(IFileSystem files, WebOsPairingStore store, string? from, bool live, WebOsTv driver, Action<string> say)
    {
        if (!string.IsNullOrWhiteSpace(from))
        {
            var p = WebOsPairingStore.FromToolFolder(files, from, out string problem);
            if (p is null) { say("Could not read the LG pairing: " + problem); return 1; }
            store.Save(p);
            say($"Saved the LG TV at {p.Address} (MAC {(p.Mac.Length > 0 ? p.Mac : "none")}) and its pairing key to {store.File}. Nothing was sent to the TV.");
        }
        var probe = driver.Probe();
        say("TV: " + probe.Summary);
        if (!probe.Ready) return 1;
        if (!live)
        {
            say("To test it at the TV (it wakes and switches to this PC): add --live.");
            return 0;
        }
        say("Waking the TV and switching it to this PC now - watch the TV.");
        driver.WakeAndShowPc();
        await Task.WhenAny(driver.Pending, Task.Delay(TimeSpan.FromSeconds(60))).ConfigureAwait(false);
        say("Done. The lines above (also in the agent's log) say what the TV answered.");
        return 0;
    }
}
