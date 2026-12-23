using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.WebApps;

namespace Couch.Library.WebApps;

/// <summary>
/// Maru's end of Edge's DevTools pipe (--remote-debugging-pipe: JSON messages, each ended by a
/// zero byte) for one app's run (Core TvPage). It finds the app's page, says what Edge is to call
/// itself there, adds the page's script and opens the address. What it set holds only while the
/// pipe is open, so it is kept until the app closes; closing it makes Edge close. On plain
/// streams, so tests need no Edge.
/// </summary>
public sealed class TvPageLink : IDisposable
{
    private readonly Stream _toEdge;
    private readonly Stream _fromEdge;
    private readonly object _writing = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
    private int _id;
    private volatile bool _ended;
    private string? _session;

    public TvPageLink(Stream toEdge, Stream fromEdge)
    {
        _toEdge = toEdge;
        _fromEdge = fromEdge;
        new Thread(Read) { IsBackground = true, Name = "tv page link" }.Start();
    }

    /// <summary>Edge closed its end (the app is gone).</summary>
    public bool Ended => _ended;

    /// <summary>Opens the page as a TV. Throws when Edge does not answer within <paramref name="limit"/> or refuses a step.</summary>
    public void Open(TvPage page, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        TimeSpan Left() => until - DateTime.UtcNow is { Ticks: > 0 } left ? left : throw new TimeoutException($"Edge showed no page within {limit.TotalSeconds:0} s");

        // Edge answers before its window exists: its page is looked for until it is there.
        string? target;
        while ((target = Page(Ask("Target.getTargets", new JsonObject(), null, Left()))) is null) Thread.Sleep(50);
        _session = (string?)Ask("Target.attachToTarget", new JsonObject { ["targetId"] = target, ["flatten"] = true }, null, Left())?["sessionId"]
            ?? throw new InvalidOperationException("Edge gave no session for its page");
        Ask("Page.enable", new JsonObject(), _session, Left()); // without it the added script never runs
        if (page.Script is { } script) Ask("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = script }, _session, Left());
        Ask("Emulation.setUserAgentOverride", new JsonObject { ["userAgent"] = page.UserAgent }, _session, Left());
        Ask("Page.navigate", new JsonObject { ["url"] = page.Url }, _session, Left());
    }

    /// <summary>The host and path the page is on now (nothing after them: that can say what is watched), or null.</summary>
    public string? Where(TimeSpan limit) => Evaluate("location.host + location.pathname", limit);

    /// <summary>
    /// Whether the page itself hears the keys ("focus true, visible, on BODY"), for the log: its window can be in
    /// front while Edge's page is not listening. Null when Edge did not answer.
    /// </summary>
    public string? Focus(TimeSpan limit) => Evaluate("'focus ' + document.hasFocus() + ', ' + document.visibilityState + ', on ' + (document.activeElement ? document.activeElement.tagName : 'nothing')", limit);

    /// <summary>Runs <paramref name="expression"/> in the page; its value as text, or null when Edge did not answer or the value is not text.</summary>
    public string? Evaluate(string expression, TimeSpan limit)
    {
        if (_session is null) return null;
        try { return Ask("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["returnByValue"] = true }, _session, limit)?["result"]?["value"] is JsonValue v && v.TryGetValue(out string? text) ? text : null; }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    private static string? Page(JsonNode? targets) =>
        (string?)(targets?["targetInfos"] as JsonArray)?.FirstOrDefault(t => (string?)t?["type"] == "page")?["targetId"];

    private JsonNode? Ask(string method, JsonObject parameters, string? session, TimeSpan limit)
    {
        int id = Interlocked.Increment(ref _id);
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
        if (session is not null) message["sessionId"] = session;
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        try
        {
            if (_ended) throw new IOException("Edge closed the link");
            byte[] bytes = [.. JsonSerializer.SerializeToUtf8Bytes(message), 0];
            lock (_writing)
            {
                _toEdge.Write(bytes);
                _toEdge.Flush();
            }
            if (Task.WaitAny([answer.Task], limit) < 0) throw new TimeoutException($"Edge did not answer {method}");
            var reply = answer.Task.GetAwaiter().GetResult();
            if (reply?["error"] is { } error) throw new InvalidOperationException($"Edge refused {method}: {(string?)error["message"]}");
            return reply?["result"];
        }
        finally { _waiting.TryRemove(id, out _); }
    }

    private void Read()
    {
        var message = new MemoryStream();
        var buffer = new byte[16384];
        try
        {
            int n;
            while ((n = _fromEdge.Read(buffer)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (buffer[i] != 0) { message.WriteByte(buffer[i]); continue; }
                    Take(message.ToArray());
                    message.SetLength(0);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        _ended = true;
        foreach (var waiting in _waiting.Values) waiting.TrySetException(new IOException("Edge closed the link"));
        _fromEdge.Dispose();
    }

    private void Take(byte[] json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            // Answers only; Edge's events (no id) are not used.
            if ((int?)node?["id"] is { } id && _waiting.TryGetValue(id, out var waiting)) waiting.TrySetResult(node);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
    }

    /// <summary>Closes Maru's end; Edge closes the app, and the reading thread ends with it.</summary>
    public void Dispose()
    {
        try { _toEdge.Dispose(); }
        catch (IOException) { }
    }
}
