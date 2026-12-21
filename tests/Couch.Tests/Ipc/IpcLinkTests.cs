using System.Collections.Concurrent;
using Couch.Core.Ipc;
using Serilog;

namespace Couch.Tests.Ipc;

/// <summary>The agent's server and the shell's client talking over the in-memory pipe.</summary>
public class IpcLinkTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30); // only ends a test that would fail anyway

    /// <summary>
    /// Quick to connect, and patient with an answer that is late because the PC is busy: with 300 ms to
    /// answer, a pause of the tests themselves dropped a good link. Only the test of a silent agent is impatient.
    /// </summary>
    private static readonly IpcClientOptions Fast = new()
    {
        ConnectTimeout = TimeSpan.FromMilliseconds(200),
        HandshakeTimeout = TimeSpan.FromSeconds(20),
        ReconnectDelay = TimeSpan.FromMilliseconds(30),
        RejectedDelay = TimeSpan.FromMilliseconds(30),
        PingInterval = TimeSpan.FromMilliseconds(40),
        DeadAfter = TimeSpan.FromSeconds(60),
    };

    private static readonly IpcClientOptions Impatient = new()
    {
        ConnectTimeout = Fast.ConnectTimeout, HandshakeTimeout = Fast.HandshakeTimeout, ReconnectDelay = Fast.ReconnectDelay,
        RejectedDelay = Fast.RejectedDelay, PingInterval = Fast.PingInterval, DeadAfter = TimeSpan.FromMilliseconds(300),
    };

    private readonly ILogger _log = new LoggerConfiguration().CreateLogger();
    private readonly InMemoryPipe _pipe = new();
    private readonly List<IAsyncDisposable> _cleanup = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var d in _cleanup) await d.DisposeAsync();
    }

    private (IpcServer Server, BlockingCollection<IpcMessage> Got) Agent(bool inCouch = true)
    {
        var server = new IpcServer(_pipe.Listen(), _log, () => new Status(inCouch, false, "couch"), "test");
        var got = new BlockingCollection<IpcMessage>();
        server.MessageReceived += got.Add;
        server.Start();
        _cleanup.Add(server);
        return (server, got);
    }

    private (IpcClient Client, BlockingCollection<IpcMessage> Got) Shell(IpcClientOptions? options = null)
    {
        var client = new IpcClient(_pipe, "test-shell", _log, options ?? Fast);
        var got = new BlockingCollection<IpcMessage>();
        client.MessageReceived += got.Add;
        client.Start();
        _cleanup.Add(client);
        return (client, got);
    }

    private static T Next<T>(BlockingCollection<IpcMessage> got) where T : IpcMessage
    {
        var deadline = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < deadline)
        {
            if (got.TryTake(out var m, deadline - DateTime.UtcNow) && m is T t) return t;
        }
        throw new TimeoutException("no " + typeof(T).Name);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_shell_handler_that_throws_does_not_end_the_link_for_good()
    {
        // The shell's handlers post to the interface thread today; one that ever threw on the
        // pipe's reader took the whole reconnect loop down, and the shell never heard the agent again.
        var (server, _) = Agent();
        var client = new IpcClient(_pipe, "test-shell", _log, Fast);
        var got = new BlockingCollection<IpcMessage>();
        int thrown = 0;
        client.MessageReceived += m =>
        {
            if (m is Status && Interlocked.Exchange(ref thrown, 1) == 0) throw new InvalidOperationException("a handler failed");
            got.Add(m);
        };
        client.Start();
        _cleanup.Add(client);
        await Until(() => Volatile.Read(ref thrown) == 1);
        await Until(() => client.IsConnected && server.IsConnected);
        Assert.True(await server.SendAsync(new ShowYourself()));
        Next<ShowYourself>(got);
    }

    [Fact]
    public async Task An_agent_handler_that_throws_keeps_the_link_and_the_other_handlers()
    {
        var server = new IpcServer(_pipe.Listen(), _log, () => new Status(true, false, "couch"), "test");
        var got = new BlockingCollection<IpcMessage>();
        int connected = 0, gone = 0;
        server.ShellConnected += () => throw new InvalidOperationException("a connect handler failed");
        server.ShellConnected += () => Interlocked.Increment(ref connected);
        server.ShellDisconnected += () => throw new InvalidOperationException("a gone handler failed");
        server.ShellDisconnected += () => Interlocked.Increment(ref gone);
        server.MessageReceived += m => { if (m is UserChoseExit) throw new InvalidOperationException("a message handler failed"); got.Add(m); };
        server.Start();
        _cleanup.Add(server);
        var (client, _) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        await Until(() => server.IsConnected && Volatile.Read(ref connected) == 1);
        Assert.True(await client.SendAsync(new UserChoseExit()));
        Assert.True(await client.SendAsync(new UserChoseDesk()));
        Next<UserChoseDesk>(got);
        Assert.Equal(1, Volatile.Read(ref connected)); // the same link: it was never dropped and made again
        await client.DisposeAsync();
        await Until(() => Volatile.Read(ref gone) == 1);
    }

    [Fact]
    public async Task The_shell_connects_and_gets_the_agents_status()
    {
        var (server, _) = Agent(inCouch: true);
        var (client, got) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        Assert.Equal(new Status(true, false, "couch"), Next<Status>(got));
        await Until(() => server.IsConnected);
    }

    [Fact]
    public async Task ShowYourself_reaches_the_shell_and_UserChoseDesk_reaches_the_agent()
    {
        var (server, toAgent) = Agent();
        var (client, toShell) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        await Until(() => server.IsConnected);

        Assert.True(await server.SendAsync(new ShowYourself()));
        Next<ShowYourself>(toShell);

        Assert.True(await client.SendAsync(new UserChoseDesk()));
        Next<UserChoseDesk>(toAgent);
        Assert.True(await client.SendAsync(new GameStarted("g1")));
        Assert.Equal("g1", Next<GameStarted>(toAgent).GameId);
    }

    [Fact]
    public async Task Pings_are_answered_by_the_link_itself_and_not_passed_on()
    {
        var (server, toAgent) = Agent();
        var (client, _) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        await client.DisposeAsync();
        await Until(() => !server.IsConnected);

        // As the shell's side does it, by hand: every Ping gets its Pong, whatever the PC is doing meanwhile.
        await using var shell = new IpcChannel(await _pipe.ConnectAsync(Wait, default));
        await shell.SendAsync(new Hello(IpcProtocol.Version, "by-hand", 3));
        Assert.IsType<Welcome>(await shell.ReceiveAsync(Wait, default));
        for (int pings = 0; pings < 3; pings++)
        {
            await shell.SendAsync(new Ping(pings));
            IpcMessage? answer;
            while ((answer = await shell.ReceiveAsync(Wait, default)) is Status) { }
            Assert.IsType<Pong>(answer);
        }
        Assert.DoesNotContain(toAgent, m => m is Ping or Pong);
    }

    [Fact]
    public async Task Sending_with_nobody_connected_returns_false()
    {
        var (server, _) = Agent();
        Assert.False(await server.SendAsync(new ShowYourself()));
        var client = new IpcClient(_pipe, "x", _log, Fast); // not started
        _cleanup.Add(client);
        Assert.False(await client.SendAsync(new UserChoseDesk()));
    }

    [Fact]
    public async Task The_shell_waits_for_an_agent_that_starts_later()
    {
        var (client, _) = Shell();
        await Task.Delay(100);
        Assert.False(client.IsConnected);
        Agent();
        Assert.True(await client.WaitConnectedAsync(Wait));
    }

    [Fact]
    public async Task The_shell_reconnects_when_the_agent_restarts()
    {
        var (first, _) = Agent();
        var (client, _) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        // Subscribe only once connected: the first "connected" event may or may not have fired
        // before the handler was attached, so it is not part of what this test checks.
        var changes = new ConcurrentQueue<bool>();
        client.ConnectionChanged += changes.Enqueue;

        await first.DisposeAsync();
        await Until(() => !client.IsConnected);

        var (second, toAgent) = Agent();
        Assert.True(await client.WaitConnectedAsync(Wait));
        await Until(() => second.IsConnected);
        Assert.True(await client.SendAsync(new UserChoseExit()));
        Next<UserChoseExit>(toAgent);
        Assert.Equal([false, true], changes.ToArray());
    }

    [Fact]
    public async Task A_shell_with_another_protocol_version_is_refused()
    {
        Agent();
        var stream = await _pipe.ConnectAsync(Wait, default);
        await using var channel = new IpcChannel(stream);
        await channel.SendAsync(new Hello(IpcProtocol.Version + 1, "future-shell", 1));
        var answer = await channel.ReceiveAsync(Wait, default);
        Assert.Contains("not supported", Assert.IsType<Reject>(answer).Reason);
        Assert.Null(await channel.ReceiveAsync(Wait, default)); // and closed
    }

    [Fact]
    public async Task A_connection_that_does_not_start_with_Hello_is_closed()
    {
        var (server, toAgent) = Agent();
        var stream = await _pipe.ConnectAsync(Wait, default);
        await using var channel = new IpcChannel(stream);
        await channel.SendAsync(new UserChoseDesk());
        Assert.Null(await channel.ReceiveAsync(Wait, default));
        Assert.Empty(toAgent);
        Assert.False(server.IsConnected);
    }

    [Fact]
    public async Task A_newer_shell_replaces_the_older_link()
    {
        var (server, toAgent) = Agent();
        var (old, _) = Shell();
        Assert.True(await old.WaitConnectedAsync(Wait));
        await Until(() => server.IsConnected);

        var stream = await _pipe.ConnectAsync(Wait, default);
        await using var newer = new IpcChannel(stream);
        await newer.SendAsync(new Hello(IpcProtocol.Version, "newer", 2));
        Assert.IsType<Welcome>(await newer.ReceiveAsync(Wait, default));
        Assert.IsType<Status>(await newer.ReceiveAsync(Wait, default));

        Assert.True(await server.SendAsync(new Hide()));
        Assert.IsType<Hide>(await newer.ReceiveAsync(Wait, default));
    }

    [Fact]
    public async Task An_agent_that_stops_answering_is_dropped_and_the_shell_retries()
    {
        // A fake agent that says Welcome and then goes silent (hung, not closed).
        var listener = _pipe.Listen();
        var (client, _) = Shell(Impatient);
        var accepted = new List<IpcChannel>();
        var fakeAgent = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                var ch = new IpcChannel(await listener.AcceptAsync(default));
                accepted.Add(ch);
                Assert.IsType<Hello>(await ch.ReceiveAsync(Wait, default));
                await ch.SendAsync(new Welcome(IpcProtocol.Version, "silent"));
            }
        });
        await fakeAgent.WaitAsync(Wait); // the second accept proves the client gave up on the first
        foreach (var ch in accepted) await ch.DisposeAsync();
        await listener.DisposeAsync();
        await Until(() => !client.IsConnected);
    }

    [Fact]
    public async Task Disposing_the_client_ends_the_link_on_the_agent_side()
    {
        var (server, _) = Agent();
        var (client, _) = Shell();
        Assert.True(await client.WaitConnectedAsync(Wait));
        await Until(() => server.IsConnected);
        bool gone = false;
        server.ShellDisconnected += () => gone = true;
        await client.DisposeAsync();
        await Until(() => gone && !server.IsConnected);
    }
}
