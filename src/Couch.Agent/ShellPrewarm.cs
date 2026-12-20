using System.Diagnostics;
using Couch.Core.Logging;

namespace Couch.Agent;

/// <summary>
/// Getting ready on intent, the cold start: when the TV's Ondol
/// asks the link for its shelf, Maru's program files (and the libraries Home reads first) are read
/// once, at the lowest priority, so Windows has them in memory (and has scanned them) before a pick
/// starts couch mode. The first play after an install took 5.3 s for the loading screen and
/// 3 to 4 s for the shell's start, against about 1 s and 0.6 s warm. At most every
/// <see cref="Every"/>, never in couch mode, live only; read only (nothing is changed or kept).
/// Already in memory, it costs a memory copy.
/// </summary>
public static class ShellPrewarm
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    private static long _lastTicks;
    private static int _running;

    /// <summary>
    /// A game plays at the desk (the TV may sit on Ondol meanwhile): Steam says a game of its runs
    /// (RunningAppID), or Windows says something has the screen full. Read only.
    /// </summary>
    public static bool GamePlaying()
    {
        try
        {
            using var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (steam?.GetValue("RunningAppID") is int app && app != 0) return true;
        }
        catch { }
        return Couch.Platform.Windows.Quiet.WindowsDoNotDisturb.FullScreenBusy();
    }

    public static void Maybe(AgentHost host)
    {
        if (!host.Live || host.DeskSimulation || host.State.Load().Couch) return;
        if (GamePlaying()) return; // never during play (and not counted: it tries again at the next ask)
        long now = Environment.TickCount64, last = Interlocked.Read(ref _lastTicks);
        if (last != 0 && now - last < (long)Every.TotalMilliseconds) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        Interlocked.Exchange(ref _lastTicks, now);
        new Thread(() =>
        {
            try { Read(host); }
            catch (Exception ex) { host.Log.Line($"prewarm: stopped ({ex.GetType().Name}: {ex.Message})"); }
            finally { Interlocked.Exchange(ref _running, 0); }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "prewarm" }.Start();
    }

    private static void Read(AgentHost host)
    {
        var watch = Stopwatch.StartNew();
        var files = new List<string>();
        if (Couch.Platform.Windows.Frontend.WindowsFrontend.FindShellExe(host.Settings.ShellExe) is { } shell && Path.GetDirectoryName(shell) is { } dir)
        {
            files.AddRange(Directory.EnumerateFiles(dir, "*.dll"));
            files.AddRange(Directory.EnumerateFiles(dir, "*.exe"));
        }
        foreach (var db in new[] { "library.db", "media.db" })
        {
            string f = Path.Combine(host.Files.Directory, db);
            if (File.Exists(f)) files.Add(f);
        }
        var buffer = new byte[1 << 20];
        long bytes = 0;
        foreach (var f in files)
        {
            if (host.State.Load().Couch) { host.Log.Line("prewarm: couch mode started; stopped"); return; }
            if (GamePlaying()) { host.Log.Line("prewarm: a game started at the desk; stopped"); return; }
            try
            {
                // Shared reading: a running Maru or SQLite may have the file open.
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, buffer.Length, FileOptions.SequentialScan);
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0) bytes += n;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(1); // never a burst
        }
        host.Log.Line($"prewarm: read {files.Count} files ({bytes / (1024 * 1024)} MB) of Maru's program and libraries in {watch.ElapsedMilliseconds} ms, so a start from the TV finds them ready");
    }
}
