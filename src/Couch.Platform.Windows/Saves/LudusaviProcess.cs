using System.Diagnostics;
using Couch.Core.Saves;

namespace Couch.Platform.Windows.Saves;

/// <summary>
/// Runs ludusavi.exe hidden (no console window on the TV), each argument passed as its own
/// (ArgumentList, so a game's name with spaces or quotes is never split), its output read to the
/// end, and stopped after <see cref="Timeout"/> or when cancelled. Started only by SaveBackups,
/// which never runs it while a game runs.
/// </summary>
public sealed class LudusaviProcess : ILudusaviRunner
{
    /// <summary>The longest one run may take (a big game's first backup can take a while).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public async Task<LudusaviRun> RunAsync(string exe, IReadOnlyList<string> arguments, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return LudusaviRun.Failed(ex.Message); }
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { /* it may already have ended */ }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Timeout);
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var errors = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return new LudusaviRun(process.ExitCode, await output.ConfigureAwait(false), await errors.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
            if (cancel.IsCancellationRequested) throw;
            return LudusaviRun.Failed($"Ludusavi took longer than {Timeout.TotalMinutes:0} minutes and was stopped");
        }
    }
}
