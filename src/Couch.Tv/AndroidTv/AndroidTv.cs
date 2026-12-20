using System.Globalization;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tv.Adb;
using Serilog;

namespace Couch.Tv.AndroidTv;

/// <summary>The shell commands this Android TV (a Hisense) understands. Ported from the script.</summary>
public static class AndroidTvCommands
{
    public const string Wake = "input keyevent 224";   // KEYCODE_WAKEUP
    public const string Home = "input keyevent 3";     // KEYCODE_HOME
    public const string Sleep = "input keyevent 223";  // KEYCODE_SLEEP

    /// <summary>KEYCODE_VOLUME_UP, KEYCODE_VOLUME_DOWN and KEYCODE_VOLUME_MUTE (the speaker's mute, not the microphone's 91).</summary>
    public static int VolumeKeyCode(Couch.Core.Audio.TvVolumeKey key) => key switch
    {
        Couch.Core.Audio.TvVolumeKey.Up => 24,
        Couch.Core.Audio.TvVolumeKey.Down => 25,
        _ => 164,
    };

    /// <summary>
    /// "input keyevent 24 24 24": one shell command for several presses (input takes a list of
    /// key codes), so a held button costs one adb round trip per send. 1 to 10 presses.
    /// </summary>
    public static string Volume(Couch.Core.Audio.TvVolumeKey key, int times) =>
        "input keyevent " + string.Join(' ', Enumerable.Repeat(VolumeKeyCode(key).ToString(CultureInfo.InvariantCulture), Math.Clamp(times, 1, 10)));

    /// <summary>Get-TvInputCommand: the TvInputShellCommand setting, or the standard "HDMI n" key.</summary>
    public static string Input(CouchSettings s) =>
        s.TvInputShellCommand.Length > 0
            ? s.TvInputShellCommand
            : "input keyevent " + (242 + s.TvHdmiPort).ToString(CultureInfo.InvariantCulture); // KEYCODE_TV_INPUT_HDMI_1 is 243

    /// <summary>
    /// Get-TvWakeCommand: wake, wait 3 s, switch input. A TV coming out of standby ignores the
    /// first input request, so if it was asleep the input is asked for again 6 s
    /// later; if it was already on, only once, to avoid a needless blink. The second request is
    /// the TvResendInputFromStandby workaround and can be switched off.
    /// </summary>
    public static string WakeAndShowPc(CouchSettings s)
    {
        string input = Input(s);
        if (!s.TvResendInputFromStandby) return $"{Wake}; sleep 3; {input}";
        return "w=$(dumpsys power | grep -c mWakefulness=Awake); " + Wake + "; sleep 3; " + input +
               "; [ $w -eq 0 ] && { sleep 6; " + input + "; }";
    }
}

/// <summary>
/// Where the TV's network address is kept: tv-address.txt in Maru's data folder.
/// </summary>
public sealed class TvAddressStore(IFileSystem files, string couchFile)
{
    public (string Address, string Source) Read()
    {
        try
        {
            if (files.FileExists(couchFile))
            {
                string a = files.ReadAllText(couchFile).Trim();
                if (a.Length > 0) return (a, couchFile);
            }
        }
        catch (IOException) { }
        return ("", "");
    }

    /// <summary>Saves an address given to "tv setup", adding the adb port if missing. "" forgets the address.</summary>
    public string Save(string address)
    {
        string a = address.Trim();
        if (a.Length > 0 && !a.Contains(':')) a += ":5555";
        files.CreateDirectory(Path.GetDirectoryName(couchFile)!);
        files.WriteAllText(couchFile, a);
        return a;
    }
}

/// <summary>
/// The Android TV driver: Send-Tv from the prototype. Commands go out in the background, so a
/// TV that is off or unreachable never holds up couch mode. Does nothing until set up. The
/// shell commands are the same whichever adb transport (adb.exe or built-in) carries them.
/// </summary>
public sealed class AndroidTv(CouchSettings settings, IAdbTransport adb, TvAddressStore address, ILogger log) : ITvDriver, Couch.Core.Audio.ITvVolume
{
    public string Name => TvDrivers.AndroidTv;

    public void WakeAndShowPc() => Send(AndroidTvCommands.WakeAndShowPc(settings), $"wake + HDMI {settings.TvHdmiPort}");
    public void GoHome() => Send(AndroidTvCommands.Home, "home screen");
    public void Sleep() => Send(AndroidTvCommands.Sleep, "sleep");

    /// <summary>The TV's volume keys (ControlTvVolume); the agent wraps this with DryRun.TvVolume unless --live.</summary>
    public void Press(Couch.Core.Audio.TvVolumeKey key, int times) =>
        Send(AndroidTvCommands.Volume(key, times), $"volume {Couch.Core.Audio.TvVolumeKeys.Name(key)} x{times}", now: true);

