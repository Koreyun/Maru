using Couch.Media.Data;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Media;

/// <summary>
/// MediaDatabase.ChangeStamp: what keeps a reader's copy of the films honest (the film groups in
/// DatabaseMediaLibrary, Search's index). It must move with every write, whoever made it, and
/// stay put while only reads happen.
/// </summary>
public sealed class MediaChangeStampTests
{
    [Fact]
    public void Reads_leave_the_stamp_and_a_write_moves_it()
    {
        using var db = MediaDatabase.OpenInMemory(Serilog.Core.Logger.None);
        long alien = db.EnsureFilm("Alien", 1979);
        var before = db.ChangeStamp();
        _ = db.Films();
        _ = db.Shows();
        Assert.Equal(before, db.ChangeStamp());

        db.SetFilmDetails(alien, new MediaDetails(Overview: "In space."));
        var after = db.ChangeStamp();
        Assert.NotEqual(before, after);
        db.EnsureFilm("Heat", 1995);
        Assert.NotEqual(after, db.ChangeStamp());
    }

    [Fact]
    public void A_write_through_another_connection_moves_the_stamp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "media.db");
        Directory.CreateDirectory(dir);
        try
        {
            using var shell = MediaDatabase.Open(path, Serilog.Core.Logger.None);
            using var scanner = MediaDatabase.Open(path, Serilog.Core.Logger.None);
            shell.EnsureFilm("Alien", 1979);
            var before = shell.ChangeStamp();

            scanner.EnsureFilm("Heat", 1995);

            Assert.NotEqual(before, shell.ChangeStamp());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void One_film_follows_the_library_after_it_changes()
    {
        using var db = MediaDatabase.OpenInMemory(Serilog.Core.Logger.None);
        long alien = db.EnsureFilm("Alien", 1979);
        var library = new DatabaseMediaLibrary(db);
        Assert.Equal("Alien", library.Film(alien)!.Title);
        Assert.Null(library.Film(alien)!.Overview);

        db.SetFilmDetails(alien, new MediaDetails(Overview: "In space."));
        long heat = db.EnsureFilm("Heat", 1995);

        Assert.Equal("In space.", library.Film(alien)!.Overview);
        Assert.Equal("Heat", library.Film(heat)!.Title);
        Assert.Equal(2, library.Films().Count);
        Assert.Null(library.Film(heat + 100));
    }
}
