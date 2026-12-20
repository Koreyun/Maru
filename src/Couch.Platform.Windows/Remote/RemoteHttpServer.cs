using System.Net;
using System.Text;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Serilog;

namespace Couch.Platform.Windows.Remote;

/// <summary>
/// The phone remote's web server: System.Net.HttpListener,
/// which is part of .NET (no package; Kestrel would add the ASP.NET Core framework, about 25 MB,
/// to both self-contained programs). Every request goes to Core's RemoteApi; this class only
/// moves bytes and enforces the size and time limits.
///
/// Where it listens is the caller's choice and is logged: <see cref="LoopbackPrefix"/> (tests and
/// a MARU_INSTANCE test copy: this PC only) or <see cref="LanPrefix"/> (the home network; HTTP.sys
/// needs the address reservation turning the remote on asks for, RemoteNetwork.AllowCommands).
/// </summary>
public sealed class RemoteHttpServer : IDisposable
{
    /// <summary>How long a request may take to arrive in full.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Requests handled at the same time; more wait (a phone sends one press at a time).</summary>
    public const int MaxConcurrent = 8;

    private readonly HttpListener _listener = new();
    private readonly Func<RemoteRequest, RemoteResponse> _handle;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConcurrent, MaxConcurrent);
    private Task? _loop;

    /// <param name="tag">What the log calls this server: "remote" (the phone remote) or "link" (Ondol). The agent's log
    /// said "remote: off (setting PhoneRemote)" and then "remote: listening on http://+:8766/", which was the link.</param>
    public RemoteHttpServer(string prefix, Func<RemoteRequest, RemoteResponse> handle, ILogger log, string tag = "remote")
    {
        Tag = tag;
        Prefix = prefix;
        _handle = handle;
        _log = log;
        _listener.Prefixes.Add(prefix);
        _listener.IgnoreWriteExceptions = true;
        // A slow or idle connection is dropped instead of holding a slot.
        _listener.TimeoutManager.IdleConnection = RequestTimeout;
        _listener.TimeoutManager.HeaderWait = RequestTimeout;
        _listener.TimeoutManager.EntityBody = RequestTimeout;
    }

    /// <summary>This PC only (tests, and any MARU_INSTANCE test copy).</summary>
    public static string LoopbackPrefix(int port) => $"http://127.0.0.1:{port}/";

    /// <summary>Every address of this PC on the port (the home network); needs RemoteNetwork.AllowCommands' reservation.</summary>
    public static string LanPrefix(int port) => $"http://+:{port}/";

    public string Prefix { get; }

    /// <summary>The log's name for this server ("remote" or "link").</summary>
    public string Tag { get; }

    public bool Listening => _listener.IsListening;

    /// <summary>Starts listening; throws HttpListenerException (access denied without the reservation, or the port in use).</summary>
    public void Start()
    {
        _listener.Start();
        _log.Line($"{Tag}: listening on {Prefix}");
        _loop = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException ex) when (!_stop.IsCancellationRequested && _listener.IsListening)
            {
                // One connection that broke while it came in: the port is still ours, and ending here
                // left every later request waiting for an answer.
                _log.Warn($"{Tag}: a request could not be taken ({ex.Message}); still listening");
                try { await Task.Delay(200, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (!_stop.IsCancellationRequested) _log.Warn($"{Tag}: the server stopped: " + ex.Message);
                return;
            }
            try { await _slots.WaitAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { context.Response.Abort(); } catch (Exception) { } return; }
            _ = Task.Run(async () =>
            {
                try { await Serve(context).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // A phone that went away mid-answer.
                    _log.Debug("{Line:l}", $"{Tag}: a request ended early: " + ex.GetType().Name + ": " + ex.Message);
                }
                catch (Exception ex) { _log.Warn($"{Tag}: a request failed: " + ex.Message); }
                finally
                {
                    try { context.Response.Close(); } catch (Exception) { }
                    _slots.Release();
                }
            });
        }
    }

    private async Task Serve(HttpListenerContext context)
    {
        var req = context.Request;
        string body = "";
        if (req.HasEntityBody)
        {
            if (req.ContentLength64 > RemoteApi.MaxBody) { Write(context.Response, new RemoteResponse(413, "text/plain; charset=utf-8", "Too large.")); return; }
            body = await ReadBody(req.InputStream).ConfigureAwait(false) ?? "";
            if (body.Length > RemoteApi.MaxBody) { Write(context.Response, new RemoteResponse(413, "text/plain; charset=utf-8", "Too large.")); return; }
        }
        var request = new RemoteRequest(req.HttpMethod, req.Url?.AbsolutePath ?? "/", req.Headers["Host"], body, req.RemoteEndPoint?.Address.ToString() ?? "?")
        {
            Origin = req.Headers["Origin"],
            Cookie = req.Headers["Cookie"],
            UserAgent = req.UserAgent,
            RemoteHeader = req.Headers["X-Maru-Remote"],
            Query = req.Url?.Query,
            Bearer = req.Headers["Authorization"] is { } auth && auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..].Trim() : null,
        };
        Write(context.Response, _handle(request));
    }

    /// <summary>Reads at most MaxBody + 1 bytes, within the request timeout; null when it took too long.</summary>
    private async Task<string?> ReadBody(Stream input)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(RequestTimeout);
        var buffer = new byte[RemoteApi.MaxBody + 1];
        int total = 0;
        try
        {
            while (total < buffer.Length)
            {
                int n = await input.ReadAsync(buffer.AsMemory(total), timeout.Token).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
            }
        }
        catch (OperationCanceledException) { return null; }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    private static void Write(HttpListenerResponse response, RemoteResponse r)
    {
        response.StatusCode = r.Status;
        response.ContentType = r.ContentType;
        response.KeepAlive = false;
        foreach (var (name, value) in RemoteResponse.SecurityHeaders) response.Headers[name] = value;
        if (r.SetCookie is { } cookie) response.Headers["Set-Cookie"] = cookie;
        byte[] bytes;
        if (r.FilePath is { } file)
        {
            // A picture for the Ondol link: the file's bytes (an unreadable file answers 404).
            try { bytes = File.ReadAllBytes(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                response.StatusCode = 404;
                response.ContentType = "text/plain; charset=utf-8";
                bytes = Encoding.UTF8.GetBytes("No picture.");
            }
        }
        else bytes = Encoding.UTF8.GetBytes(r.Body);
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch (ObjectDisposedException) { }
        try { _listener.Close(); } catch (ObjectDisposedException) { }
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _log.Line($"{Tag}: stopped listening on {Prefix}");
    }
}
