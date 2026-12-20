using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Couch.Core.Session;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// Keyboard and mouse idle time (CouchNative.IdleSeconds) and the "turn off the screen after"
/// time that Get-IdleThreshold read with powercfg. Both only read.
/// </summary>
public sealed partial class WindowsIdle : IIdle
{
    public int IdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LASTINPUTINFO>() };
        if (!PInvoke.GetLastInputInfo(ref info)) return 0;
        return (int)(unchecked((uint)Environment.TickCount - info.dwTime) / 1000);
    }

    public int? ScreenOffSeconds()
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg", "/q SCHEME_CURRENT SUB_VIDEO VIDEOIDLE")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return ParsePowercfg(output);
        }
        catch { return null; }
    }

    /// <summary>The AC value from powercfg's output, e.g. "Current AC Power Setting Index: 0x00000258".</summary>
    public static int? ParsePowercfg(string output)
    {
        var m = AcIndex().Match(output);
        if (m.Success) return Hex(m.Groups[1].Value);
        // Windows in another language names its lines otherwise; the last two values are always
        // the plugged-in and the battery one (before them the least, the most and the step).
        var values = HexValue().Matches(output);
        return values.Count >= 2 ? Hex(values[^2].Groups[1].Value) : null;

        static int Hex(string digits) => int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)")]
    private static partial Regex AcIndex();

    [GeneratedRegex(@":\s*0x([0-9a-fA-F]{1,8})\b")]
    private static partial Regex HexValue();
}
