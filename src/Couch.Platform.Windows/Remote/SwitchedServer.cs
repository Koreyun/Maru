using System.Net;
using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Serilog;

namespace Couch.Platform.Windows.Remote;

/// <summary>
/// A RemoteHttpServer that follows its settings while the agent runs: on, off, another port. The
/// new port is listening before the old one ends, and one that cannot be listened on (Windows has
/// not allowed it, or another program has it) leaves the old one answering.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SwitchedServer(Func<int, RemoteHttpServer> make, ILogger log, string tag, string setting, string allow) : IDisposable
{
    private readonly object _gate = new();
    private RemoteHttpServer? _server;
    private int _port;
    private bool _disposed;

    /// <summary>The port answering now, or null.</summary>
    public int? Port { get { lock (_gate) return _server is null ? null : _port; } }

    /// <summary>What the settings say now. True when it started listening, on a first or another port.</summary>
    public bool Apply(bool on, int port)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (!on)
            {
                _server?.Dispose();
                _server = null;
                log.Line($"{tag}: off (setting {setting}); nothing listens for it");
                return false;
            }
            if (_server is not null && port == _port) return false;
            string still = _server is null ? "not listening" : $"still on port {_port}";
            if (!RemoteNetwork.ValidPort(port)) { log.Warn($"{tag}: port {port} is not allowed; {still}"); return false; }
            var server = make(port);
            try { server.Start(); }
            catch (HttpListenerException ex)
            {
                server.Dispose();
                log.Warn(ex.ErrorCode == 5
                    ? $"{tag}: Windows has not allowed port {port} yet: run '{allow}' once (one administrator prompt), then switch the setting off and on; {still}"
                    : $"{tag}: could not listen on {server.Prefix}: {ex.Message}; {still}");
                return false;
            }
            _server?.Dispose();
            _server = server;
            _port = port;
            log.Line($"{tag}: on (setting {setting}), {server.Prefix}");
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _server?.Dispose();
            _server = null;
        }
    }
}