    /// <summary>Leaving couch mode and quitting at once: the Home or Sleep still in the queue goes out first.</summary>
    public bool WaitIdle(TimeSpan limit)
    {
        if (adb.WaitIdle(TimeSpan.Zero)) return true;
        log.Line($"tv: a TV command is still on its way; waiting up to {limit.TotalSeconds:0} s before exiting");
        bool done = adb.WaitIdle(limit);
        log.Line(done ? "tv: done; exiting" : "tv: not done in time; exiting anyway (the TV may not have got it)");
        return done;
    }

    /// <summary>Read only: is everything in place to send? Nothing goes to the TV.</summary>
    public TvProbe Probe()
    {
        string addr = address.Read().Address;
        if (!settings.TvControl) return new(false, "TvControl is off");
        if (addr.Length == 0) return new(false, "not set up (maru-agent tv setup --address <ip> --live)");
        if (!adb.IsAvailable) return new(false, $"{adb.Name}: {adb.Location}");
        return new(true, $"Android TV at {addr} via {adb.Name} ({adb.Location})");
    }

    public void Send(string shellCommand, string what, bool now = false)
    {
        if (!settings.TvControl) return;
        string addr = address.Read().Address;
        if (addr.Length == 0 || !adb.IsAvailable)
        {
            log.Line("tv: not set up yet (run maru-agent tv setup); skipping");
            return;
        }
        try
        {
            if (now) adb.ShellNow(addr, shellCommand);
            else adb.ShellInBackground(addr, shellCommand);
            log.Line("tv: " + what);
        }
        catch (Exception ex) { log.Line($"tv: could not send ({what}): {ex.Message}"); }
    }
}

/// <summary>
/// Invoke-TvSetup: connect once, explain the permission prompt, then wake the TV and switch
/// it to the PC so the person can watch it work. Returns the lines to show; sends to the TV.
/// Only ever run by a person, with --live.
/// </summary>
public sealed class AndroidTvSetup(CouchSettings settings, IAdbTransport adb, TvAddressStore address, ILogger log)
{
    /// <summary>How long the built-in client waits for someone to choose Allow on the TV.</summary>
    public static readonly TimeSpan AuthWait = TimeSpan.FromSeconds(60);

    public IEnumerable<string> Run(string? newAddress, string adbFolderHint)
    {
        if (!adb.IsAvailable)
        {
            yield return "adb.exe not found. Download Google's SDK Platform-Tools for Windows, unzip it, and put the";
            yield return $"'platform-tools' folder inside {adbFolderHint} (or set AdbPath in settings.json). Then run this again.";
            yield return "Or try Maru's built-in client instead: set \"TvAdbClient\": \"builtin\" in settings.json.";
            yield break;
        }
        if (!string.IsNullOrWhiteSpace(newAddress)) address.Save(newAddress);
        string addr = address.Read().Address;
        if (addr.Length == 0) { yield return "Give the TV address, e.g.  maru-agent tv setup --address 192.168.1.50 --live"; yield break; }

        yield return $"Connecting to the TV at {addr} ...";
        if (adb.Name == AdbTransports.Builtin)
        {
            yield return "(built-in adb client) If the TV asks \"Allow USB debugging?\", tick \"Always allow from this computer\"";
            yield return $"and choose Allow. Waiting up to {AuthWait.TotalSeconds:0} s.";
        }
        var connected = adb.Connect(addr, AuthWait);
        yield return connected.Detail;
        log.Line($"tv: setup connect to {addr} via {adb.Name}: {connected.State}");
        if (connected.State == AdbConnectState.Unauthorized)
        {
            yield return "";
            yield return "The TV is asking for permission. On the TV, tick \"Always allow from this computer\" and choose Allow,";
            yield return "then run this command again.";
            yield break;
        }
        if (!connected.Connected)
        {
            yield return "";
            yield return "Could not connect. Check the TV is on, the address is right, and network debugging is enabled on the TV.";
            yield break;
        }
        yield return "";
        yield return $"Connected. Waking the TV and switching it to HDMI {settings.TvHdmiPort} now - watch the TV.";
        yield return Printed(adb.Shell(addr, AndroidTvCommands.WakeAndShowPc(settings), TimeSpan.FromSeconds(30)));
        yield return "";
        yield return "If the TV did NOT switch to the PC input, send Claude everything below this line.";
        yield return "--- TV inputs ---";
        var inputs = Printed(adb.Shell(addr, "dumpsys tv_input", TimeSpan.FromSeconds(15)))
            .Split('\n')
            .Where(l => l.Contains("inputId", StringComparison.OrdinalIgnoreCase) || l.Contains("HDMI", StringComparison.Ordinal))
            .Take(40)
            .Select(l => l.Trim());
        foreach (var l in inputs) yield return l;
        log.Line($"tv: setup run for {addr}");
    }

    private static string Printed(AdbShellResult r) => r.Error.Length == 0 ? r.Output : (r.Output + "\n" + r.Error).Trim();
}
