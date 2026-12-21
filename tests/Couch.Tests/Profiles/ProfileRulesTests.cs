using Couch.Core.Browse;
using Couch.Core.Profiles;
using Couch.Core.Secrets;
using Couch.Core.Stats;
using Couch.Tests.Fakes;

namespace Couch.Tests.Profiles;

/// <summary>
/// Item 20: light local profiles. A Kids profile's ratings (ESRB, PEGI, the Canadian and US film
/// and TV certifications the data carries), its PIN (four digits, sealed with DPAPI, rate-limited),
/// and what is each profile's own: favourites, Continue and stats.
/// </summary>
public class ProfileRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>DPAPI stood in for: reversible, and never the plain bytes.</summary>
    internal sealed class FakeDpapi : ISecretProtector
    {
        public int Sealed { get; private set; }
        public byte[] Protect(byte[] plain) { Sealed++; return [0x44, .. plain.Select(b => (byte)(b ^ 0x5A))]; }
        public byte[] Unprotect(byte[] p)
        {
            if (p.Length == 0 || p[0] != 0x44) throw new System.Security.Cryptography.CryptographicException("not ours");
            return [.. p.Skip(1).Select(b => (byte)(b ^ 0x5A))];
        }
    }

    private static readonly RatingLimits Kid = new() { Esrb = "E10+", Pegi = "7", CanadianFilm = "PG" };

    // ---- ratings ----

    [Theory]
    [InlineData("ESRB", "E", true)]
    [InlineData("ESRB", "E10+", true)]
    [InlineData("ESRB", "T", false)]
    [InlineData("ESRB", "M", false)]
    [InlineData("PEGI", "3", true)]
    [InlineData("PEGI", "7", true)]
    [InlineData("PEGI", "12", false)]
    [InlineData("USK", "6", true)]
    [InlineData("USK", "12", false)]
    [InlineData("ACB", "PG", false)] // 8 is over the stricter limit (PEGI 7)
    [InlineData("ACB", "G", true)]
    [InlineData("Age", "18", false)]
    [InlineData("Age", "3", true)]
    public void Games_are_held_to_their_own_board_and_other_boards_to_the_stricter_limit(string board, string label, bool allowed) =>
        Assert.Equal(allowed, RatingRules.AllowsGame(new AgeRating(board, label), Kid, allowUnrated: false));

    [Theory]
    [InlineData("CA", "G", true)]
    [InlineData("CA", "PG", true)]
    [InlineData("CA", "14A", false)]
    [InlineData("CA", "18A", false)]
    [InlineData("CA", "R", false)]
    [InlineData("CA", "C8", true)]   // Canadian TV
    [InlineData("CA", "14+", false)]
    [InlineData("US", "PG", true)]
    [InlineData("US", "PG-13", false)]
    [InlineData("US", "TV-Y7", true)]
    [InlineData("US", "TV-14", false)]
    [InlineData("GB", "12A", false)]
    [InlineData("GB", "U", false)]   // unreadable: unrated, and unrated is off
    public void Films_and_shows_are_held_to_the_Canadian_film_limit(string country, string cert, bool allowed) =>
        Assert.Equal(allowed, RatingRules.AllowsWatch(new AgeRating(country, cert), Kid, allowUnrated: false));

    [Fact]
    public void Unrated_titles_follow_the_setting()
    {
        Assert.False(RatingRules.AllowsGame(null, Kid, allowUnrated: false));
        Assert.True(RatingRules.AllowsGame(null, Kid, allowUnrated: true));
        Assert.False(RatingRules.AllowsWatch(null, Kid, allowUnrated: false));
        Assert.True(RatingRules.AllowsWatch(new AgeRating("CA", "E"), Kid, allowUnrated: true)); // Exempt reads as unrated
    }

    [Fact]
    public void A_higher_limit_lets_more_through_and_Everyone_sees_everything()
    {
        var teen = new RatingLimits { Esrb = "T", Pegi = "12", CanadianFilm = "14A" };
        Assert.True(RatingRules.AllowsGame(new AgeRating("ESRB", "T"), teen, false));
        Assert.True(RatingRules.AllowsWatch(new AgeRating("CA", "14A"), teen, false));
        Assert.False(RatingRules.AllowsWatch(new AgeRating("CA", "18A"), teen, false));
        Assert.True(ProfileScope.Everyone.AllowsGame(new AgeRating("ESRB", "AO")));
        Assert.True(ProfileScope.Everyone.AllowsWatch(null));
        Assert.False(ProfileScope.Everyone.SettingsHidden);
    }

    [Fact]
    public void A_Kids_scope_hides_settings_web_apps_and_shut_down()
    {
        var kids = new ProfileScope(new UserProfile { Id = "mia", Name = "Mia", Kids = true, Limits = Kid }, new ProfileData(), allowUnrated: false);
        Assert.True(kids.SettingsHidden);
        Assert.True(kids.WebAppsHidden);
        Assert.True(kids.ShutDownHidden);
        Assert.False(kids.AllowsGame(new AgeRating("PEGI", "16")));
        Assert.True(kids.AllowsWatch(new AgeRating("CA", "G")));
    }

    // ---- the PIN ----

    [Fact]
    public void A_PIN_is_exactly_four_digits()
    {
        Assert.True(PinLock.IsValid("0420"));
        Assert.False(PinLock.IsValid("042"));
        Assert.False(PinLock.IsValid("04201"));
        Assert.False(PinLock.IsValid("04a0"));
        Assert.False(PinLock.IsValid(null));
        Assert.False(PinLock.IsValid("٠١٢٣")); // other scripts' digits are not 0 to 9
    }

    [Fact]
    public void The_PIN_is_kept_only_as_a_sealed_salted_hash()
    {
        var dpapi = new FakeDpapi();
        var pin = new PinLock(dpapi, () => Now);
        string a = pin.Seal("2468"), b = pin.Seal("2468");
        Assert.Equal(2, dpapi.Sealed);
        Assert.NotEqual(a, b); // a new salt each time
        Assert.DoesNotContain("2468", a);
        Assert.DoesNotContain("2468", System.Text.Encoding.UTF8.GetString(dpapi.Unprotect(Convert.FromBase64String(a))));
        Assert.True(pin.Try("2468", a).Ok);
        Assert.Throws<ArgumentException>(() => pin.Seal("12"));
    }

    [Fact]
    public void A_seal_from_another_user_or_PC_never_opens()
    {
        string other = Convert.ToBase64String([0x99, 1, 2, 3]);
        Assert.Equal(PinOutcome.Wrong, new PinLock(new FakeDpapi(), () => Now).Try("2468", other).Outcome);
        Assert.Equal(PinOutcome.NoPin, new PinLock(new FakeDpapi(), () => Now).Try("2468", "").Outcome);
    }

    [Fact]
    public void Three_wrong_tries_lock_the_pad_and_each_wrong_try_after_doubles_the_wait()
    {
        var now = Now;
        var pin = new PinLock(new FakeDpapi(), () => now);
        string sealedPin = pin.Seal("2468");

        Assert.Equal(new PinAnswer(PinOutcome.Wrong, 2, null), pin.Try("1111", sealedPin));
        Assert.Equal("That is not the PIN. One more try.", pin.Try("1111", sealedPin).Words(now));
        var locked = pin.Try("1111", sealedPin);
        Assert.Equal(PinOutcome.Locked, locked.Outcome);
        Assert.Equal(now + PinLock.FirstLock, locked.LockedUntilUtc);
        Assert.Equal("Too many tries. Try again in 30 s.", locked.Words(now));
        // Even the right PIN waits out the lock.
        Assert.Equal(PinOutcome.Locked, pin.Try("2468", sealedPin).Outcome);

        now += PinLock.FirstLock;
        var again = pin.Try("1111", sealedPin);
        Assert.Equal(now + TimeSpan.FromSeconds(60), again.LockedUntilUtc);
        now += TimeSpan.FromHours(2);
        for (int i = 0; i < 10; i++) { pin.Try("1111", sealedPin); now += PinLock.LongestLock; }
        Assert.Equal(now + PinLock.LongestLock, pin.Try("1111", sealedPin).LockedUntilUtc); // never longer than the longest

        now += PinLock.LongestLock;
        Assert.True(pin.Try("2468", sealedPin).Ok);
        Assert.Equal(PinOutcome.Wrong, pin.Try("1111", sealedPin).Outcome); // all cleared
    }

    // ---- profiles.json ----

    [Fact]
    public void Everyone_is_always_first_and_ids_are_unique()
    {
        var files = new FakeFileSystem();
        var store = new ProfileStore(files, @"C:\data\profiles.json", Serilog.Core.Logger.None);
        Assert.Equal([UserProfile.Everyone], store.Load().Profiles);
        Assert.False(store.Load().AskWho);

        var list = new ProfileList { Profiles = [new UserProfile { Id = "mia", Name = " Mia ", Kids = true }, new UserProfile { Id = "MIA", Name = "Twin" }] };
        Assert.Equal("mia-2", list.NewId("Mia"));
        store.Save(list);
        var back = store.Load();
        Assert.Equal(["everyone", "mia"], back.Profiles.Select(p => p.Id));
        Assert.Equal("Mia", back.Profiles[1].Name);
        Assert.True(back.AskWho);
        Assert.Equal(UserProfile.Everyone, back.Find("nobody"));

        files.Files[@"C:\data\profiles.json"] = "{ not json";
        Assert.Equal([UserProfile.Everyone], store.Load().Profiles);
    }

    // ---- what is a profile's own ----

    private static ProfileScope Mia(ProfileData data) => new(new UserProfile { Id = "mia", Name = "Mia", Kids = true }, data, allowUnrated: true);

    [Fact]
    public void Favourites_are_the_profile_own_and_Everyone_keeps_the_library_mark()
    {
        var data = ProfileScope.WithFavourite(new ProfileData(), "steam:1", true);
        Assert.True(Mia(data).IsFavourite("steam:1", libraryFavourite: false));
        Assert.False(Mia(data).IsFavourite("steam:2", libraryFavourite: true));
        Assert.True(ProfileScope.Everyone.IsFavourite("steam:2", libraryFavourite: true));
        Assert.Empty(ProfileScope.WithFavourite(data, "STEAM:1", false).Favourites);
    }

    [Fact]
    public void Continue_holds_only_what_the_profile_played_at_its_own_time()
    {
        var data = ProfileScope.WithSession(new ProfileData(), new ProfileSession(ProfileSession.Game, "game:steam:1", Now.AddHours(-3), Now.AddHours(-2)));
        var played = new ContinueCandidate("game:steam:1", ContinueKind.Game, Now.AddMinutes(-5)); // someone else played it since
        var never = new ContinueCandidate("film:4", ContinueKind.Film, Now);

        Assert.Equal(Now.AddHours(-2), Mia(data).Continue(played)!.ActivityUtc);
        Assert.Null(Mia(data).Continue(never));
        Assert.Same(never, ProfileScope.Everyone.Continue(never));
    }

    [Fact]
    public void Stats_count_only_the_sessions_inside_the_profile_own_stretches()
    {
        var data = ProfileScope.WithSession(new ProfileData(), new ProfileSession(ProfileSession.Watch, "film:4", Now.AddHours(-3), Now.AddHours(-1)));
        PlayRecord R(PlayKind kind, double hoursAgo) => new(kind, "x", "X", Now.AddHours(-hoursAgo), TimeSpan.FromMinutes(30));
        var all = new[] { R(PlayKind.Film, 2.5), R(PlayKind.Game, 2), R(PlayKind.Episode, 10), R(PlayKind.Film, 1.01) };
        Assert.Equal([all[0], all[3]], Mia(data).Records(all));
        Assert.Equal(all, ProfileScope.Everyone.Records(all));
    }

    [Fact]
    public void Sessions_keep_only_the_newest_ones_past_the_cap()
    {
        var data = new ProfileData();
        for (int i = 0; i < ProfileData.MaxSessions + 3; i++)
            data = ProfileScope.WithSession(data, new ProfileSession(ProfileSession.Game, "game:a", Now.AddMinutes(i), Now.AddMinutes(i + 1)));
        Assert.Equal(ProfileData.MaxSessions, data.Sessions.Count);
        Assert.Equal(Now.AddMinutes(3), data.Sessions[0].StartUtc);
    }

    [Fact]
    public void Each_profile_data_file_round_trips_and_Everyone_writes_none()
    {
        var files = new FakeFileSystem();
        var store = new ProfileDataStore(files, @"C:\data\profiles", Serilog.Core.Logger.None);
        var data = ProfileScope.WithDismissed(ProfileScope.WithFavourite(new ProfileData(), "steam:1", true), "film:4", Now);
        store.Save("mia", data);
        store.Save(UserProfile.EveryoneId, data);
        var back = store.Load("mia");
        Assert.Equal(["steam:1"], back.Favourites);
        Assert.Equal(Now, back.Dismissed["film:4"]);
        Assert.Empty(store.Load(UserProfile.EveryoneId).Favourites);
        Assert.Single(files.Files.Keys, k => k.StartsWith(@"C:\data\profiles\"));
        Assert.Empty(ProfileScope.WithoutDismissed(back, ["FILM:4"]).Dismissed);
    }
}
