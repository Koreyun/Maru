using System;
using System.Collections.Generic;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Made-up Steam activity for the Games space's pictures and tests:
/// a first install part-way, an update part-way, a paused download, an update waiting on an
/// installed game, and games owned but not installed. Nothing here reads Steam or the network.
/// </summary>
public static class SteamSamples
{
    public const string UpdateWaitingId = "1086940";

    private const long Gb = 1024L * 1024 * 1024;

    public static SteamActivitySnapshot Activity() => new(
        [
            new SteamAppStatus("1145360", "Hades", 1026, (long)(3.3 * Gb), (long)(7.9 * Gb), 0, 0),
            new SteamAppStatus("367520", "Hollow Knight", 1030, 125L * 1024 * 1024, 500L * 1024 * 1024, 0, 0),
            new SteamAppStatus("413150", "Stardew Valley", 1538, 190L * 1024 * 1024, 620L * 1024 * 1024, 0, 0),
        ],
        new HashSet<string>(StringComparer.Ordinal) { UpdateWaitingId },
        new HashSet<string>(StringComparer.Ordinal) { UpdateWaitingId, "367520" },
        new HashSet<string>(StringComparer.Ordinal) { UpdateWaitingId, "367520", "1145360", "413150" });

    public static IReadOnlyList<SteamOwnedGame> Owned() =>
    [
        new("620", "Portal 2", TimeSpan.FromHours(14), new DateTime(2024, 3, 2, 0, 0, 0, DateTimeKind.Utc)),
        new("105600", "Terraria", TimeSpan.Zero, null),
        new("220", "Half-Life 2", TimeSpan.FromHours(9), null),
        new("1145360", "Hades", TimeSpan.Zero, null), // downloading: shown under Downloads, not here
        new("504230", "Celeste", TimeSpan.FromHours(3), null),
        new("588650", "Dead Cells", TimeSpan.Zero, null),
    ];
}
