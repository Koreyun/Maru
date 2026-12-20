using System.Net;
using System.Runtime.Versioning;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Remote;

namespace Couch.Agent;

/// <summary>
/// The phone remote in the agent. The agent runs all day,
/// so it serves the page; presses and text go to the shell over the pipe, exactly where a
/// controller's presses would land. Nothing listens unless setting PhoneRemote is on; a
/// MARU_INSTANCE test copy listens on 127.0.0.1 only, never the home network. Pairing codes are
/// made here when the shell's Pair a phone asks (RemotePairingRequest) and stop when it closes.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class PhoneRemoteHost : IRemoteTarget, IDisposable
{
    private readonly AgentHost _host;
    private readonly ShellLink _link;
    private readonly PairedPhones _phones;
    private readonly RemotePairing _pairing;
    private readonly object _gate = new();
    private RemoteHttpServer? _server;
    private int _port;
    private string? _problem;

    // The shell asks Windows for the port while this already tried it: tried again until the person
    // has answered the prompt, or for this long.
    private static readonly TimeSpan AskedEvery = TimeSpan.FromSeconds(3), AskedFor = TimeSpan.FromMinutes(2);
    private System.Threading.Timer? _again;
    private DateTime _againUntil;
    private (DateTime At, IReadOnlyCollection<IPAddress> List) _addresses = (DateTime.MinValue, []);

    public PhoneRemoteHost(AgentHost host, ShellLink link)
    {
        _host = host;
        _link = link;
        _phones = new PairedPhones(new Couch.Core.IO.PhysicalFileSystem(), Path.Combine(WindowsAppPaths.Create().DataDirectory, PairedPhones.FileName));
        _pairing = new RemotePairing(_phones);
        Apply();
    }

    /// <summary>Only this PC (a test copy), or the home network.</summary>
    private static bool LoopbackOnly => Couch.Core.TestInstance.Active;

    /// <summary>The settings now say on or off (or another port): start, stop or move the server. Logged.</summary>
    public void Apply()
    {
        lock (_gate)
        {
            _againUntil = DateTime.UtcNow + AskedFor;
            Listen();
        }
    }

    /// <summary>Windows had not allowed the port: look again, quietly, while the person may be answering the prompt.</summary>
    private void Again()
    {
        lock (_gate)
        {
            if (_server is null && !_disposed && _host.Settings.PhoneRemote) Listen(quiet: true);
        }
    }

    private bool _disposed;

    private void Listen(bool quiet = false)
    {
        _again?.Dispose();
        _again = null;
        bool on = _host.Settings.PhoneRemote;
        int port = _host.Settings.PhoneRemotePort;
        if (_server is not null && on && port == _port) return;
        if (_server is not null)
        {
            _server.Dispose();
            _server = null;
            _pairing.Cancel();
        }
        _problem = null;
        if (!on)
        {
            _problem = "The phone remote is off. Turn it on in Settings first.";
            _host.Log.Line("remote: off (setting PhoneRemote); nothing listens on the network");
            return;
        }
        if (!RemoteNetwork.ValidPort(port))
        {
            _problem = $"Port {port} cannot be used. Choose another in Settings, Controllers and remote, Phone remote.";
            _host.Log.Warn($"remote: port {port} is not allowed (1024 to 65535); not listening");
            return;
        }
        _port = port;
        string prefix = LoopbackOnly ? RemoteHttpServer.LoopbackPrefix(port) : RemoteHttpServer.LanPrefix(port);
        var api = new RemoteApi(_pairing, _phones, this, port, OwnAddresses, _host.Log,
            () => Couch.Core.Design.DesignTokens.Accents.Find(_host.Settings.AccentColor).Color.Hex);
        var server = new RemoteHttpServer(prefix, api.Handle, _host.Log);
        try
        {
            server.Start();
            _server = server;
            _host.Log.Line(LoopbackOnly
                ? $"remote: on, for this PC only (a test copy, {Couch.Core.TestInstance.Variable}): {prefix}; {_phones.All.Count} phone(s) paired"
                : $"remote: on (setting PhoneRemote), port {port}; page at {WindowsRemoteNetwork.PageUrl(port) ?? "(no network now)"}; {_phones.All.Count} phone(s) paired");
        }
        catch (HttpListenerException ex)
        {
            server.Dispose();
            _problem = ex.ErrorCode == 5
                ? "Windows has not allowed the port yet. Turn Phone remote off and on again and answer Yes."
                : $"Port {port} is in use by another program. Choose another in Settings, Controllers and remote, Phone remote.";
            if (ex.ErrorCode == 5 && DateTime.UtcNow < _againUntil) _again = new System.Threading.Timer(_ => Again(), null, AskedEvery, Timeout.InfiniteTimeSpan);
            if (!quiet) _host.Log.Warn($"remote: could not listen on {prefix} ({(ex.ErrorCode == 5 ? "access denied: the port's reservation is missing; turning the remote on in Settings asks for it" : ex.Message)})");
        }
    }

    /// <summary>The shell's pairing dialog opened (a new code) or closed (the code ends).</summary>
    public void Handle(IpcMessage m)
    {
        switch (m)
        {
            case RemotePairingRequest:
                _link.Tell(NewCode());
                break;
            case RemoteVolumeAvailable v:
                if (_volume != v.OnTv) _host.Log.Line($"remote: the TV's volume {(v.OnTv ? "applies now: the page shows its volume buttons" : "does not apply: the page hides its volume buttons")}");
                _volume = v.OnTv;
                break;
            case RemotePairingEnd:
                _pairing.Cancel();
                _host.Log.Line("remote: the pairing dialog closed; its code no longer works");
                break;
        }
    }

    private RemotePairingCode NewCode()
    {
        lock (_gate)
        {
            if (_server is null && _host.Settings.PhoneRemote) Listen(); // Windows may have allowed the port since
            if (_server is null) return new RemotePairingCode(null, null, null, _problem ?? "The phone remote is not running.");
            string? url = LoopbackOnly ? RemoteHttpServer.LoopbackPrefix(_port) : WindowsRemoteNetwork.PageUrl(_port);
            if (url is null) return new RemotePairingCode(null, null, null, "This PC is not on a home network, so a phone cannot reach it.");
            var code = _pairing.NewCode();
            // The code is shown on the TV; it is not written to the log.
            _host.Log.Line($"remote: pairing dialog open: a new code for {url}, good for {RemotePairing.CodeLifetime.TotalMinutes:0} min");
            return new RemotePairingCode(url, code.Code, code.ExpiresUtc);
        }
    }

    private IReadOnlyCollection<IPAddress> OwnAddresses()
    {
        var now = DateTime.UtcNow;
        if (now - _addresses.At > TimeSpan.FromSeconds(30)) _addresses = (now, WindowsRemoteNetwork.OwnAddresses());
        return _addresses.List;
    }

    // ---- IRemoteTarget: to the shell, as a controller press would go ----

    public bool ShellConnected => _link.IsShellConnected;

    private volatile bool _volume;

    /// <summary>As the shell last said (RemoteVolumeAvailable); off with no shell.</summary>
    public bool VolumeOnTv => _volume && _link.IsShellConnected;

    public RemoteDelivery Press(RemoteButton button)
    {
        if (!_link.IsShellConnected) return RemoteDelivery.NoShell;
        _link.Tell(new RemotePress(RemoteButtons.Name(button)));
        return RemoteDelivery.Sent;
    }

    public RemoteDelivery Type(string text)
    {
        if (!_link.IsShellConnected) return RemoteDelivery.NoShell;
        _link.Tell(new RemoteText(text));
        return RemoteDelivery.Sent;
    }

    public void Paired(PairedPhone phone) => _link.Tell(new RemotePaired(phone.Name));

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _again?.Dispose();
            _server?.Dispose();
            _server = null;
        }
    }
}
