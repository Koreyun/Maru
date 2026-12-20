using System.Runtime.Versioning;
using Couch.Library.Import;
using Microsoft.Win32;

namespace Couch.Library.Windows;

/// <summary>
/// The real registry, opened read only. The 64-bit view is used so that key paths such as
/// SOFTWARE\WOW6432Node\GOG.com mean the same thing whatever this process's bitness.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistryReader : IRegistryReader
{
    public string? GetValue(Import.RegistryHive hive, string key, string name)
    {
        try
        {
            using var baseKey = Open(hive);
            using var k = baseKey.OpenSubKey(key, writable: false);
            return k?.GetValue(name) switch
            {
                null => null,
                string s => s,
                string[] many => string.Join("\n", many),
                byte[] => null,
                var other => Convert.ToString(other, System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> SubKeys(Import.RegistryHive hive, string key)
    {
        try
        {
            using var baseKey = Open(hive);
            using var k = baseKey.OpenSubKey(key, writable: false);
            return k?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private static RegistryKey Open(Import.RegistryHive hive) => RegistryKey.OpenBaseKey(
        hive == Import.RegistryHive.LocalMachine ? Microsoft.Win32.RegistryHive.LocalMachine : Microsoft.Win32.RegistryHive.CurrentUser,
        RegistryView.Registry64);
}
