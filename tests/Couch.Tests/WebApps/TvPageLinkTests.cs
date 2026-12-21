using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Couch.Core.WebApps;
using Couch.Library.WebApps;

namespace Couch.Tests.WebApps;

/// <summary>The DevTools pipe to Edge for YouTube's TV screens, against a stand-in Edge on two in-process pipes.</summary>
public sealed class TvPageLinkTests
{
    private static readonly TvPage Page = new() { Url = "https://www.youtube.com/tv", UserAgent = "a TV", Script = "1" };
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Answers each message with what <paramref name="answer"/> gives (null: stays silent); records the methods.</summary>
    private static (TvPageLink Link, List<JsonNode> Asked, Task Edge) Make(Func<string, JsonObject?> answer)
    {
        var toEdge = new AnonymousPipeServerStream(PipeDirection.Out);
        var fromEdge = new AnonymousPipeServerStream(PipeDirection.In);
        var edgeIn = new AnonymousPipeClientStream(PipeDirection.In, toEdge.ClientSafePipeHandle);
        var edgeOut = new AnonymousPipeClientStream(PipeDirection.Out, fromEdge.ClientSafePipeHandle);
        var asked = new List<JsonNode>();
        var edge = Task.Run(() =>
        {
            using (edgeIn)
            using (edgeOut)
            {
                var message = new List<byte>();
                int c;
                while ((c = edgeIn.ReadByte()) >= 0)
                {
                    if (c != 0) { message.Add((byte)c); continue; }
                    var node = JsonNode.Parse(message.ToArray())!;
                    message.Clear();
                    asked.Add(node);
                    if (answer((string)node["method"]!) is not { } reply) continue;
                    reply["id"] = (int)node["id"]!;
                    // An event first, as Edge sends them in between.
                    edgeOut.Write([.. Encoding.UTF8.GetBytes("{\"method\":\"Page.loadEventFired\",\"params\":{}}"), 0]);
                    edgeOut.Write([.. Encoding.UTF8.GetBytes(reply.ToJsonString()), 0]);
                }
            }
        });
        return (new TvPageLink(toEdge, fromEdge), asked, edge);
    }

    private static JsonObject Result(string json) => new() { ["result"] = JsonNode.Parse(json) };

    [Fact]
    public async Task It_waits_for_the_page_says_it_is_a_TV_and_only_then_opens_the_address()
    {
        int looks = 0;
        var (link, asked, edge) = Make(method => method switch
        {
            "Target.getTargets" => Result(++looks < 3 ? """{"targetInfos":[]}""" : """{"targetInfos":[{"type":"page","targetId":"P"}]}"""),
            "Target.attachToTarget" => Result("""{"sessionId":"S"}"""),
            "Runtime.evaluate" => Result("""{"result":{"value":"www.youtube.com/tv"}}"""),
            _ => Result("{}"),
        });
        link.Open(Page, Limit);
        Assert.Equal("www.youtube.com/tv", link.Where(Limit));
        link.Dispose(); // Edge's end closes with ours
        await edge.WaitAsync(Limit);

        Assert.Equal(["Target.getTargets", "Target.getTargets", "Target.getTargets", "Target.attachToTarget", "Page.enable",
            "Page.addScriptToEvaluateOnNewDocument", "Emulation.setUserAgentOverride", "Page.navigate", "Runtime.evaluate"], asked.Select(a => (string)a["method"]!));
        Assert.All(asked.Skip(4), a => Assert.Equal("S", (string?)a["sessionId"]));
        Assert.Equal("a TV", (string?)asked[6]["params"]!["userAgent"]);
        Assert.Equal(Page.Url, (string?)asked[7]["params"]!["url"]);
    }

    [Fact]
    public void A_refusal_and_a_silent_Edge_both_end_in_an_exception()
    {
        var (refusing, _, _) = Make(_ => new JsonObject { ["error"] = new JsonObject { ["message"] = "not today" } });
        using (refusing) Assert.Contains("not today", Assert.Throws<InvalidOperationException>(() => refusing.Open(Page, Limit)).Message);
        var (silent, _, _) = Make(_ => null);
        using (silent) Assert.Throws<TimeoutException>(() => silent.Open(Page, TimeSpan.FromMilliseconds(200)));
    }
}
