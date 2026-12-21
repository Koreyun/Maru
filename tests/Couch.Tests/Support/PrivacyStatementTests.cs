using Couch.Core;
using Couch.Core.Secrets;
using Couch.Core.Settings;
using Couch.Core.Support;

namespace Couch.Tests.Support;

/// <summary>
/// The plain offline and no-telemetry statement: one text for
/// setup and About, naming every online lookup and nothing else, and the About list saying
/// truthfully which ones are in use from the settings and keys.
/// </summary>
public class PrivacyStatementTests
{
    private static readonly string Statement = string.Join(" ", PrivacyStatement.Lines);

    [Fact]
    public void The_statement_names_every_lookup_and_says_what_never_happens()
    {
        foreach (var name in PrivacyStatement.ServiceNames) Assert.Contains(name, Statement);
        Assert.Equal(PrivacyStatement.ServiceNames, PrivacyStatement.Services(TestPc.Settings, _ => false).Select(s => s.Name));
        Assert.Contains("works offline", Statement);
        Assert.Contains("only for the optional lookups you use", Statement);
        Assert.Contains("No account, no telemetry", Statement);
        Assert.Contains("is ever sent", Statement);
        Assert.Contains(Brand.AppName, Statement);
        Assert.DoesNotContain("Couch", Statement); // the product's name, never the code name
    }

    [Fact]
    public void The_statement_is_short_and_plain()
    {
        Assert.Equal(2, PrivacyStatement.Lines.Count);
        foreach (var line in PrivacyStatement.Lines)
        {
            // Short enough for setup's Welcome step to keep fitting its space (two or three caption lines each).
            Assert.True(line.Length <= 140, $"\"{line}\" is {line.Length} characters; keep each line short");
            Assert.EndsWith(".", line);
            Assert.DoesNotContain("!", line);
            Assert.DoesNotContain("  ", line);
        }
        // Words a person may not know stay out (no "telemetry" explained away, no jargon).
        foreach (var jargon in new[] { "API", "HTTP", "endpoint", "analytics", "GDPR", "PII" })
            Assert.DoesNotContain(jargon, Statement);
    }

    [Fact]
    public void With_no_keys_only_the_Steam_store_and_IMDb_are_in_use()
    {
        var services = PrivacyStatement.Services(TestPc.Settings, _ => false);
        Assert.Equal(["Steam store", "IMDb"], services.Where(s => s.InUse).Select(s => s.Name));
        Assert.Equal("TMDB: not in use. Film and show details and pictures; no key is set.", services.Single(s => s.Name == "TMDB").Line);
        var part = PrivacyStatement.AboutPart(TestPc.Settings, _ => false);
        Assert.Equal("2 of 6 lookups in use", part.Summary);
        Assert.Equal(PrivacyStatement.Lines, part.Paragraphs.Take(2));
    }

    [Fact]
    public void Keys_and_settings_decide_what_is_in_use()
    {
        var keys = new HashSet<string> { ApiKeyNames.Tmdb, ApiKeyNames.SteamGridDb, ApiKeyNames.IgdbClientId, ApiKeyNames.IgdbClientSecret, ApiKeyNames.OpenSubtitles };
        var all = PrivacyStatement.Services(TestPc.Settings, keys.Contains);
        Assert.All(all, s => Assert.True(s.InUse, s.Name));
        Assert.Equal("SteamGridDB: in use. Covers, logos and backgrounds a game lacks; a key is set.", all[1].Line);

        var off = PrivacyStatement.Services(TestPc.After(new CouchSettings { UseSteamStoreMetadata = false, UseOnlineGameArtwork = false, UseImdbRatings = false }), keys.Contains);
        Assert.False(off.Single(s => s.Name == "Steam store").InUse);
        Assert.False(off.Single(s => s.Name == "SteamGridDB").InUse);
        Assert.Equal("a key is set, but SteamGridDB and IGDB artwork is off", off.Single(s => s.Name == "IGDB").Why);
        Assert.False(off.Single(s => s.Name == "IMDb").InUse);
        Assert.True(off.Single(s => s.Name == "TMDB").InUse);
        Assert.Equal("Nothing online in use", PrivacyStatement.AboutPart(TestPc.After(new CouchSettings { UseSteamStoreMetadata = false, UseImdbRatings = false }), _ => false).Summary);

        // IGDB needs both halves of its key.
        Assert.False(PrivacyStatement.Services(TestPc.Settings, n => n == ApiKeyNames.IgdbClientId).Single(s => s.Name == "IGDB").InUse);
    }

    [Fact]
    public void The_About_list_is_complete_about_what_else_goes_online()
    {
        var also = PrivacyStatement.AlsoOnline(TestPc.Settings);
        Assert.Contains("Updates: not in use. No update source is set, so it never looks for updates.", also);
        Assert.Contains(also, l => l.StartsWith("The video player: downloaded from GitHub only when you choose"));
        Assert.Contains(PrivacyStatement.AlsoOnline(TestPc.After(new CouchSettings { UpdateSource = "https://github.com/maru/maru" })), l => l.StartsWith("Updates: in use."));
    }

    [Fact]
    public void Plex_app_icons_and_the_Android_tool_are_on_the_list()
    {
        Assert.Contains("Plex, if you sign in, hears what you watch", Statement);
        var also = PrivacyStatement.AlsoOnline(TestPc.Settings);
        Assert.Contains(also, l => l.StartsWith("Plex: only after you sign in.") && l.Contains("told where you stopped"));
        Assert.Contains(also, l => l.StartsWith("App icons: the pictures"));
        Assert.Contains("App icons: not fetched.", PrivacyStatement.AlsoOnline(TestPc.After(new CouchSettings { WebAppIconsAuto = false })));
        Assert.Contains(also, l => l.StartsWith("Google's Android tool: downloaded from Google only when"));
    }

    [Fact]
    public void The_phone_remote_and_previews_are_said_truthfully()
    {
        // Off by default: with the TV home screen link off too, the list says nothing listens on the
        // network; with the link on it says that only the link does.
        Assert.Contains("Phone remote: off. Nothing listens on the network.", PrivacyStatement.AlsoOnline(TestPc.After(new CouchSettings { OndolLink = false }, nameof(CouchSettings.OndolLink))));
        Assert.Contains(PrivacyStatement.AlsoOnline(TestPc.After(new CouchSettings { OndolLink = true })), l => l.StartsWith("Phone remote: off. Only the TV home screen link listens"));
        var on = PrivacyStatement.AlsoOnline(TestPc.After(new CouchSettings { PhoneRemote = true }));
        Assert.Contains(on, l => l.StartsWith("Phone remote: on.") && l.Contains("home network only") && l.Contains("phones you paired") && l.Contains("nothing goes online"));
        // Preview trailers come from the Steam store, so they sit under its lookup and follow its setting.
        var steam = PrivacyStatement.Services(TestPc.Settings, _ => false).Single(s => s.Name == "Steam store");
        Assert.Contains("preview trailers", steam.What);
        Assert.False(PrivacyStatement.Services(TestPc.After(new CouchSettings { UseSteamStoreMetadata = false }), _ => false).Single(s => s.Name == "Steam store").InUse);
    }
}
