using System.Diagnostics;
using System.Text;
using Couch.Core.Links;

namespace Couch.Platform.Windows.Links;

/// <summary>Calls the address, or starts the file without a window of its own (a program shows its own).</summary>
public sealed class WindowsSessionActionRunner(HttpMessageHandler? handler = null) : ISessionActionRunner
{
    public async Task<string> Post(Uri address, string json)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = SessionActions.Limit;
        using var ask = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        using var answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return $"answered {(int)answer.StatusCode}";
    }

    public async Task<string> Run(string file, string eventName)
    {
        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(file)! };
        if (Path.GetExtension(file).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = "powershell.exe";
            // Windows runs no scripts at all unless told; a downloaded, unsigned one stays refused.
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-File", file }) start.ArgumentList.Add(a);
        }
        else start.FileName = file;
        start.Environment["MARU_EVENT"] = eventName;
        using var p = Process.Start(start) ?? throw new InvalidOperationException("nothing was started");
        using var limit = new CancellationTokenSource(SessionActions.Limit);
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return $"ended with {p.ExitCode}";
        }
        catch (OperationCanceledException) { return "is still running"; }
    }
}
