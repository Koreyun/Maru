using Couch.Core.Settings;

namespace Couch.Tests;

/// <summary>
/// A PC that has been through setup: two desk screens, a TV on HDMI 3 and a controller. Tests about
/// switching start from it, so they do not lean on the program's own defaults, which name no
/// hardware in the public copy.
/// </summary>
internal static class TestPc
{
    private static readonly (string Name, object Value)[] Chosen =
    [
        (nameof(CouchSettings.TvMonitorId), "HEC002F"),
        (nameof(CouchSettings.DeskMonitorIds), new[] { "GSM5CE9", "AOC2590" }),
        (nameof(CouchSettings.TvHdmiPort), 3),
        (nameof(CouchSettings.TvInputShellCommand), "am start -a android.intent.action.VIEW -d content://android.media.tv/passthrough/com.hisense.tv.hitvinput%2F.hdmi.HdmiTvInputService%2FHW6"),
        (nameof(CouchSettings.ControllerHardwareId), "VID_045E&PID_0B13"),
        (nameof(CouchSettings.CouchAudioDevice), "HISENSE"),
        (nameof(CouchSettings.UpdateSource), ""),
        (nameof(CouchSettings.OndolLink), true),
        (nameof(CouchSettings.AutoHdrInCouchMode), true),
    ];

    private static readonly CouchSettings Fresh = new();

    /// <summary>The PC as setup left it.</summary>
    public static CouchSettings Settings => After(new CouchSettings());

    /// <summary>What setup chose goes in wherever <paramref name="settings"/> still has the program's default, but for the names in <paramref name="asWritten"/>.</summary>
    public static CouchSettings After(CouchSettings settings, params string[] asWritten)
    {
        foreach (var (name, value) in Chosen)
        {
            if (asWritten.Contains(name)) continue;
            var property = typeof(CouchSettings).GetProperty(name)!;
            object? now = property.GetValue(settings), fresh = property.GetValue(Fresh);
            bool untouched = now is string[] a && fresh is string[] b ? a.SequenceEqual(b) : Equals(now, fresh);
            if (untouched) property.SetValue(settings, value);
        }
        return settings;
    }
}
