using Couch.Media.Data;
using Couch.Media.Scanning;
using Couch.Shell.Pages.Media;
using Xunit.Abstractions;

namespace Couch.Tests.Performance;

/// <summary>
/// The films list (DatabaseMediaLibrary.Films) is read on the interface thread whenever the Watch
/// space, Home's film rows or a film's page are built. With versions (2026-11-17) it asked the
/// database for each film's files and each file's play state, one query each, and parsed each
/// version's name again: on the soak's 500 films, going back to Watch from a film's page held the
/// interface thread for 90 to 140 ms. It now reads the files and the play states in one query each,
/// and each version's name is parsed once.
/// </summary>
[Collection(PerformanceCollection.Name)]
public sealed class FilmsListCostTests(ITestOutputHelper output)
{
    private static MediaDatabase Library(int films)
    {
        var db = MediaDatabase.OpenInMemory(Serilog.Core.Logger.None);
        var at = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 1; i <= films; i++)
        {
            long film = db.EnsureFilm($"Film {i:000}", 1950 + i % 75);
            // Every tenth film in two versions (1080p and 2160p), the rest in one.
            int versions = i % 10 == 0 ? 2 : 1;
            for (int v = 0; v < versions; v++)
            {
                string path = $@"D:\films\Film {i:000} ({1950 + i % 75})\Film {i:000} ({1950 + i % 75}) {(v == 0 ? "1080p" : "2160p")}.mkv";
                long file = db.AddFile(new MediaFileInfo(path, 4_000_000_000L + v, at));
                db.LinkFilm(file, film, null);
                if (i % 7 == 0) db.SavePlayState(file, new PlayState(600 + i, 5400, 0, at.AddHours(i)));
            }
        }
        return db;
    }

    [Fact]
    public void The_films_list_of_500_films_is_one_read_not_one_per_film()
    {
        using var db = Library(500);
        var library = new DatabaseMediaLibrary(db);
        var films = library.Films(); // warm: the statements are prepared, the parsers compiled
        Assert.Equal(500, films.Count);
        Assert.Equal(50, films.Count(f => f.HasVersions));
        Assert.Equal(71, films.Count(f => f.FurthestProgress is > 0));

        var clock = ThreadCpu.Start(); // this thread's own work: what else the PC does meanwhile is not counted
        const int Reads = 10;
        for (int k = 0; k < Reads; k++) films = library.Films();
        double ms = clock.Elapsed.TotalMilliseconds / Reads;
        output.WriteLine($"Films() of 500 films: {ms:0.0} ms a read");
        // Measured on the desk PC (in memory, 2026-11-17): 33 ms a read with a query per film and per file
        // and every name parsed again; 10 ms with one read each; 8 ms with the names kept.
        Assert.True(ms < 25, $"Films() took {ms:0.0} ms a read (budget 25 ms, about 4x the desk PC's)");
        // The same answer as the one-film path the film's page uses.
        var one = library.Film(films[9].Id)!;
        Assert.Equal(films[9].Versions.Count, one.Versions.Count);
        Assert.Equal(films[9].State, one.State);
    }

    [Fact]
    public void One_film_on_500_is_not_a_read_of_every_film()
    {
        // Watch's top shelf asks for the film each time focus rests on one (its trailer), and the
        // identify and details pages ask too.
        using var db = Library(500);
        var library = new DatabaseMediaLibrary(db);
        var films = library.Films();
        Assert.Equal(films[42].Title, library.Film(films[42].Id)!.Title); // warm

        var clock = ThreadCpu.Start(); // this thread's own work: what else the PC does meanwhile is not counted
        const int Reads = 50;
        for (int k = 0; k < Reads; k++) Assert.NotNull(library.Film(films[k * 7].Id));
        double ms = clock.Elapsed.TotalMilliseconds / Reads;
        output.WriteLine($"Film(id) on 500 films: {ms:0.00} ms a read");
        // Measured on the desk PC (in memory, 2026-12-08): 4.06 ms a read when every film was read
        // and grouped for each; 0.09 ms with the groups kept while media.db is unchanged.
        Assert.True(ms < 1, $"Film(id) took {ms:0.00} ms a read (budget 1 ms, about 10x the desk PC's)");
    }
}
