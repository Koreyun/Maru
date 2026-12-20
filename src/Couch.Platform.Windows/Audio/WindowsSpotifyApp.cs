using System.Diagnostics;
using Couch.Core.Audio;
using Couch.Core.Logging;
using Microsoft.Win32;
using Serilog;

namespace Couch.Platform.Windows.Audio;

/// <summary>
/// Spotify's desktop app: found by what Windows opens "spotify:" links with, started minimized.
/// Maru never closes it: it is the person's own app, and it may be playing somewhere else.
/// </summary>
public sealed class WindowsSpotifyApp(ILogger log) : ISpotifyApp
{
    private const string ProcessName = "Spotify";

    public bool Installed => Find() is not null;

    public bool Running
    {
        get
        {
            var all = Process.GetProcessesByName(ProcessName);
            foreach (var p in all) p.Dispose();
            return all.Length > 0;
        }
    }

    public bool Start()
    {
        bool before = Running;
        if (Find() is not { } exe)
        {
            log.Warn("spotify: the app is not installed; nothing started");
            return false;
        }
        try
        {
            // Not minimized by the window style alone: the app shows its window again by itself without its own switch.
            using var p = Process.Start(new ProcessStartInfo(exe, "--minimized") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
            log.Line($"spotify: app {(before ? "already running" : "not running")} before; started minimized; now {(Running ? "running" : "not running yet")}");
            return p is not null || Running;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            log.Warn($"spotify: the app could not be started: {ex.Message}");
            return false;
        }
    }

    private static string? Find()
    {
        using var key = Registry.ClassesRoot.OpenSubKey(@"spotify\shell\open\command");
        return key?.GetValue(null) is string command && Program(command) is { } exe && File.Exists(exe) ? exe : null;
    }

    /// <summary>The program in a "shell\open\command" value: the quoted part, else up to the first space.</summary>
    public static string? Program(string command)
    {
        command = command.Trim();
        string exe = command.StartsWith('"') ? command[1..].Split('"')[0] : command.Split(' ')[0];
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : null;
    }
}
