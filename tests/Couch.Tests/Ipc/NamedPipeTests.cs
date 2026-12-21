using System.Runtime.Versioning;
using Couch.Core.Ipc;
using Couch.Platform.Windows.Ipc;
using Serilog;

namespace Couch.Tests.Ipc;

/// <summary>The real named pipe, inside this test process (a test-only name, never the agent's).</summary>
[SupportedOSPlatform("windows10.0.17763")]
public class NamedPipeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly ILogger _log = new LoggerConfiguration().CreateLogger();

    private static string TestName() => "Couch.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public void The_pipe_name_is_per_user()
    {
        string name = CouchPipe.NameForCurrentUser();
        Assert.StartsWith(CouchPipe.Prefix + "S-1-", name);
    }

    [Fact]
    public void Only_the_current_user_is_allowed_on_the_pipe()
    {
        var security = CouchPipe.CurrentUserOnly();
        var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.IO.Pipes.PipeAccessRule>().ToList();
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        var rule = Assert.Single(rules);
        Assert.Equal(me.User, rule.IdentityReference);
        Assert.True(security.AreAccessRulesProtected); // nothing inherited, no Everyone
        Assert.Equal(me.User, security.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)));
    }

    [Fact]
    public void Only_a_pipe_this_user_owns_is_taken_for_the_agents()
    {
        var security = CouchPipe.CurrentUserOnly();
        Assert.True(CouchPipe.IsOwnedByCurrentUser(security));
        // What .NET's own check wants with administrator rights, and what another program's pipe would have.
        security.SetOwner(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null));
        Assert.False(CouchPipe.IsOwnedByCurrentUser(security));
        Assert.False(CouchPipe.IsOwnedByCurrentUser(new System.IO.Pipes.PipeSecurity()));
    }

    [Fact]
    public async Task Agent_and_shell_talk_over_a_real_named_pipe()
    {
        string name = TestName();
        await using var server = new IpcServer(new NamedPipeListener(name), _log, () => new Status(false, false, "couch"), "test");
        var toAgent = new TaskCompletionSource<IpcMessage>();
        server.MessageReceived += m => toAgent.TrySetResult(m);
        server.Start();

        await using var client = new IpcClient(new NamedPipeConnector(name), "test-shell", _log);
        var toShell = new TaskCompletionSource<IpcMessage>();
        client.MessageReceived += m => { if (m is ShowYourself) toShell.TrySetResult(m); };
        client.Start();
        Assert.True(await client.WaitConnectedAsync(Wait));

        Assert.True(await client.SendAsync(new UserChoseDesk()));
        Assert.IsType<UserChoseDesk>(await toAgent.Task.WaitAsync(Wait));

        var deadline = DateTime.UtcNow + Wait;
        while (!server.IsConnected && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(await server.SendAsync(new ShowYourself()));
        Assert.IsType<ShowYourself>(await toShell.Task.WaitAsync(Wait));
    }

    [Fact]
    public async Task A_second_agent_cannot_take_over_a_pipe_name_in_use()
    {
        string name = TestName();
        await using var first = new NamedPipeListener(name);
        Assert.ThrowsAny<Exception>(() => new NamedPipeListener(name));
    }
}
