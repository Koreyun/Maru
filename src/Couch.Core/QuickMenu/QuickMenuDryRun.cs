using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;

namespace Couch.Core.QuickMenu;

/// <summary>
/// The quick menu's ports for a dry run (the agent runs without --live, or is not running):
/// reads go to the real thing, changes are logged as "dry-run: would ..." and not made. The
/// volume remembers the level it would have set, so the menu still responds.
/// </summary>
public static class QuickMenuDryRun
{
    public sealed class Volume(ISystemVolume real, ILogger log) : ISystemVolume
    {
        private VolumeLevel? _pretend;

        public VolumeLevel? Read() => _pretend ??= real.Read();

        public void SetLevel(float scalar)
        {
            log.Line($"{DryRun.Prefix}set the volume to {(int)MathF.Round(scalar * 100)} %");
            if (Read() is { } v) _pretend = v with { Scalar = scalar };
        }

        public void SetMuted(bool muted)
        {
            log.Line($"{DryRun.Prefix}{(muted ? "mute" : "unmute")} the sound");
            if (Read() is { } v) _pretend = v with { Muted = muted };
        }
    }

    public sealed class Game(IRunningGame real, ILogger log) : IRunningGame
    {
        public RunningGameInfo? Current => real.Current;

        public QuitResult Quit()
        {
            if (real.Current is not { } g) return new(false, "no game is running");
            log.Line($"{DryRun.Prefix}end {g.Name} ({g.Id})");
            return new(true, "dry run: nothing was ended");
        }
    }
}
