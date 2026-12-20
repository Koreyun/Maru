using Couch.Core.Session;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// Windows' Auto HDR on and off for couch mode (IAutoHdr). The switch behind Settings, System,
/// Display, HDR, "Auto HDR" is one part of a per-user text value:
///   HKCU\Software\Microsoft\DirectX\UserGpuPreferences, DirectXUserGlobalSettings (REG_SZ),
///   for example "AutoHDREnable=1;SwapEffectUpgradeEnable=1;"
/// Only the AutoHDREnable part is read and written (DirectXGlobalSettings); every other switch in
/// the text stays as it was. What was there is put back exactly: a part that was not there is
/// taken out again, and a value that was not there is removed. Windows applies the switch to a
/// game when the game starts, so a game already running keeps what it started with.
/// </summary>
public sealed class WindowsAutoHdr : IAutoHdr
{
    private const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string Value = "DirectXUserGlobalSettings";

    // The saved names: the switch, and whether the whole value was there (1) or not (absent).
    private const string SavedSwitch = "AutoHDREnable";
    private const string SavedValue = "DirectXUserGlobalSettings";

    public QuietReading Read()
    {
        string? text = ReadText();
        int? sw = ParseSwitch(DirectXGlobalSettings.Get(text, DirectXGlobalSettings.AutoHdr));
        string saved = SavedValues.Encode([new(SavedSwitch, sw), new(SavedValue, text is null ? null : 1)]);
        bool on = sw == 1;
        return new(saved, on, $"Auto HDR {(on ? "on" : "off")} ({Value} {(text is null ? "not set" : "\"" + text + "\"")})");
    }

    public void TurnOn() => WriteText(DirectXGlobalSettings.With(ReadText(), DirectXGlobalSettings.AutoHdr, "1"));

    public void Restore(string saved)
    {
        var values = SavedValues.Decode(saved).ToDictionary(v => v.Key, v => v.Value);
        if (!values.TryGetValue(SavedSwitch, out int? sw)) return;
        bool valueWasThere = values.TryGetValue(SavedValue, out int? there) && there is not null;
        string after = DirectXGlobalSettings.With(ReadText(), DirectXGlobalSettings.AutoHdr, sw?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!valueWasThere && after.Length == 0)
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, writable: true);
            k?.DeleteValue(Value, throwOnMissingValue: false);
            return;
        }
        WriteText(after);
    }

    private static int? ParseSwitch(string? s) =>
        int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null;

    private static string? ReadText()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Value) as string;
    }

    private static void WriteText(string text)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key, writable: true);
        k.SetValue(Value, text, RegistryValueKind.String);
    }
}
