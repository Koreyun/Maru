using Couch.Core.Settings;

namespace Couch.Tests.Settings;

/// <summary>
/// Settings the shell reads once at start say so (bug hunt 2026-11-17): the settings screen said
/// "Maru uses the new setting right away" for these, but the shell kept the old value until it
/// restarted (the watchdog's notice time; the scan's online sources, baked in at start).
/// </summary>
public sealed class RestartHonestyTests
{
    [Theory]
    [InlineData(nameof(CouchSettings.AgentLostNoticeSeconds))]
    [InlineData(nameof(CouchSettings.UseSteamStoreMetadata))]
    [InlineData(nameof(CouchSettings.UseOnlineGameArtwork))]
    [InlineData(nameof(CouchSettings.GameEndSettleSeconds))] // the runner is made once (round 4, 2026-12-17)
    public void Settings_read_once_at_start_are_marked_as_applying_after_a_restart(string name) =>
        Assert.True(SettingsCatalog.Get(name).Info.RequiresRestart);
}
