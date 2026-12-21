using Couch.Media.Data;
using Couch.Media.Versions;

namespace Couch.Tests.Media;

/// <summary>Several versions of one film as one tile (FEATURE-RESEARCH item 34): grouping, splitting, the preferred version and what a name says.</summary>
public class FilmVersionsTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);

    private static MediaFile File(long id, string path, int? part = null, long size = 1_000_000_000) =>
        new(id, path, size, Now, 1, part, Now);

    [Theory]
    [InlineData(@"D:\Films\Alien (1979)\Alien.1979.2160p.UHD.BluRay.HDR10.x265.mkv", "4K", "HDR10", null)]
    [InlineData(@"D:\Films\Alien (1979)\Alien.1979.1080p.BluRay.x264.mkv", "1080p", null, null)]
    [InlineData(@"D:\Films\Alien (1979)\Alien (1979) {edition-Director's Cut}.mkv", null, null, "Director's cut")]
    [InlineData(@"D:\Films\Aliens (1986)\Aliens.1986.Extended.Edition.720p.mkv", "720p", null, "Extended edition")]
    [InlineData(@"D:\Films\Blade Runner (1982) Final Cut\Blade Runner (1982) 4K DV.mkv", "4K", "Dolby Vision", "Final cut")]
    [InlineData(@"D:\Films\Dune (2021)\Dune.2021.2160p.HDR10+.mkv", "4K", "HDR10+", null)]
    [InlineData(@"D:\Films\Dune (2021)\Dune.2021.Theatrical.576p.mkv", "SD", null, "Theatrical cut")]
    [InlineData(@"D:\Films\Heat (1995)\Heat (1995).mkv", null, null, null)]
    [InlineData(@"D:\Films\Heat (1995)\Heat (1995) {edition-Fan restoration}.mkv", null, null, "Fan restoration")]
    [InlineData(@"D:\Films\Dune (2021)\Dune.2021.1080p.UHD.BluRay.DDP5.1.HDR.x265-GRP.mkv", "1080p", "HDR", null)] // made from a 4K disc
    [InlineData(@"D:\Films\Heat (1995)\Heat.1995.4K.Remaster.1080p.mkv", "1080p", null, null)]
    [InlineData(@"D:\Films\Uncut Gems (2019)\Uncut Gems (2019).mkv", null, null, null)] // the title's own words
    [InlineData(@"D:\Films\Final Cut (2022)\Final.Cut.2022.1080p.mkv", "1080p", null, null)]
    [InlineData(@"D:\Films\Alien (1979)\Alien (1979) Director's Cut.mkv", null, null, "Director's cut")]
    [InlineData(@"D:\Films\Blade Runner (1982)\Final Cut.mkv", null, null, "Final cut")]
    [InlineData(@"D:\Films\Blade Runner (1982)\Director's Cut\Blade Runner (1982).mkv", null, null, "Director's cut")]
    public void A_file_name_says_its_resolution_hdr_and_edition(string path, string? resolution, string? hdr, string? edition)
    {
        var info = FilmVersions.Parse(path, 5_000_000_000);
        Assert.Equal(resolution, info.Resolution);
        Assert.Equal(hdr, info.Hdr);
        Assert.Equal(edition, info.Edition);
    }

    [Fact]
    public void Words_inside_other_words_are_not_taken_for_a_version()
    {
        // "dv" in "Dvorak", "hdr" in "Shdr", "uncut" in "Uncutting", 4k in "4kids".
        var info = FilmVersions.Parse(@"D:\Films\Dvorak Shdr Uncutting 4kids (2001).mkv", 1);
        Assert.Equal(VersionInfo.Unknown with { Size = 1 }, info);
    }

    [Fact]
    public void The_label_puts_the_known_parts_in_one_line_and_the_size_reads_plainly()
    {
        Assert.Equal("4K · Dolby Vision · Extended edition", new VersionInfo(2160, "Dolby Vision", "Extended edition", 0).Label);
        Assert.Null(VersionInfo.Unknown.Label);
        Assert.Equal("58.2 GB", FilmVersions.Size((long)(58.2 * 1024 * 1024 * 1024)));
        Assert.Equal("700 MB", FilmVersions.Size(700L * 1024 * 1024));
        Assert.Equal("120 GB", FilmVersions.Size(120L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void Parts_of_a_stacked_film_are_one_version_and_other_files_are_versions_of_their_own()
    {
        var files = new[]
        {
            File(1, @"D:\Films\Alien\Alien.1979.cd2.mkv", part: 2),
            File(2, @"D:\Films\Alien\Alien.1979.cd1.mkv", part: 1),
            File(3, @"D:\Films\Alien\Alien.1979.2160p.mkv"),
            File(4, @"D:\Films\Alien 4K\Alien.1979.Directors.Cut.mkv"),
        };
        var versions = FilmVersions.Split(files);
        Assert.Equal(3, versions.Count);
        var stack = versions.Single(v => v.Count == 2);
        Assert.Equal([2L, 1L], stack.Select(f => f.Id)); // part 1 first
        Assert.Contains(versions, v => v is [{ Id: 3 }]);
        Assert.Contains(versions, v => v is [{ Id: 4 }]);
    }

    private sealed record Row(long Id, string Title, int? Year, int? Tmdb);

    private static IReadOnlyList<IReadOnlyList<long>> Groups(params Row[] rows) =>
        [.. FilmVersions.Group(rows, r => r.Tmdb, r => r.Title, r => r.Year).Select(g => (IReadOnlyList<long>)g.Select(r => r.Id).ToList())];

    [Fact]
    public void Rows_with_the_same_tmdb_id_are_one_film_whatever_their_names()
    {
        var groups = Groups(new(1, "Blade Runner", 1982, 78), new(2, "Blade Runner The Final Cut", 2007, 78), new(3, "Alien", 1979, 348));
        Assert.Equal([[1L, 2L], [3L]], groups);
    }

    [Fact]
    public void Rows_with_the_same_title_and_year_are_one_film_edition_words_aside()
    {
        Assert.Equal([[1L, 2L, 3L]], Groups(new(1, "Aliens", 1986, null), new(2, "Aliens Extended Edition", 1986, null), new(3, "Aliens - Director's Cut", 1986, 679)));
        // Another year, or another title, is another film.
        Assert.Equal([[1L], [2L], [3L]], Groups(new(1, "Dune", 1984, null), new(2, "Dune", 2021, null), new(3, "Dune Part Two", 2024, null)));
        // Edition words count only at the end: "Uncut Gems" is its own title.
        Assert.Equal("uncut gems", FilmVersions.TitleKey("Uncut Gems"));
        Assert.Equal("blade runner", FilmVersions.TitleKey("Blade.Runner {edition-Final Cut}"));
        Assert.Equal("amelie", FilmVersions.TitleKey("Amélie Extended"));
    }

    [Fact]
    public void Two_tmdb_ids_are_never_one_film_even_with_the_same_name()
    {
        // A remake in the same year under one name is rare, but two ids is the stronger fact.
        Assert.Equal([[1L, 3L], [2L]], Groups(new(1, "The Thing", 1982, 1091), new(2, "The Thing Extended", 1982, 9999), new(3, "The Thing", 1982, null)));
    }

    private sealed record V(VersionInfo Info, DateTime? Played);

    [Fact]
    public void A_plays_the_version_played_last_else_the_highest_resolution()
    {
        var hd = new V(new VersionInfo(1080, null, null, 10), null);
        var uhd = new V(new VersionInfo(2160, null, null, 50), null);
        var uhdHdr = new V(new VersionInfo(2160, "HDR10", null, 40), null);
        Assert.Equal(2, FilmVersions.Preferred([hd, uhd, uhdHdr], v => v.Info, v => v.Played));
        Assert.Equal(1, FilmVersions.Preferred([hd, uhd], v => v.Info, v => v.Played));
        // Played the 1080p last: that one, even though a 4K is there.
        Assert.Equal(0, FilmVersions.Preferred([hd with { Played = Now }, uhd with { Played = Now.AddDays(-3) }], v => v.Info, v => v.Played));
        Assert.Equal(-1, FilmVersions.Preferred(Array.Empty<V>(), v => v.Info, v => v.Played));
        // Nothing known: the larger file.
        Assert.Equal(1, FilmVersions.Preferred([new V(VersionInfo.Unknown with { Size = 1 }, null), new V(VersionInfo.Unknown with { Size = 2 }, null)], v => v.Info, v => v.Played));
    }
}
