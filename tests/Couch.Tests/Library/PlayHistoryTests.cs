using Couch.Library.Data;
using Couch.Library.Games;

namespace Couch.Tests.Library;

/// <summary>
/// The play stats read every game session the exit tracker recorded (library.db's plays); games
/// need nothing new stored, and the schema version stays where it is.
/// </summary>
public sealed class PlayHistoryTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Steam(string id, string name) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    [Fact]
    public void Every_session_of_every_game_oldest_first_without_a_schema_change()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        int version = lib.SchemaVersion;
        var hades = Steam("1", "Hades II");
        var tunic = Steam("2", "Tunic");
        lib.Save(hades);
        lib.Save(tunic);
        lib.RecordPlay(hades.Id, Now.AddDays(-1), TimeSpan.FromMinutes(90));
        lib.RecordPlay(tunic.Id, Now.AddDays(-3), TimeSpan.FromMinutes(30));
        lib.RecordPlay(hades.Id, Now, TimeSpan.FromMinutes(20));

        var all = ((IPlayHistory)lib).AllSessions();
        Assert.Equal([tunic.Id, hades.Id, hades.Id], all.Select(s => s.GameId));
        Assert.Equal(TimeSpan.FromMinutes(90), all[1].Duration);
        Assert.Equal(Now, all[2].StartedUtc);
        Assert.Equal(version, lib.SchemaVersion);
    }

    [Fact]
    public void The_shells_in_memory_library_has_them_too()
    {
        var hades = Steam("1", "Hades II");
        var lib = new Couch.Shell.Pages.Games.InMemoryGameLibrary([hades]);
        lib.RecordPlay(hades.Id, Now, TimeSpan.FromMinutes(20));
        lib.RecordPlay(hades.Id, Now.AddDays(-2), TimeSpan.FromMinutes(40));
        Assert.Equal([Now.AddDays(-2), Now], ((IPlayHistory)lib).AllSessions().Select(s => s.StartedUtc));
    }
}
