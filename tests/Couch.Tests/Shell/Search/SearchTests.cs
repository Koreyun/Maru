using Couch.Library.Games;
using Couch.Media.Data;
using Couch.Shell.Pages.Search;

namespace Couch.Tests.Shell.Search;

public class SearchTextTests
{
    [Theory]
    [InlineData("Pokémon Legends: Arceus", "pokemon legends arceus")]
    [InlineData("  Spider-Man   2 ", "spider man 2")]
    [InlineData("Ōkami HD", "okami hd")]
    [InlineData("Straße", "strasse")]
    [InlineData("Ratchet & Clank", "ratchet and clank")]
    [InlineData("Søren's Æsir", "soren s aesir")]
    [InlineData("!!!", "")]
    [InlineData(null, "")]
    public void Fold_drops_case_accents_and_punctuation(string? text, string folded) =>
        Assert.Equal(folded, SearchText.Fold(text));
}

public class SearchMatcherTests
{
    private static MatchKind? Kind(string query, string title) => SearchMatcher.Match(query, title)?.Kind;

    [Theory]
    [InlineData("hades", "Hades", MatchKind.Exact)]
    [InlineData("spiderman", "Spider-Man", MatchKind.Exact)]
    [InlineData("had", "Hades II", MatchKind.Prefix)]
    [InlineData("spiderm", "Spider-Man: Miles Morales", MatchKind.Prefix)]
    [InlineData("witcher 3", "The Witcher 3: Wild Hunt", MatchKind.WordsInOrder)]
    [InlineData("wild", "The Witcher 3: Wild Hunt", MatchKind.WordsInOrder)]
    [InlineData("hunt witcher", "The Witcher 3: Wild Hunt", MatchKind.Words)]
    [InlineData("gow", "God of War", MatchKind.Initials)]
    [InlineData("rdr2", "Red Dead Redemption 2", MatchKind.Initials)]
    [InlineData("craft", "Minecraft", MatchKind.Contains)]
    [InlineData("pokemon", "Pokémon Legends: Arceus", MatchKind.Prefix)]
    [InlineData("POKÉ", "pokemon", MatchKind.Prefix)]
    [InlineData("wticher", "The Witcher 3", MatchKind.Typo)]
    [InlineData("halo infinte", "Halo Infinite", MatchKind.Typo)]
    [InlineData("forza horizn", "Forza Horizon 5", MatchKind.Typo)]
    public void Titles_match_by_kind(string query, string title, MatchKind kind) =>
        Assert.Equal(kind, Kind(query, title));

    [Theory]
    [InlineData("zelda", "Hades")]
    [InlineData("hsd", "Hades")]          // three letters: no typos allowed
    [InlineData("witcher 4", "The Witcher 3")]
    [InlineData("x", "Hades")]
    [InlineData("", "Hades")]
    [InlineData("hades", "")]
    [InlineData("craftingx", "Minecraft")]
    public void Unrelated_titles_do_not_match(string query, string title) =>
        Assert.Null(SearchMatcher.Match(query, title));

    [Theory]
    [InlineData(3, 0)]
    [InlineData(4, 1)]
    [InlineData(7, 1)]
    [InlineData(8, 2)]
    public void Longer_words_allow_more_typos(int length, int typos) =>
        Assert.Equal(typos, SearchMatcher.AllowedTypos(length));

    [Theory]
    [InlineData("witcher", "witcher", 0)]
    [InlineData("witch", "witcher", 0)]     // a prefix costs nothing
    [InlineData("wticher", "witcher", 1)]   // two letters swapped
    [InlineData("witcehr", "witcher", 1)]
    [InlineData("witchr", "witcher", 1)]    // one missing
    [InlineData("wiitcher", "witcher", 1)]  // one extra
    [InlineData("wotcher", "witcher", 1)]   // one wrong
    [InlineData("abc", "xyz", 3)]
    public void Prefix_distance_counts_edits(string query, string word, int distance) =>
        Assert.Equal(distance, SearchMatcher.PrefixDistance(query, word));

    [Fact]
    public void Better_kinds_and_fewer_typos_rank_first()
    {
        var exact = SearchMatcher.Match("hades", "Hades")!.Value;
        var prefix = SearchMatcher.Match("hades", "Hades II")!.Value;
        var words = SearchMatcher.Match("hades", "Into the Hades")!.Value;
        Assert.True(exact.CompareTo(prefix) < 0);
        Assert.True(prefix.CompareTo(words) < 0);
        var word = SearchMatcher.Match("witcher", "The Witcher")!.Value;
        var oneTypo = SearchMatcher.Match("wotcher", "Witcher")!.Value;
        Assert.True(word.CompareTo(oneTypo) < 0);
        var one = SearchMatcher.Match("trnasformers", "Transformers")!.Value;
        var two = SearchMatcher.Match("trnasfromers", "Transformers")!.Value;
        Assert.Equal((MatchKind.Typo, 1), (one.Kind, one.Typos));
        Assert.Equal((MatchKind.Typo, 2), (two.Kind, two.Typos));
        Assert.True(one.CompareTo(two) < 0);
    }
}

