using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Core.Audio.Surround;

/// <summary>The three places a sound device can stand in surround from several speakers.</summary>
public enum SurroundRole { Front, Left, Right }

/// <summary>
/// "Set up surround": what any PC
/// needs, read from Windows' playback devices and the settings, with no Windows code.
/// One virtual 5.1 device (VB-CABLE, free) that films play into, a front device, and up to two
/// surround devices. The virtual device is never offered as a speaker (the router would hear
/// itself), and the front's device is not offered beside the couch or the other way round. The two
/// surrounds may share one device: a stereo pair, one speaker each side.
/// </summary>
public static class SurroundGuide
{
    /// <summary>Where the free virtual device comes from, as the page says it (never opened from the couch).</summary>
    public const string VirtualSource = "vb-audio.com/Cable";

    /// <summary>The words for an empty left or right: the front plays that surround.</summary>
    public const string FromTheFront = "From the front";

    /// <summary>What the page says while the virtual device is missing.</summary>
    public const string VirtualMissing =
        "Install VB-CABLE, a free virtual sound device from " + VirtualSource + ", on the PC. Then, in Windows' Sound settings, set CABLE Input to 5.1 surround.";

    /// <summary>The setting that holds a role's device.</summary>
    public static string SettingFor(SurroundRole role) => role switch
    {
        SurroundRole.Front => nameof(CouchSettings.SurroundFront),
        SurroundRole.Left => nameof(CouchSettings.SurroundLeft),
        _ => nameof(CouchSettings.SurroundRight),
    };

    /// <summary>The device name a role is set to ("" when not set).</summary>
    public static string Set(CouchSettings s, SurroundRole role) => role switch
    {
        SurroundRole.Front => s.SurroundFront,
        SurroundRole.Left => s.SurroundLeft,
        _ => s.SurroundRight,
    };

    /// <summary>The virtual device as Windows lists it, or null when it is not installed.</summary>
    public static AudioDevice? Virtual(CouchSettings s, IReadOnlyList<AudioDevice> devices) =>
        s.SurroundVirtualDevice.Length == 0 ? null : devices.FirstOrDefault(d => Like(d.Name, s.SurroundVirtualDevice));

    /// <summary>The device a role is set to, when Windows lists it now.</summary>
    public static AudioDevice? Chosen(CouchSettings s, IReadOnlyList<AudioDevice> devices, SurroundRole role)
    {
        string set = Set(s, role);
        return set.Length == 0 ? null : devices.FirstOrDefault(d => Like(d.Name, set));
    }

    /// <summary>The devices a role can take: every playback device but the virtual one and the front's (for the front: the surrounds').</summary>
    public static IReadOnlyList<AudioDevice> Choices(CouchSettings s, IReadOnlyList<AudioDevice> devices, SurroundRole role)
    {
        var others = Enum.GetValues<SurroundRole>().Where(r => r != role && (r == SurroundRole.Front || role == SurroundRole.Front)).Select(r => Set(s, r)).Where(n => n.Length > 0).ToArray();
        return devices
            .Where(d => s.SurroundVirtualDevice.Length == 0 || !Like(d.Name, s.SurroundVirtualDevice))
            .Where(d => !others.Any(o => Like(d.Name, o)))
            .ToArray();
    }

    /// <summary>
    /// A role's value on its row: the device's short name, "Not set" for an empty front,
    /// <see cref="FromTheFront"/> for an empty surround, and "not connected now" when Windows
    /// does not list it (a TV's own sound only appears while the TV is a screen).
    /// </summary>
    public static string Describe(CouchSettings s, IReadOnlyList<AudioDevice> devices, SurroundRole role)
    {
        string set = Set(s, role);
        if (set.Length == 0) return role == SurroundRole.Front ? "Not set" : FromTheFront;
        string name = SoundDeviceNames.Short(Chosen(s, devices, role)?.Name ?? set);
        return Chosen(s, devices, role) is null ? name + ", not connected now" : name;
    }

    /// <summary>What still stands between this PC and surround, in order, or null when it can be turned on.</summary>
    public static string? Missing(CouchSettings s, IReadOnlyList<AudioDevice> devices)
    {
        if (Virtual(s, devices) is null) return VirtualMissing;
        if (s.SurroundFront.Length == 0) return "Choose the front: the TV or soundbar in front of you.";
        return null;
    }

    /// <summary>The words under the guide: the next thing to do, or that surround is ready.</summary>
    public static string Next(CouchSettings s, IReadOnlyList<AudioDevice> devices) =>
        Missing(s, devices) ?? (s.SurroundAuto
            ? "Surround is on. Films and shows with 5.1 or 7.1 sound play from every speaker; stereo plays as before."
            : "Ready. Line the speakers up by ear, then turn surround on.");

    private static bool Like(string name, string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);
}
