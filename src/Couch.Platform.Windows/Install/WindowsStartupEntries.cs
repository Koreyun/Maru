using System.Runtime.Versioning;
using Couch.Core.Install;
using Microsoft.Win32;
using Serilog;

namespace Couch.Platform.Windows.Install;

/// <summary>
/// HKCU\...\Run, and beside it StartupApproved\Run, where Task Manager and Windows' Startup
/// settings note an entry the person switched off there (a binary value whose first byte is odd).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupEntries : IStartupEntries
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run);
        return key?.GetValue(name) as string;
    }

    public bool IsSwitchedOff(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Approved);
        return key?.GetValue(name) is byte[] { Length: > 0 } noted && (noted[0] & 1) == 1;
    }

    public void Set(string name, string command)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Run)) key.SetValue(name, command);
        Forget(name);
    }

    public void Remove(string name)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Run, writable: true)) key?.DeleteValue(name, throwOnMissingValue: false);
        Forget(name);
    }

    /// <summary>Without a note an entry counts as switched on.</summary>
    private static void Forget(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    /// <summary>Start with Windows for the installed Maru, or null when it is not installed (a build folder).</summary>
    public static Autostart? ForInstalled(ILogger log) =>
        Autostart.InstalledAgent(AppContext.BaseDirectory, WindowsAppPaths.LocalRoot(), File.Exists) is { } agent
            ? new Autostart(new WindowsStartupEntries(), agent, File.Exists, log) : null;
}
