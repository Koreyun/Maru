using Couch.Shell.Pages.Settings;

namespace Couch.Tests.Shell.Settings;

public class AboutTests
{
    [Fact]
    public void The_notice_file_lists_shipped_components_with_version_and_licence()
    {
        var lines = AboutInfo.ParseNotice("""
            # Third-party notices
            Intro text.
            # Programs and libraries shipped with Couch
            ## Avalonia
            - Version: 12.1.6
            - Licence: MIT
            - Source: https://github.com/AvaloniaUI/Avalonia
            ## Inter (typeface)
            - Licence: OFL-1.1
            # Code ported or studied
            ## Kodi
            - Licence: GPL-2.0-or-later
            """);
        Assert.Equal(["Avalonia 12.1.6 · MIT", "Inter (typeface) · OFL-1.1"], lines);
    }

    [Fact]
    public void The_repositorys_notice_file_is_found_and_read()
    {
        var lines = AboutInfo.ReadNotice();
        Assert.NotNull(lines);
        Assert.Contains(lines, l => l.StartsWith("Avalonia", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("System.Security.Cryptography.ProtectedData", StringComparison.Ordinal));
    }

    [Fact]
    public void About_shows_the_version_the_licence_and_a_licences_part_listing_every_shipped_notice()
    {
        var notice = AboutInfo.ReadNotice();
        Assert.NotNull(notice);
        var sections = AboutInfo.Sections("1.0.0-rc.1", notice);
        Assert.Equal("Version 1.0.0-rc.1", sections[0].Summary);
        Assert.Contains(sections, s => s.Summary == "GPL-3.0-or-later");
        var licences = Assert.Single(sections, s => s.Title == AboutInfo.LicencesTitle);
        Assert.Equal($"{notice.Count} components", licences.Summary);
        foreach (var line in notice) Assert.Contains(line, licences.Paragraphs);
        foreach (var name in new[] { "Avalonia", "Velopack", "Velopack Update.exe", "Serilog", "Microsoft.Data.Sqlite", "SQLite", "SkiaSharp", "HarfBuzzSharp", "Inter", "mpv" })
            Assert.Contains(licences.Paragraphs, p => p.StartsWith(name, StringComparison.Ordinal));
        Assert.Contains(licences.Paragraphs, p => p.Contains("LICENSE.txt") && p.Contains("licenses folder"));
    }

    [Fact]
    public void Every_required_credit_is_on_the_screen()
    {
        var text = string.Join("\n", AboutInfo.Sections("1.2.3", null).SelectMany(s => s.Paragraphs.Append(s.Summary)));
        Assert.Contains("This product uses the TMDB API but is not endorsed or certified by TMDB.", text);
        Assert.Contains("Information courtesy of IMDb (https://www.imdb.com). Used with permission.", text);
        Assert.Contains("GPL-3.0-or-later", text);
        Assert.Contains("SteamGridDB", text);
        Assert.Contains("IGDB", text);
        Assert.Contains("Twitch", text);
        Assert.Contains("Playnite", text);
        Assert.Contains("MIT", text);
        Assert.Contains("Kodi", text);
        Assert.Contains("SIL Open Font License", text);
        Assert.Contains("Maru 1.2.3", text); // the display name (Couch.Core.Brand)
        Assert.Contains("Velopack", text); // the built-in list when there is no notice file
    }
}
