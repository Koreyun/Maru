using Couch.Core.Design;
using Couch.Core.WebApps;
using Couch.Tests.Fakes;

namespace Couch.Tests.WebApps;

/// <summary>FEATURE-RESEARCH item 13: what may be a custom web app, its id, folders and the built-in list.</summary>
public sealed class WebAppRulesTests
{
    private static readonly IReadOnlyList<WebApp> Builtins = WebAppCatalog.BuiltIns;

    [Theory]
    [InlineData("Crunchyroll", "https://www.crunchyroll.com")]
    [InlineData("Disney+ Kids", "https://www.disneyplus.com/kids")]
    [InlineData("BBC iPlayer", "https://www.bbc.co.uk/iplayer")]
    [InlineData("Plex: Live TV", "https://app.plex.tv/desktop#!/live-tv")]
    [InlineData("Home server", "https://localhost:32400/web")]
    public void A_sane_name_and_an_https_address_are_accepted(string name, string url) =>
        Assert.Null(WebAppRules.Validate(name, url, Builtins));

    [Theory]
    [InlineData("http://www.example.com", "Use an address that starts with https://.")]
    [InlineData("file:///C:/Windows/win.ini", "Use an address that starts with https://.")]
    [InlineData("javascript:alert(1)", "Use an address that starts with https://.")]
    [InlineData("ftp://example.com", "Use an address that starts with https://.")]
    [InlineData("https://user:secret@example.com", "Leave the user name and password out of the address.")]
    [InlineData("https://intranet", "That is not a web address.")]
    [InlineData("https://www.exa mple.com", "An address has no spaces.")]
    [InlineData("", "Type the app's address.")]
    [InlineData("example", "That is not a web address.")]
    public void Only_https_web_addresses_are_accepted(string url, string why) =>
        Assert.Equal(why, WebAppRules.Validate("Example", url, Builtins));

    [Theory]
    [InlineData("", "Give the app a name.")]
    [InlineData("   ", "Give the app a name.")]
    [InlineData("<script>", "Use letters, numbers and spaces in the name.")]
    [InlineData("a/b", "Use letters, numbers and spaces in the name.")]
    [InlineData("C:\\Windows", "Use letters, numbers and spaces in the name.")]
    [InlineData("+++", "Use letters, numbers and spaces in the name.")]
    [InlineData("Line\nbreak", "Use letters, numbers and spaces in the name.")]
    [InlineData("netflix", "There is already an app called netflix.")]
    public void A_name_must_be_sane_and_new(string name, string why) =>
        Assert.Equal(why, WebAppRules.Validate(name, "https://www.example.com", Builtins));

    [Fact]
    public void A_name_is_at_most_forty_characters() =>
        Assert.Equal("Keep the name to 40 characters or fewer.", WebAppRules.Validate(new string('a', 41), "https://www.example.com", Builtins));

    [Fact]
    public void Renaming_an_app_to_its_own_name_is_not_a_clash() =>
        Assert.Null(WebAppRules.Validate("Netflix", "https://www.netflix.com", Builtins, exceptId: "netflix"));

    [Theory]
    [InlineData("www.example.com", "https://www.example.com")]
    [InlineData("  https://example.com/tv  ", "https://example.com/tv")]
    [InlineData("http://example.com", "http://example.com")]
    public void A_bare_address_gets_https_and_another_scheme_is_left_to_be_refused(string typed, string made) =>
        Assert.Equal(made, WebAppRules.NormalizeUrl(typed));

    [Theory]
    [InlineData("Crunchyroll", "crunchyroll")]
    [InlineData("Disney+ Kids", "disneyplus-kids")]
    [InlineData("  BBC   iPlayer!  ", "bbc-iplayer")]
    [InlineData("Ünïcode only ★", "n-code-only")]
    [InlineData("★★★", "app")]
    public void An_id_is_made_of_safe_characters(string name, string id)
    {
        Assert.Equal(id, WebAppRules.MakeId(name, []));
        Assert.True(WebAppRules.IsSafeId(id));
    }

    [Fact]
    public void An_id_never_clashes_with_another_app()
    {
        Assert.Equal("netflix-2", WebAppRules.MakeId("Netflix", Builtins));
        var two = Builtins.Append(new WebApp { Id = "netflix-2", Name = "x", Url = "https://x.com" }).ToList();
        Assert.Equal("netflix-3", WebAppRules.MakeId("Netflix", two));
    }

