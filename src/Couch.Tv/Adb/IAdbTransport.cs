using Couch.Core.Settings;
using Couch.Tv.AndroidTv;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Tv.Adb;

/// <summary>
/// How shell commands reach an Android TV. Two ways: Google's adb.exe (AdbExeTransport, the
/// default) or Couch's own protocol client (AdbNative), chosen by the TvAdbClient setting.
/// The Android TV driver sends the same shell commands through either.
/// </summary>
public interface IAdbTransport
{
    /// <summary>The TvAdbClient value: "adb.exe" or "builtin".</summary>
    string Name { get; }

    /// <summary>False when this way cannot work at all (adb.exe not found).</summary>
    bool IsAvailable { get; }

    /// <summary>What it uses, for "check tv": adb.exe's path, or the key file.</summary>
    string Location { get; }

    /// <summary>Connects and reports whether the TV accepts this PC. May show the TV's permission prompt; waits up to authWait for Allow.</summary>
    AdbConnectResult Connect(string address, TimeSpan authWait);

    /// <summary>Runs one shell command and waits for its output.</summary>
    AdbShellResult Shell(string address, string command, TimeSpan timeout);

    /// <summary>Sends one shell command in the background; never blocks the caller. Commands go out in order.</summary>
    void ShellInBackground(string address, string command);

    /// <summary>The same without waiting its turn: a volume press, which must not wait for the nine seconds of a wake.</summary>
    void ShellNow(string address, string command) => ShellInBackground(address, command);

    /// <summary>Waits up to <paramref name="limit"/> for the commands still on their way; true when none is left.</summary>
    bool WaitIdle(TimeSpan limit) => true;
}

/// <summary>Google's adb.exe, exactly as the prototype's Send-Tv and TvSetup used it.</summary>
public sealed class AdbExeTransport(IAdb adb, TimeSpan? settleAfterConnect = null) : IAdbTransport
{
    public const string ClientName = "adb.exe";

    public string Name => ClientName;
    public bool IsAvailable => adb.Path is not null;
    public string Location => adb.Path ?? "not found (AdbPath setting, or adb.exe on PATH)";

    /// <summary>adb connect, a 2 s pause (as TvSetup did), then adb devices to read the state.</summary>
    public AdbConnectResult Connect(string address, TimeSpan authWait)
    {
        string connected = adb.Run(["connect", address], TimeSpan.FromSeconds(15)).Output;
        Thread.Sleep(settleAfterConnect ?? TimeSpan.FromSeconds(2));
        string devices = adb.Run(["devices"], TimeSpan.FromSeconds(10)).Output;
        string detail = connected + "\n" + devices;
        // Newer adb says so on connect, and the TV may be missing from the list while it asks.
        if (connected.Contains("failed to authenticate", StringComparison.OrdinalIgnoreCase)
            || connected.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)) return new(AdbConnectState.Unauthorized, detail);
        // The TV's own line: another device on the list (a phone on USB) may not have allowed this PC.
        if (devices.Split('\n').Any(l => l.TrimStart().StartsWith(address, StringComparison.OrdinalIgnoreCase)
                && l.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))) return new(AdbConnectState.Unauthorized, detail);
        if (System.Text.RegularExpressions.Regex.IsMatch(devices, System.Text.RegularExpressions.Regex.Escape(address) + @"\s+device"))
            return new(AdbConnectState.Connected, detail);
        return new(AdbConnectState.Unreachable, detail);
    }

    public AdbShellResult Shell(string address, string command, TimeSpan timeout)
    {
        var (code, output) = adb.Run(["-s", address, "shell", command], timeout);
        return new(code == 0, output, code == 0 ? "" : $"adb exit code {code}");
    }

    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;

    /// <summary>
    /// adb connect, then adb -s address shell command: the prototype's Send-Tv. One after another:
    /// the wake is one line that runs on the TV for some nine seconds and ends by choosing the PC's
    /// input, so a Home sent beside it arrived first and the TV went back to the PC's input.
    /// </summary>
    public void ShellInBackground(string address, string command)
    {
        lock (_queueGate)
        {
            _queue = _queue.IsCompleted
                ? Start(address, command)
                : _queue.ContinueWith(_ => Start(address, command), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    public void ShellNow(string address, string command) => _ = Start(address, command);

    private Task Start(string address, string command) =>
        adb.RunInBackground(["connect", address], ["-s", address, "shell", command]);

    public bool WaitIdle(TimeSpan limit)
    {
        Task pending;
        lock (_queueGate) pending = _queue;
        return Task.WaitAny([pending], limit) == 0;
    }
}

/// <summary>Picks the transport the TvAdbClient setting names.</summary>
public static class AdbTransports
{
    public const string Builtin = "builtin";

    public static IAdbTransport Create(CouchSettings settings, IAdb adbExe, Func<IAdbTransport> builtin, ILogger log)
    {
        if (string.Equals(settings.TvAdbClient, Builtin, StringComparison.OrdinalIgnoreCase)) return builtin();
        if (!string.Equals(settings.TvAdbClient, AdbExeTransport.ClientName, StringComparison.OrdinalIgnoreCase))
            log.Warn($"tv: TvAdbClient '{settings.TvAdbClient}' is not adb.exe or builtin; using adb.exe");
        return new AdbExeTransport(adbExe);
    }
}
