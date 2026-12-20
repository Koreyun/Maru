using Couch.Core.Audio.Surround;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Tv.WebOs;

/// <summary>
/// Listens to an LG TV's volume while surround plays: connects with the saved key, subscribes to
/// ssap://audio/getVolume, and reconnects every few seconds if the
/// connection drops. Read only: it never changes anything on the TV.
/// </summary>
public sealed class WebOsVolumeWatch : ITvVolumeWatch
{
    private readonly WebOsPairing _pairing;
    private readonly IWebOsNetwork _net;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _run;

    public event Action<TvVolume>? Changed;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan RetryGap { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>With nothing heard for this long the TV is asked once, so a connection that died without a word is noticed.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Null when no LG TV is set up (no saved pairing).</summary>
    public static WebOsVolumeWatch? Open(WebOsPairingStore pairing, IWebOsNetwork net, ILogger log) =>
        pairing.Read() is { } p ? new WebOsVolumeWatch(p, net, log) : null;

    public WebOsVolumeWatch(WebOsPairing pairing, IWebOsNetwork net, ILogger log)
    {
        _pairing = pairing;
        _net = net;
        _log = log;
        _run = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(Timeout);
                var socket = await _net.ConnectAsync(_pairing.Address, connect.Token).ConfigureAwait(false);
                await using (socket.ConfigureAwait(false))
                {
                    var session = new WebOsSession(socket, Timeout);
                    if (!await session.RegisterAsync(_pairing.ClientKey).ConfigureAwait(false))
                    {
                        // Asked again every few seconds, the TV could put its Accept prompt over the film each time.
                        _log.Warn("tv: lg: volume: the TV did not accept the saved key; the volume is not followed until the TV is paired again");
                        return;
                    }
                    await socket.SendAsync(WebOsProtocol.Subscribe("volume", WebOsProtocol.GetVolume), ct).ConfigureAwait(false);
                    _log.Line($"tv: lg: listening to the volume at {_pairing.Address}");
                    // A router restart or a TV without power closes nothing: the wait for the next
                    // message would last for ever, and the speakers keep the old volume.
                    bool asked = false;
                    var next = socket.ReceiveAsync(ct);
                    while (!ct.IsCancellationRequested)
                    {
                        using (var rest = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            bool heard = await Task.WhenAny(next, Task.Delay(asked ? Timeout : Quiet, rest.Token)).ConfigureAwait(false) == next;
                            rest.Cancel();
                            if (!heard)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (asked)
                                {
                                    _ = next.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // it ends with the connection
                                    throw new WebOsException("the TV does not answer any more");
                                }
                                asked = true;
                                await socket.SendAsync(WebOsProtocol.Request("volume_check", WebOsProtocol.GetVolume, null), ct).ConfigureAwait(false);
                                continue;
                            }
                        }
                        var m = WebOsProtocol.Parse(await next.ConfigureAwait(false));
                        asked = false;
                        next = socket.ReceiveAsync(ct);
                        if (m is null || m.Id != "volume") continue;
                        if (m.Type == "error") throw new WebOsException("volume: " + (m.Error ?? "error"));
                        if (WebOsProtocol.Volume(m.Payload) is { } v) Changed?.Invoke(v);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { _log.Line($"tv: lg: volume: {ex.Message}; again in {RetryGap.TotalSeconds:0} s"); }
            try { await Task.Delay(RetryGap, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        try { _run.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _stop.Dispose();
        _log.Line("tv: lg: stopped listening to the volume");
    }
}
