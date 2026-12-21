using Couch.Core.Settings;

namespace Couch.Tests.Settings;

/// <summary>Settings asked for every few seconds are read again only when settings.json changed (StampedSettings).</summary>
public sealed class StampedSettingsTests
{
    [Fact]
    public void The_file_is_read_once_until_its_stamp_changes()
    {
        (DateTime, long)? stamp = (new DateTime(2026, 11, 17, 5, 0, 0, DateTimeKind.Utc), 160);
        int reads = 0;
        var cache = new StampedSettings(() => stamp, () => { reads++; return new CouchSettings { ScreensaverMinutes = reads }; });
        var first = cache.Get();
        for (int i = 0; i < 100; i++) Assert.Same(first, cache.Get());
        Assert.Equal(1, reads);
        stamp = (stamp.Value.Item1.AddSeconds(1), 161); // saved by the settings screen
        Assert.Equal(2, cache.Get().ScreensaverMinutes);
        Assert.Equal(2, cache.Loads);
    }

    [Fact]
    public void A_read_that_failed_is_not_kept_until_the_file_changes()
    {
        (DateTime, long)? stamp = (new DateTime(2026, 11, 17, 5, 0, 0, DateTimeKind.Utc), 160);
        CouchSettings? file = null; // another program holds the file open
        var cache = new StampedSettings(() => stamp, () => file);
        Assert.Equal(new CouchSettings().ScreensaverMinutes, cache.Get().ScreensaverMinutes);
        file = new CouchSettings { ScreensaverMinutes = 42 };
        Assert.Equal(42, cache.Get().ScreensaverMinutes); // the same stamp, read again
        stamp = (stamp.Value.Item1.AddSeconds(1), 161);
        file = null;
        Assert.Equal(42, cache.Get().ScreensaverMinutes); // the last good ones, not the defaults
    }

    [Fact]
    public void Without_a_settings_file_every_ask_loads_as_before()
    {
        int reads = 0;
        var cache = new StampedSettings(() => null, () => { reads++; return new CouchSettings(); });
        cache.Get();
        cache.Get();
        Assert.Equal(2, reads);
    }

    [Fact]
    public void The_stamp_of_a_real_file_follows_its_writes_and_a_missing_one_is_null()
    {
        string path = Path.Combine(Path.GetTempPath(), "maru-stamped-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.Null(StampedSettings.FileStamp(path));
            File.WriteAllText(path, "{}");
            var a = StampedSettings.FileStamp(path);
            File.WriteAllText(path, "{ \"ScreensaverMinutes\": 5 }");
            Assert.NotEqual(a, StampedSettings.FileStamp(path));
        }
        finally { File.Delete(path); }
    }
}
