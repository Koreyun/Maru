using System.Collections.Generic;
using System.Linq;

namespace Couch.Shell.Design;

/// <summary>
/// The shell's performance workarounds, each a named setting that can be turned off (for a
/// comparison on the TV, or if one ever misbehaves). The shell's log and the navigation profile
/// say how each is set.
/// </summary>
public static class ShellPerformance
{
    /// <summary>Every switch by setting name, with its value as the shell runs with it.</summary>
    public static IReadOnlyList<(string Name, string Value)> All =>
    [
        (nameof(Couch.Core.Settings.CouchSettings.ShellGpuPictureMemoryMb), $"{(Program.Skia.MaxGpuResourceSizeBytes ?? 0) / (1024 * 1024)} MB"),
        (nameof(Couch.Core.Settings.CouchSettings.ShellArtworkMemoryMb), ArtworkMemory),
    ];

    /// <summary>The decoded-picture bound the shell runs with (set when the games side starts, HomeRoutes).</summary>
    public static string ArtworkMemory { get; set; } = "not read yet";

    public static string Describe() => string.Join(", ", All.Select(s => $"{s.Name}={s.Value}"));
}
