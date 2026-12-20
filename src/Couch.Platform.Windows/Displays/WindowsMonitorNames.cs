using System.Runtime.Versioning;
using Couch.Core.Displays;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The name each monitor gives itself, from the EDID Windows keeps for every monitor it has
/// seen (HKLM\SYSTEM\CurrentControlSet\Enum\DISPLAY\&lt;id&gt;\&lt;instance&gt;\Device Parameters\EDID).
/// The registry keeps it while the screen is off, so the TV has a name at the desk too. Read
/// only: this class opens the keys for reading and never writes.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsMonitorNames
{
    private const string Root = @"SYSTEM\CurrentControlSet\Enum\DISPLAY";

    /// <summary>EDID names by short monitor ID; a monitor without a readable name is left out.</summary>
    public static IReadOnlyDictionary<string, string> Read()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var display = Registry.LocalMachine.OpenSubKey(Root, writable: false);
            if (display is null) return names;
            foreach (string id in display.GetSubKeyNames())
            {
                using var monitor = display.OpenSubKey(id, writable: false);
                if (monitor is null) continue;
                foreach (string instance in monitor.GetSubKeyNames())
                {
                    using var parameters = monitor.OpenSubKey(instance + @"\Device Parameters", writable: false);
                    if (parameters?.GetValue("EDID") is byte[] edid && ScreenNames.FromEdid(edid) is { } name)
                    {
                        names[id] = name;
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // No names: screens fall back to their maker's name (ScreenNames.Base).
        }
        return names;
    }
}