    [Fact]
    public void Each_app_has_its_own_profile_folder_under_the_data_folder()
    {
        string data = @"C:\Users\someone\AppData\Local\Maru";
        Assert.Equal(@"C:\Users\someone\AppData\Local\Maru\webapps\netflix", WebAppRules.ProfileFolder(data, "netflix"));
        Assert.Equal(@"C:\Users\someone\AppData\Local\Maru\webapps\youtube", WebAppRules.ProfileFolder(data, "youtube"));
        Assert.NotEqual(WebAppRules.ProfileFolder(data, "plex"), WebAppRules.ProfileFolder(data, "plex-2"));
        Assert.Equal(@"C:\Users\someone\AppData\Local\Maru\webapps\icons\plex.png", WebAppRules.IconFile(data, "plex", "PNG"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"..\..\Windows")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("-x")]
    [InlineData("Netflix")]
    public void An_unsafe_id_never_names_a_folder(string id)
    {
        Assert.False(WebAppRules.IsSafeId(id));
        Assert.Throws<ArgumentException>(() => WebAppRules.ProfileFolder(@"C:\data", id));
    }

    [Theory]
    [InlineData("Netflix", "N")]
    [InlineData("disney+", "D")]
    [InlineData("  9now", "9")]
    [InlineData("★", "?")]
    public void The_monogram_is_the_first_letter_or_digit(string name, string letter) =>
        Assert.Equal(letter, WebAppRules.Monogram(name));

    [Fact]
    public void The_built_in_apps_are_the_six_asked_for_with_https_addresses_and_no_logo_files()
    {
        Assert.Equal(["Netflix", "YouTube", "Disney+", "Prime Video", "Twitch", "Plex"], Builtins.Select(a => a.Name));
        foreach (var app in Builtins)
        {
            Assert.Null(WebAppRules.ValidateUrl(app.Url));
            Assert.True(WebAppRules.IsSafeId(app.Id));
            Assert.Null(app.IconFile); // nothing shipped: the site's own icon is fetched only when asked, else the monogram
            Assert.True(app.BuiltIn);
            Assert.True(AppTileLook.TryParse(app.Tint, out _));
        }
        Assert.Equal("https://www.youtube.com/tv", WebAppCatalog.BuiltIn("youtube")!.Url);
        Assert.True(WebAppCatalog.BuiltIn("youtube")!.WantsTvUserAgent);
        Assert.Single(Builtins, a => a.WantsTvUserAgent);
    }

    [Fact]
    public void Web_app_game_ids_are_told_apart_from_games()
    {
        Assert.Equal("webapp:netflix", WebAppCatalog.BuiltIn("netflix")!.GameId);
        Assert.True(WebAppIds.IsWebApp("webapp:netflix"));
        Assert.False(WebAppIds.IsWebApp("steam:440"));
        Assert.Equal("netflix", WebAppIds.AppId("webapp:netflix"));
        Assert.Null(WebAppIds.AppId("manual:x"));
    }

    // ---- the list in webapps.json ----

    [Fact]
    public void With_no_file_the_list_is_the_built_in_apps_all_on_home()
    {
        var list = new WebAppList(new FakeFileSystem(), @"C:\data\webapps.json");
        var apps = list.Load();
        Assert.Equal(Builtins.Select(a => a.Id), apps.Select(a => a.Id));
        Assert.All(apps, a => Assert.True(a.OnHome));
        Assert.Null(list.Problem);
    }

    [Fact]
    public void Saving_keeps_custom_apps_and_only_the_choices_of_built_in_ones()
    {
        var fs = new FakeFileSystem();
        var list = new WebAppList(fs, @"C:\data\webapps.json");
        var apps = list.Load().Select(a => a.Id == "twitch" ? a with { OnHome = false, Name = "Renamed by hand" } : a).ToList();
        apps.Add(new WebApp { Id = "crunchyroll", Name = "Crunchyroll", Url = "https://www.crunchyroll.com", IconFile = @"C:\data\webapps\icons\crunchyroll.png" });
        list.Save(apps);

        var again = list.Load();
        Assert.False(again.Single(a => a.Id == "twitch").OnHome);
        Assert.Equal("Twitch", again.Single(a => a.Id == "twitch").Name); // a built-in's name comes from Maru
        var mine = again.Last();
        Assert.Equal(("crunchyroll", "Crunchyroll", "https://www.crunchyroll.com", false), (mine.Id, mine.Name, mine.Url, mine.BuiltIn));
        Assert.Equal(@"C:\data\webapps\icons\crunchyroll.png", mine.IconFile);
        Assert.DoesNotContain("twitch.tv", fs.Files[@"C:\data\webapps.json"]); // a built-in's address is not copied into the file
        Assert.Equal(["netflix", "youtube", "disneyplus", "primevideo", "plex"], list.OnHome().Where(a => a.BuiltIn).Select(a => a.Id));
    }

    [Fact]
    public void A_hand_edited_file_never_opens_http_or_an_unsafe_folder()
    {
        var fs = new FakeFileSystem();
        fs.Files[@"C:\data\webapps.json"] = """
            { "custom": [
              { "id": "ok", "name": "Fine", "url": "https://fine.example.com" },
              { "id": "plain", "name": "Plain", "url": "http://plain.example.com" },
              { "id": "..\\..\\Windows", "name": "Escape", "url": "https://x.example.com" },
              { "id": "netflix", "name": "Fake", "url": "https://evil.example.com" },
              { "id": "tinted", "name": "Tinted", "url": "https://t.example.com", "tint": "red" }
            ] }
            """;
        var apps = new WebAppList(fs, @"C:\data\webapps.json").Load();
        Assert.Equal(["ok", "tinted"], apps.Where(a => !a.BuiltIn).Select(a => a.Id));
        Assert.Equal("https://www.netflix.com/browse", apps.Single(a => a.Id == "netflix").Url);
        Assert.Equal("", apps.Single(a => a.Id == "tinted").Tint);
    }

    [Fact]
    public void An_unreadable_file_is_left_alone_and_the_built_in_apps_are_used()
    {
        var fs = new FakeFileSystem();
        fs.Files[@"C:\data\webapps.json"] = "{ not json";
        var list = new WebAppList(fs, @"C:\data\webapps.json");
        Assert.Equal(Builtins.Count, list.Load().Count);
        Assert.NotNull(list.Problem);
        Assert.Empty(fs.Writes);
    }
}
