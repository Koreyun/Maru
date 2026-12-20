using Couch.Core.Logging;
using Serilog;

namespace Couch.Tv.WebOs;

/// <summary>What pairing with an LG TV came to: the saved pairing, or why there is none.</summary>
public sealed record WebOsPairResult(WebOsPairing? Pairing, string Message)
{
    public bool Ok => Pairing is not null;
}

/// <summary>
/// Pairs Maru with an LG webOS TV: connect to the address, register without a key so the TV
/// shows its Accept prompt, keep the key it hands back, then ask the TV for its MAC (for
/// Wake-on-LAN) and save all three to lg-tv.json. The TV must be on. Only the TV's prompt
/// changes anything on the TV; the key is a secret and is never logged.
/// </summary>
public sealed class WebOsPairer(IWebOsNetwork net, WebOsPairingStore store, ILogger log)
{
    /// <summary>How long the TV gets to answer the connection.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the person gets to choose Accept on the TV.</summary>
    public TimeSpan AcceptWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Each request after pairing (the MAC).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <param name="address">The TV's IP address (a port after a colon is ignored).</param>
    /// <param name="say">Progress for the person, as it happens ("Choose Accept on the TV").</param>
    public async Task<WebOsPairResult> PairAsync(string address, Action<string>? say = null)
    {
        address = address.Trim().Split(':')[0]; // setup's address carries the Android TV port
        if (address.Length == 0) return Done(null, "Enter the TV's address first.");
        var before = store.Read();
        log.Line($"tv: lg: pairing: before: {(before is null ? "not paired" : $"paired with {before.Address}")}; connecting to {address}");

        IWebOsSocket socket;
        using (var cts = new CancellationTokenSource(ConnectTimeout))
        {
            try { socket = await net.ConnectAsync(address, cts.Token).ConfigureAwait(false); }
            catch (Exception ex)
            {
                string why = ex is OperationCanceledException ? $"no answer in {ConnectTimeout.TotalSeconds:0} s" : ex.Message;
                log.Line($"tv: lg: pairing: after: could not connect to {address} ({why}); nothing changed");
                return Done(null, $"The TV at {address} did not answer. Check that it is on and on the same network, and that the address is right.");
            }
        }

        await using var session = new WebOsSession(socket, RequestTimeout);
        say?.Invoke("Choose Accept on the TV.");
        var (key, problem) = await session.PairAsync(AcceptWait, () => log.Line("tv: lg: pairing: the TV is showing its Accept prompt")).ConfigureAwait(false);
        if (key is null)
        {
            log.Line($"tv: lg: pairing: after: not paired: {problem}; nothing changed");
            return Done(null, "Not paired: " + problem + ".");
        }

        string mac = "";
        try { mac = WebOsProtocol.MacFrom(await session.RequestAsync(WebOsProtocol.ConnectionInfo).ConfigureAwait(false), address) ?? ""; }
        // Also when the TV hangs up right after Accept: the key it gave is good.
        catch (Exception ex) when (ex is WebOsException or System.Net.WebSockets.WebSocketException or IOException) { log.Line($"tv: lg: pairing: the TV did not give its MAC ({ex.Message})"); }
        // The same TV paired again keeps the MAC it had when this TV does not say.
        if (mac.Length == 0 && before is not null && before.Address == address) mac = before.Mac;

        var pairing = new WebOsPairing(address, mac, key);
        try { store.Save(pairing); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Line($"tv: lg: pairing: after: the TV accepted, but {store.File} could not be written ({ex.Message})");
            return Done(null, "The TV accepted, but the pairing could not be saved: " + ex.Message);
        }
        string wake = WebOsProtocol.MagicPacket(mac) is null
            ? "no MAC, so it cannot wake the TV from standby"
            : $"Wake-on-LAN to {mac}";
        log.Line($"tv: lg: pairing: after: paired with {address} ({wake}); saved to {store.File}");
        return Done(pairing, mac.Length > 0 ? $"Paired. {Couch.Core.Brand.AppName} can now wake the TV and switch it to this PC." : "Paired. The TV did not say its MAC, so turn it on yourself if it does not wake.");
    }

    private static WebOsPairResult Done(WebOsPairing? p, string message) => new(p, message);
}
