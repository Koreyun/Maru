using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Ipc;

/// <summary>
/// One question to the running agent, without becoming its shell: Hello with Query set, then
/// the agent's Welcome and Status, then the link is closed. The update command asks this
/// before it installs (is a couch session on, and how was the tray started?).
/// </summary>
public static class IpcQuery
{
    /// <summary>The agent's Status, or null when no agent answers (none running, or it refused).</summary>
    public static async Task<Status?> StatusAsync(IIpcConnector connector, string app, ILogger log, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(2);
        try
        {
            var stream = await connector.ConnectAsync(wait, ct).ConfigureAwait(false);
            await using var channel = new IpcChannel(stream);
            await channel.SendAsync(new Hello(IpcProtocol.Version, app, Environment.ProcessId, Query: true), ct).ConfigureAwait(false);
            var deadline = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < deadline)
            {
                var left = deadline - DateTime.UtcNow;
                var message = await channel.ReceiveAsync(left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1), ct).ConfigureAwait(false);
                switch (message)
                {
                    case null: log.Line("ipc query: the agent closed the link before it said how it is"); return null;
                    case Reject r: log.Line("ipc query: the agent refused: " + r.Reason); return null;
                    case Status s:
                        log.Line($"ipc query: agent at {connector.Address}: couch {s.InCouch}, live {s.Live}, started with [{string.Join(' ', s.Args ?? [])}]");
                        return s;
                }
            }
            log.Line("ipc query: the agent did not say how it is in time");
            return null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException or IpcProtocolException or OperationCanceledException)
        {
            log.Line($"ipc query: no agent at {connector.Address} ({ex.Message})");
            return null;
        }
    }
}
