using System.Collections.Concurrent;
using Couch.Core.Ipc;
using Serilog;

namespace Couch.Tests.Ipc;

/// <summary>
/// The update asks the running agent whether a couch session is on and how it was started
/// (IpcQuery), without taking the shell's place on the pipe.
/// </summary>
public class IpcQueryTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private readonly ILogger _log = new LoggerConfiguration().CreateLogger();
    private readonly InMemoryPipe _pipe = new();
    private readonly List<IAsyncDisposable> _cleanup = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var d in _cleanup) await d.DisposeAsync();
    }

    private IpcServer Agent(bool inCouch, IReadOnlyList<string>? args)
    {
        var server = new IpcServer(_pipe.Listen(), _log, () => new Status(inCouch, true, "couch", args), "test");
        server.Start();
        _cleanup.Add(server);
        return server;
    }

    [Fact]
    public async Task The_agent_says_whether_a_session_is_on_and_how_it_was_started()
    {
        Agent(inCouch: true, ["tray", "--live"]);
        var status = await IpcQuery.StatusAsync(_pipe, "test-update", _log, Wait);
        Assert.NotNull(status);
        Assert.True(status.InCouch);
        Assert.Equal(["tray", "--live"], status.Args);
    }

    [Fact]
    public async Task No_agent_is_null_not_an_error()
    {
        var status = await IpcQuery.StatusAsync(_pipe, "test-update", _log, TimeSpan.FromMilliseconds(200));
        Assert.Null(status);
    }

    [Fact]
    public async Task Asking_leaves_the_shells_link_in_place()
    {
        var server = Agent(inCouch: false, ["tray"]);
        var shell = new IpcClient(_pipe, "test-shell", _log, new IpcClientOptions { ConnectTimeout = TimeSpan.FromMilliseconds(200), ReconnectDelay = TimeSpan.FromMilliseconds(30) });
        var dropped = new ConcurrentQueue<bool>();
        shell.ConnectionChanged += up => { if (!up) dropped.Enqueue(up); };
        shell.Start();
        _cleanup.Add(shell);
        Assert.True(await shell.WaitConnectedAsync(Wait));

        var status = await IpcQuery.StatusAsync(_pipe, "test-update", _log, Wait);
        Assert.NotNull(status);
        await Task.Delay(200);
        Assert.True(server.IsConnected);
        Assert.True(shell.IsConnected);
        Assert.Empty(dropped);
    }

    [Fact]
    public void Status_and_hello_carry_the_new_fields_on_the_wire()
    {
        var s = (Status)IpcCodec.Decode(IpcCodec.Encode(new Status(false, true, "couch", ["tray", "--live"])));
        Assert.Equal(["tray", "--live"], s.Args);
        var h = (Hello)IpcCodec.Decode(IpcCodec.Encode(new Hello(IpcProtocol.Version, "x", 1, Query: true)));
        Assert.True(h.Query);
        // An older agent's Status (no Args) still reads.
        var old = (Status)IpcCodec.Decode("""{"type":"Status","inCouch":true,"live":false,"frontend":"couch"}"""u8);
        Assert.Null(old.Args);
    }
}
