using System.Globalization;
using System.Text;

namespace Couch.Core.Displays;

/// <summary>
/// One screen in a saved layout: where it sits on the desktop, its size, refresh rate and
/// turn. A screen saved with no size (Width 0) was off.
/// </summary>
/// <param name="Name">The output it was on (\\.\DISPLAY1).</param>
/// <param name="ShortId">The short monitor ID (GSM5CE9).</param>
/// <param name="DevicePath">Windows' path for the monitor, when known; picks the right one of two identical monitors.</param>
/// <param name="Orientation">0 landscape, 1 portrait (90°), 2 landscape flipped, 3 portrait flipped.</param>
public sealed record LayoutMonitor(
    string Name, string ShortId, string DevicePath,
    int Width, int Height, int Frequency, int Orientation, int X, int Y)
{
    public bool On => Width > 0 && Height > 0;

    /// <summary>See <see cref="DisplayPath.Ntsc"/>; null in a layout saved before it was kept.</summary>
    public bool? Ntsc { get; init; }
}

/// <summary>
/// Reads and writes saved screen layouts (desk-layout.cfg, tv-only.cfg, couch-layout.cfg) in
/// NirSoft MultiMonitorTool's .cfg format, so layouts saved by the prototype or by earlier
/// versions of Maru still load. Writes two extra keys, DevicePath and Ntsc, which MultiMonitorTool ignores.
/// </summary>
public static class MonitorLayoutFile
{
    public static IReadOnlyList<LayoutMonitor> Parse(string text)
    {
        var list = new List<LayoutMonitor>();
        Dictionary<string, string>? section = null;
        void Flush()
        {
            if (section is null) return;
            string Get(string key) => section.TryGetValue(key, out var v) ? v.Trim() : "";
            int Int(string key) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
            list.Add(new LayoutMonitor(
                Get("Name"), ShortIdOf(Get("MonitorID")), Get("DevicePath"),
                Int("Width"), Int("Height"), Int("DisplayFrequency"), Int("DisplayOrientation"),
                Int("PositionX"), Int("PositionY"))
            {
                Ntsc = Get("Ntsc") switch { "1" => true, "0" => false, _ => null },
            });
        }

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int eq = line.IndexOf('=');
            if (section is null || eq <= 0) continue;
            section[line[..eq].Trim()] = line[(eq + 1)..];
        }
        Flush();
        return list;
    }

    public static string Format(IEnumerable<LayoutMonitor> monitors)
    {
        var sb = new StringBuilder();
        int i = 0;
        foreach (var m in monitors)
        {
            string I(int n) => n.ToString(CultureInfo.InvariantCulture);
            sb.Append("[Monitor").Append(I(i++)).Append("]\r\n");
            sb.Append("Name=").Append(m.Name).Append("\r\n");
            sb.Append("MonitorID=").Append(m.ShortId.Length > 0 ? @"MONITOR\" + m.ShortId : "").Append("\r\n");
            sb.Append("SerialNumber=\r\n");
            sb.Append("BitsPerPixel=").Append(m.On ? "32" : "0").Append("\r\n");
            sb.Append("Width=").Append(I(m.Width)).Append("\r\n");
            sb.Append("Height=").Append(I(m.Height)).Append("\r\n");
            sb.Append("DisplayFlags=0\r\n");
            sb.Append("DisplayFrequency=").Append(I(m.Frequency)).Append("\r\n");
            sb.Append("DisplayOrientation=").Append(I(m.Orientation)).Append("\r\n");
            sb.Append("PositionX=").Append(I(m.X)).Append("\r\n");
            sb.Append("PositionY=").Append(I(m.Y)).Append("\r\n");
            if (m.DevicePath.Length > 0) sb.Append("DevicePath=").Append(m.DevicePath).Append("\r\n");
            if (m.On && m.Ntsc is { } ntsc) sb.Append("Ntsc=").Append(ntsc ? "1" : "0").Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>MONITOR\GSM5CE9\{…}\0006 → GSM5CE9; '' when there is none.</summary>
    public static string ShortIdOf(string monitorId)
    {
        var parts = monitorId.Split('\\');
        return parts.Length > 1 ? parts[1] : "";
    }
}
