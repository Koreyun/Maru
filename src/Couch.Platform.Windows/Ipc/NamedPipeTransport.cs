using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Couch.Core.Ipc;

namespace Couch.Platform.Windows.Ipc;

/// <summary>
/// The agent/shell pipe on Windows: \.\pipe\Maru.Agent.&lt;user SID&gt;, one per signed-in
/// user, readable and writable only by that user.
/// </summary>
public static class CouchPipe
{
    public const string Prefix = Couch.Core.Brand.PipePrefix;

    /// <summary>The pipe name for the signed-in user (the SID, so two users never share one).</summary>
    public static string NameForCurrentUser()
    {
        using var me = WindowsIdentity.GetCurrent();
        return Couch.Core.TestInstance.Isolate(Prefix + (me.User?.Value ?? Environment.UserName));
    }

    /// <summary>Only the current user may connect, and the user owns the pipe.</summary>
    public static PipeSecurity CurrentUserOnly()
    {
        using var me = WindowsIdentity.GetCurrent();
        var sid = me.User ?? throw new InvalidOperationException("the current user has no SID");
        var security = new PipeSecurity();
        security.SetOwner(sid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>True for a pipe this user made (<see cref="CurrentUserOnly"/> names the user as the owner).</summary>
    public static bool IsOwnedByCurrentUser(PipeSecurity security)
    {
        using var me = WindowsIdentity.GetCurrent();
        return me.User is { } sid && sid.Equals(security.GetOwner(typeof(SecurityIdentifier)));
    }
}

/// <summary>
/// The agent's listener. The first pipe instance is created with FirstPipeInstance, so if
/// another process already owns the name (a second agent, or anything squatting on it), the
/// constructor throws instead of sharing it.
/// </summary>
public sealed class NamedPipeListener : IIpcListener
{
    private const int MaxInstances = 4;

    private readonly string _name;
    private readonly PipeSecurity _security = CouchPipe.CurrentUserOnly();
    private NamedPipeServerStream? _waiting;
    private bool _first = true;
    private bool _disposed;

    public NamedPipeListener(string name)
    {
        _name = name;
        // Claim the name now so a clash is reported at start, not at the first connect.
        _waiting = Create();
    }

    public string Address => @"\\.\pipe\" + _name;

    private NamedPipeServerStream Create()
    {
        var options = PipeOptions.Asynchronous | (_first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        _first = false;
        return NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
            options, inBufferSize: 0, outBufferSize: 0, _security);
    }

    public async Task<Stream> AcceptAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var server = _waiting ?? Create();
        _waiting = null;
        try
        {
            await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            return server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_waiting is not null) await _waiting.DisposeAsync().ConfigureAwait(false);
        _waiting = null;
    }
}

/// <summary>
/// The shell's connector: only a pipe this user owns is used, so nothing else can pose as the agent.
/// Not .NET's PipeOptions.CurrentUserOnly: with administrator rights (UAC off, the built-in
/// Administrator) it expects the Administrators group as the owner and refuses the agent's pipe.
/// </summary>
public sealed class NamedPipeConnector(string name) : IIpcConnector
{
    public string Address => @"\\.\pipe\" + name;

    public async Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync((int)timeout.TotalMilliseconds, ct).ConfigureAwait(false);
            if (!CouchPipe.IsOwnedByCurrentUser(client.GetAccessControl()))
                throw new UnauthorizedAccessException($"the pipe {Address} belongs to someone else");
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
