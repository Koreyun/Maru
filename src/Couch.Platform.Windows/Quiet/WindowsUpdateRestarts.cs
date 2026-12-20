using System.Globalization;
using Couch.Core.Session;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// Windows Update's active hours (IUpdateRestarts): automatic restarts after an update happen only
/// outside them (learn.microsoft.com, "Manage device restarts after updates"; at most 18 hours).
/// The documented registry route is a machine policy (HKLM\Software\Policies\...\WindowsUpdate,
/// SetActiveHours) that needs an administrator and would lock the person's own choice; instead this
/// writes the person's own active hours, the values Settings, Windows Update, Advanced options,
/// Active hours writes (Users may set them):
///   HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings, ActiveHoursStart and ActiveHoursEnd (DWORD, 0-23)
///   and SmartActiveHoursState (DWORD; 1 = "adjust automatically", which ignores the hours above)
/// Each is read first and put back exactly (a value that was not there is removed again).
/// </summary>
public sealed class WindowsUpdateRestarts : IUpdateRestarts
{
    private const string Key = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    private const string Start = "ActiveHoursStart", End = "ActiveHoursEnd", Smart = "SmartActiveHoursState";

    public ActiveHours Read()
    {
        using var k = Open(writable: false);
        int? start = Get(k, Start), end = Get(k, End), smart = Get(k, Smart);
        int hour = DateTime.Now.Hour;
        string saved = SavedValues.Encode([new(Start, start), new(End, end), new(Smart, smart)]);
        bool automatic = smart == 1;
        string hours = start is { } s && end is { } e ? $"{s}:00 to {e}:00" : "not set";
        return new(saved, start, end, automatic, hour,
            $"active hours {hours}{(automatic ? " (adjusted automatically by Windows)" : "")}; the time here is {hour.ToString(CultureInfo.InvariantCulture)}:xx");
    }

    public void Hold(int startHour, int endHour)
    {
        if (startHour is < 0 or > 23 || endHour is < 0 or > 23) throw new ArgumentOutOfRangeException(nameof(startHour), "hours are 0 to 23");
        using var k = Open(writable: true) ?? throw new InvalidOperationException("Windows Update's settings key is missing");
        // Automatic hours would ignore the ones set here: off for the session, put back on leaving.
        if (Get(k, Smart) is { } smart && smart != 0) k.SetValue(Smart, 0, RegistryValueKind.DWord);
        k.SetValue(Start, startHour, RegistryValueKind.DWord);
        k.SetValue(End, endHour, RegistryValueKind.DWord);
    }

    public void Restore(string saved)
    {
        using var k = Open(writable: true) ?? throw new InvalidOperationException("Windows Update's settings key is missing");
        foreach (var (name, value) in SavedValues.Decode(saved))
        {
            if (name is not (Start or End or Smart)) continue;
            if (value is { } v) k.SetValue(name, v, RegistryValueKind.DWord);
            else k.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private static RegistryKey? Open(bool writable)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return hklm.OpenSubKey(Key, writable);
    }

    private static int? Get(RegistryKey? k, string name) => k?.GetValue(name) is int v ? v : null;
}
