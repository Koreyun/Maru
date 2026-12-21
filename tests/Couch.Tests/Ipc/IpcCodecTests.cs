using System.Buffers.Binary;
using System.Text;
using Couch.Core.Ipc;

namespace Couch.Tests.Ipc;

public class IpcCodecTests
{
    public static TheoryData<IpcMessage> Every() =>
    [
        new Hello(IpcProtocol.Version, "maru-shell", 1234),
        new Welcome(IpcProtocol.Version, "0.1.0"),
        new Reject("no"),
        new Ping(7),
        new Pong(7),
        new ShowYourself(),
        new Hide(),
        new Status(true, false, "couch"),
        new StatusRequest(),
        new GameStarted("steam:1145360"),
        new GameEnded("steam:1145360"),
        new PlayerChanged(true),
        new UserChoseExit(),
        new UserChoseDesk(),
        new UpdateFromCouch(),
        new ShowQuickMenu(),
        new ShowPage("settings"),
        new OpenItem("game", "steam:620"),
        new CoverForGame("steam:1145360", "Starting Elden Ring", "art.png", null),
        new GameCovered("steam:1145360", true),
        new ReleaseGameCover("steam:1145360"),
        new ShellCrashed("NullReferenceException: Object reference not set", "crash-20261116-021530-maru-shell.txt", false),
        new PowerRequest("everything-off", "the sleep timer"),
        new ToggleMouseMode("the quick menu"),
        new TvVolumeRequest("up", "RB held in the player"),
        new MouseModeChanged(true),
        new ToggleFpsCounter("the quick menu"),
        new FpsCounterChanged(true),
        new RemotePress("play-pause"),
        new TvLeftPc("the TV went to Ondol"),
        new RemoteText("hollow knight"),
        new RemotePaired("iPhone"),
        new RemotePairingRequest(),
        new RemotePairingCode("http://192.168.1.20:8765/", "042917", new DateTime(2026, 11, 17, 3, 5, 0, DateTimeKind.Utc)),
        new RemotePairingCode(null, null, null, "The phone remote is off."),
        new RemotePairingEnd(),
        new RemoteVolumeAvailable(true),
        new NowPlayingRequest("the quick menu opened"),
        new NowPlayingRequest("the quick menu is open", "Spotify.exe"),
        new NowPlayingStatus(new Couch.Core.Audio.NowPlaying("Spotify.exe", "Weird Fishes", "Radiohead", "Spotify", true, "C:/data/cache/now-playing/a1.img", true, CanPrevious: true)),
        new NowPlayingStatus(null),
        new MediaControl("Spotify.exe", "next"),
        new MediaControl("Spotify.exe", "previous"),
        new MusicTaken("Spotify"),
    ];

    [Theory]
    [MemberData(nameof(Every))]
    public void Every_message_survives_the_round_trip(IpcMessage message)
    {
        Assert.Equal(message, IpcCodec.Decode(IpcCodec.Encode(message)));
    }

    [Fact]
    public void Every_known_type_is_covered_by_the_round_trip_test()
    {
        var tested = ((IEnumerable<object[]>)Every()).Select(row => row[0].GetType().Name).ToHashSet();
        Assert.Equal(IpcCodec.KnownTypes.Order(), tested.Order());
    }

    [Fact]
    public void The_wire_format_is_flat_json_with_the_type_first()
    {
        string json = Encoding.UTF8.GetString(IpcCodec.Encode(new GameStarted("steam:42")));
        Assert.Equal("""{"type":"GameStarted","gameId":"steam:42"}""", json);
    }

    [Fact]
    public void An_unknown_type_is_returned_as_unknown_not_an_error()
    {
        var m = IpcCodec.Decode("""{"type":"SomethingNew","x":1}"""u8);
        Assert.Equal(new UnknownMessage("SomethingNew"), m);
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        Assert.Equal(new GameEnded("a"), IpcCodec.Decode("""{"type":"GameEnded","gameId":"a","exitCode":3}"""u8));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"gameId":"a"}""")]
    [InlineData("""{"type":"Ping","id":"not a number"}""")]
    // A name said twice, a type that is not text, a frame nested past the reader's depth, a
    // number too large for its field, and an empty frame: each a protocol error, never another
    // exception (the shell's reader ended for good on anything but a protocol error).
    [InlineData("""{"type":"Ping","type":"Pong","id":1}""")]
    [InlineData("""{"type":"GameStarted","gameId":"a","gameId":"b"}""")]
    [InlineData("""{"type":5}""")]
    [InlineData("""{"type":"Ping","id":99999999999999999999999}""")]
    [InlineData("""{"type":"Status","inCouch":true,"live":false,"frontend":"couch","args":"not a list"}""")]
    [InlineData("")]
    public void Bad_frames_are_protocol_errors(string json)
    {
        Assert.Throws<IpcProtocolException>(() => IpcCodec.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void UnknownMessage_can_never_be_sent()
    {
        Assert.Throws<ArgumentException>(() => IpcCodec.Encode(new UnknownMessage("x")));
    }

    [Fact]
    public async Task Frames_are_length_prefixed_and_read_back_whole()
    {
        var s = new MemoryStream();
        await IpcCodec.WriteFrameAsync(s, [1, 2, 3], default);
        await IpcCodec.WriteFrameAsync(s, [], default);
        Assert.Equal(new byte[] { 3, 0, 0, 0, 1, 2, 3, 0, 0, 0, 0 }, s.ToArray());
        s.Position = 0;
        Assert.Equal(new byte[] { 1, 2, 3 }, await IpcCodec.ReadFrameAsync(s, default));
        Assert.Equal(Array.Empty<byte>(), await IpcCodec.ReadFrameAsync(s, default));
        Assert.Null(await IpcCodec.ReadFrameAsync(s, default)); // clean end
    }

    [Fact]
    public async Task A_frame_cut_short_is_an_error_not_a_clean_end()
    {
        var s = new MemoryStream([5, 0, 0, 0, 1, 2]);
        await Assert.ThrowsAsync<IpcProtocolException>(() => IpcCodec.ReadFrameAsync(s, default));
        await Assert.ThrowsAsync<IpcProtocolException>(() => IpcCodec.ReadFrameAsync(new MemoryStream([5, 0]), default));
    }

    [Fact]
    public async Task Oversized_frames_are_refused_both_ways()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, IpcCodec.MaxFrameBytes + 1);
        await Assert.ThrowsAsync<IpcProtocolException>(() => IpcCodec.ReadFrameAsync(new MemoryStream(header), default));
        await Assert.ThrowsAsync<IpcProtocolException>(() => IpcCodec.WriteFrameAsync(new MemoryStream(), new byte[IpcCodec.MaxFrameBytes + 1], default));
    }

    [Fact]
    public void A_frame_nested_past_the_readers_depth_is_a_protocol_error()
    {
        string deep = new string('[', 200) + new string(']', 200);
        Assert.Throws<IpcProtocolException>(() => IpcCodec.Decode(Encoding.UTF8.GetBytes("{\"type\":\"Ping\",\"id\":1,\"x\":" + deep + "}")));
    }
}