public class SearchIndexTests
{
    private static readonly SearchItem[] Items =
    [
        new(SearchKind.Game, "steam:1", "Hades", Store: "Steam", Favourite: true, Genres: ["Roguelike"]),
        new(SearchKind.Game, "steam:2", "Hades II", Store: "Steam", Installed: false),
        new(SearchKind.Game, "epic:3", "Hollow Knight", Store: "Epic"),
        new(SearchKind.Game, "xbox:4", "Halo Infinite", Store: "Xbox"),
        new(SearchKind.Game, "gog:5", "The Witcher 3: Wild Hunt", Store: "GOG"),
        new(SearchKind.Film, "film:1", "Hackers", Year: 1995),
        new(SearchKind.Show, "show:1", "House of the Dragon", Year: 2022),
        new(SearchKind.Film, "film:2", "Amélie", Year: 2001),
    ];

    private static List<string> Titles(IEnumerable<SearchResult> r) => [.. r.Select(x => x.Item.Title)];

    [Fact]
    public void Results_are_ranked_by_how_well_they_match()
    {
        var index = new SearchIndex(Items);
        Assert.Equal(["Hades", "Hades II"], Titles(index.Search("hades")));
        var h = Titles(index.Search("h"));
        // All start with h (shorter titles first), then the one with a word starting with h.
        Assert.Equal(["Hades", "Hackers", "Hades II", "Halo Infinite", "Hollow Knight", "House of the Dragon", "The Witcher 3: Wild Hunt"], h);
        Assert.Equal(["Amélie"], Titles(index.Search("amelie")));
        Assert.Equal(["The Witcher 3: Wild Hunt"], Titles(index.Search("wticher")));
    }

    [Fact]
    public void Filters_narrow_the_results()
    {
        var index = new SearchIndex(Items);
        Assert.Equal(["Hades"], Titles(index.Search("ha", new SearchFilter(InstalledOnly: true, Store: "steam"))));
        Assert.Equal(["Hades"], Titles(index.Search("", new SearchFilter(FavouritesOnly: true))));
        Assert.Equal(["Amélie", "Hackers"], Titles(index.Search("", new SearchFilter(Kind: SearchKind.Film))));
        Assert.Equal(["House of the Dragon"], Titles(index.Search("ho", new SearchFilter(Kind: SearchKind.Show))));
        Assert.Equal(["Hades"], Titles(index.Search("", new SearchFilter(Genre: "roguelike"))));
        Assert.Empty(index.Search("hades", new SearchFilter(Kind: SearchKind.Film)));
    }

    [Fact]
    public void An_empty_query_lists_favourites_first_then_by_title()
    {
        var index = new SearchIndex(Items);
        var all = Titles(index.Search("  "));
        Assert.Equal("Hades", all[0]);
        Assert.Equal(Items.Length, all.Count);
        Assert.Equal(3, index.Search("", max: 3).Count);
    }

    [Fact]
    public void Filter_choices_are_only_the_ones_that_find_something()
    {
        var index = new SearchIndex(Items);
        Assert.Equal(["Epic", "GOG", "Steam", "Xbox"], index.Stores);
        Assert.Equal(["Roguelike"], index.Genres);
        Assert.Equal([SearchKind.Game, SearchKind.Film, SearchKind.Show], index.Kinds);
        Assert.True(index.HasFavourites);
        Assert.True(index.HasNotInstalled);
        var none = new SearchIndex([]);
        Assert.Empty(none.Stores);
        Assert.Empty(none.Genres);
        Assert.False(none.HasFavourites);
    }

    [Fact]
    public void Sources_turn_games_and_media_into_items()
    {
        // A picture is only offered when its file is there; this test's own assembly stands in for one.
        string header = typeof(SearchIndexTests).Assembly.Location;
        var game = new Game
        {
            Id = "gog:9", Store = GameStore.Gog, StoreId = "9", Name = "Disco Elysium", Installed = false, Favourite = true,
            Artwork = new GameArtwork(Cover: "c.jpg", Header: header),
        };
        var item = SearchSources.Game(game);
        Assert.Equal("GOG", item.Store);
        Assert.Equal(header, item.Art);
        Assert.False(item.Installed);
        Assert.True(item.Favourite);
        Assert.Equal("GOG · not installed", item.Subtitle);

        var film = SearchSources.Film(new Film(3, "Arrival", 2016, null, null, "p.jpg", null, null, DateTime.UtcNow));
        Assert.Equal(("film:3", "p.jpg", "Film · 2016"), (film.Id, film.Art, film.Subtitle));
        var show = SearchSources.Show(new Show(4, "Severance", null, null, null, null, "f.jpg", null, DateTime.UtcNow));
        Assert.Equal(("show:4", "f.jpg", "Show"), (show.Id, show.Art, show.Subtitle));
    }
}
