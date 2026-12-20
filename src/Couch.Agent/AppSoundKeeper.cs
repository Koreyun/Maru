using System.Runtime.Versioning;
using Couch.Core.Audio;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Audio;

namespace Couch.Agent;

/// <summary>
/// Puts Spotify's sound (and Edge's, for the YouTube tile) back where it was when the shell that moved it is gone (it crashed, or Spotify
/// was closed first and Windows takes the change only while it runs). Nothing is read but whether the
/// small file is there, until one is.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
internal sealed class AppSoundKeeper : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private readonly System.Threading.Timer _timer;
    private int _looking;

    public AppSoundKeeper(AgentHost host)
    {
        string data = WindowsAppPaths.Create().DataDirectory;
        var devices = new WindowsAppSoundDevices(host.Log);
        var routes = new[]
        {
            (Path: Path.Combine(data, AppSoundRoute.FileName), Name: "Spotify"),
            (Path: Path.Combine(data, AppSoundRoute.EdgeFileName), Name: "Edge"),
        }.Select(r => (r.Path, r.Name, Route: new AppSoundRoute(r.Name == "Edge" ? AppSoundRoute.EdgeApp : r.Name, devices, new PhysicalFileSystem(), r.Path, host.Log))).ToArray();
        _timer = new System.Threading.Timer(_ =>
        {
            if (!routes.Any(r => File.Exists(r.Path)) || Interlocked.Exchange(ref _looking, 1) != 0) return;
            try
            {
                foreach (var (path, name, route) in routes)
                {
                    if (!File.Exists(path)) continue;
                    try { route.PutBackLeftover(); }
                    catch (Exception ex) { host.Log.Warn($"sound: putting {name} back failed: {ex.Message}"); }
                }
            }
            finally { Volatile.Write(ref _looking, 0); }
        }, null, TimeSpan.Zero, Every);
    }

    public void Dispose() => _timer.Dispose();
}
