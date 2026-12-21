using Couch.Core.Profiles;
using Couch.Shell.Desk;
using Couch.Tests.Fakes;
using Couch.Tests.Profiles;

namespace Couch.Tests.Shell.Desk;

/// <summary>Item 20 at the desk: profiles added, changed and removed, and the PIN set only here, sealed, never in plain text.</summary>
public class DeskProfilesTests
{
    private readonly FakeFileSystem _files = new();
    private const string Path = @"C:\data\profiles.json";

    private DeskProfilesModel Model() => new(new ProfileStore(_files, Path, Serilog.Core.Logger.None), new PinLock(new ProfileRulesTests.FakeDpapi(), () => DateTime.UtcNow));

    [Fact]
    public void A_new_profile_with_a_removed_ones_name_does_not_get_its_favourites_and_hours()
    {
        var m = Model();
        var mia = m.Add("Mia")!;
        _files.Files[@"C:\data\profiles\" + mia.Id + ".json"] = "{}"; // her favourites, hours and Continue removals
        Assert.True(m.Remove(mia.Id));
        var again = m.Add("Mia")!;
        Assert.NotEqual(mia.Id, again.Id);
    }

    [Fact]
    public void Profiles_are_added_with_a_free_picture_changed_and_removed_but_Everyone_stays()
    {
        var m = Model();
        var mia = m.Add("Mia", kids: true)!;
        Assert.Equal("mia", mia.Id);
        Assert.NotEqual("wood", mia.Picture); // Everyone's
        Assert.Contains("Set a PIN", m.Status);
        Assert.Null(m.Add("mia"));
        Assert.Null(m.Add("  "));

        Assert.True(m.Update(mia with { Limits = new RatingLimits { Esrb = "T", Pegi = "12", CanadianFilm = "14A" } }));
        Assert.Equal("14A", m.Profiles[1].Limits.CanadianFilm);
        Assert.False(m.Update(UserProfile.Everyone with { Kids = true }));
        Assert.False(m.Remove(UserProfile.EveryoneId));
        Assert.True(m.Remove("mia"));
        Assert.Equal([UserProfile.EveryoneId], m.Profiles.Select(p => p.Id));
    }

    [Fact]
    public void The_PIN_is_four_digits_typed_twice_and_only_its_sealed_hash_is_saved()
    {
        var m = Model();
        Assert.False(m.SetPin("12", "12"));
        Assert.Equal("A PIN is four digits, 0 to 9.", m.Status);
        Assert.False(m.SetPin("1234", "1243"));
        Assert.Equal("The two PINs are not the same.", m.Status);
        Assert.True(m.SetPin("9071", "9071"));
        Assert.True(m.HasPin);
        Assert.DoesNotContain("9071", _files.Files[Path]);
        Assert.True(new PinLock(new ProfileRulesTests.FakeDpapi(), () => DateTime.UtcNow).Try("9071", m.List.Pin).Ok);

        m.ClearPin();
        Assert.False(m.HasPin);
    }

    [Fact]
    public void A_profiles_file_another_program_holds_is_not_written_over_and_no_PIN_is_claimed()
    {
        var m = Model();
        m.Add("Mia", kids: true);
        m.Add("Leo");
        _files.FailReads = true; // read as Everyone only while held

        Assert.False(m.SetPin("9071", "9071"));
        Assert.Equal("The profiles could not be saved.", m.Status);
        Assert.Null(m.Add("Ada"));

        _files.FailReads = false;
        Assert.Equal(["everyone", "mia", "leo"], m.Profiles.Select(p => p.Id));
        Assert.False(m.HasPin);
    }

    [Fact]
    public void A_list_read_while_the_file_was_held_is_not_saved_once_it_is_free()
    {
        // Round two review (2026-12-09): the file was checked only at the save, so a list read as
        // Everyone only while a scan held the file was written over every profile once it let go.
        var store = new ProfileStore(_files, Path, Serilog.Core.Logger.None);
        var m = new DeskProfilesModel(store, new PinLock(new ProfileRulesTests.FakeDpapi(), () => DateTime.UtcNow));
        m.Add("Mia", kids: true);
        _files.FailReads = true;
        var readWhileHeld = store.Load();
        _files.FailReads = false;

        Assert.Throws<IOException>(() => store.Save(readWhileHeld));

        Assert.Equal(["everyone", "mia"], m.Profiles.Select(p => p.Id));
    }
}
