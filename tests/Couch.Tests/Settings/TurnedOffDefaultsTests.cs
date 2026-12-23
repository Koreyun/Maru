using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

/// <summary>
/// Auto HDR in couch mode and the Music tab are off for a new person (1.0.5), and stay as they were
/// for someone who had Maru before (SettingsLoader.KeepAsItWas).
/// </summary>
public class TurnedOffDefaultsTests
{
    private readonly FakeFileSystem _files = new();
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local");

    private CouchSettings Load() => new SettingsLoader(_files, _paths).Load().Settings;
    private void Save(CouchSettings s) => new SettingsWriter(_files, _paths).Save(s);
    private void SpotifyWasUsed() => _files.Files[Path.Combine(_paths.DataDirectory, "spotify", "shelves.json")] = "{}";

    [Fact]
    public void A_new_person_has_both_off_also_after_a_save()
    {
        Assert.False(Load().AutoHdrInCouchMode);
        Assert.False(Load().MusicTab);
        Save(SettingsCatalog.With(Load(), nameof(CouchSettings.NightMode), true));
        Assert.False(Load().AutoHdrInCouchMode);
        Assert.False(Load().MusicTab);
    }

    [Fact]
    public void Settings_from_before_keep_Auto_HDR_on_and_Music_only_where_Spotify_was_used()
    {
        _files.Files[_paths.SettingsFile] = "{ \"TvBrand\": \"lg\" }";
        Assert.True(Load().AutoHdrInCouchMode);
        Assert.False(Load().MusicTab);
        SpotifyWasUsed();
        Assert.True(Load().MusicTab);
    }

    [Fact]
    public void Switched_off_by_the_person_they_stay_off()
    {
        SpotifyWasUsed();
        _files.Files[_paths.SettingsFile] = "{ \"TvBrand\": \"lg\" }";
        Save(SettingsCatalog.With(Load(), nameof(CouchSettings.AutoHdrInCouchMode), false));
        Assert.False(Load().AutoHdrInCouchMode);
        Assert.True(Load().MusicTab); // written with it, as it was
        Save(SettingsCatalog.With(Load(), nameof(CouchSettings.MusicTab), false));
        Assert.False(Load().MusicTab);
    }

    [Fact]
    public void An_older_file_that_turned_Auto_HDR_off_is_left_alone()
    {
        _files.Files[_paths.SettingsFile] = "{ \"AutoHdrInCouchMode\": false }";
        Assert.False(Load().AutoHdrInCouchMode);
    }
}
