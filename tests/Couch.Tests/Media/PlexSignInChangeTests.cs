using System.Text.Json;
using Couch.Media.Plex;
using Couch.Shell.Pages.Plex;
using Couch.Tests.Library;

namespace Couch.Tests.Media;

/// <summary>
/// The Plex findings of the outside review of rc.44 (GPT, 2026-12-13): another sign-in on the
/// same server kept the last one's films and token, and the ids under Continue's history changed
/// with the order the films were read.
/// </summary>
public class PlexSignInChangeTests
{
    private static PlexServer Server(string token = "server-token") =>
        WithToken(PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement)[0], token);

    private static PlexServer WithToken(PlexServer s, string token) => new(s.Name, s.MachineId, s.Owned, s.OwnerName, token, s.Connections);

    private static PlexAccount Account() =>
        new(new MemoryKeys(), new HttpClient(new RecordedHttp()), "1.0", a => a(), Serilog.Core.Logger.None);

    // ---- ids ----

    [Fact]
    public void A_films_id_comes_from_its_server_and_key_alone_so_it_is_the_same_on_every_start()
    {
        var (library, _) = PlexLibraryTests.Loaded();
        var film = Assert.Single(library.Films());
        var episode = library.Shows()[0].Seasons[0].Episodes[0];

        // Worked out from the names alone, so no other film read first, this start or the next, can take it.
        Assert.Equal(PlexLibrary.StableId("machine-1|item|101"), film.Id);
        Assert.Equal(PlexLibrary.StableId("machine-1|item|301"), episode.Id);
        Assert.True(film.Id < 0);
        Assert.NotEqual(PlexLibrary.StableId("machine-1|item|102"), film.Id);
        Assert.NotEqual(PlexLibrary.StableId("machine-2|item|101"), film.Id);
        Assert.True(PlexLibrary.StableId("x") > -(1L << 53)); // exact as a double too
    }

    // ---- another sign-in ----

    [Fact]
    public void Last_times_list_is_not_shown_to_another_sign_in_on_the_same_server()
    {
        string file = Path.Combine(Path.GetTempPath(), "maru-plex-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            PlexLibraryTests.Loaded(file);
            Assert.DoesNotContain("server-token", File.ReadAllText(file));

            var someoneElse = new PlexLibrary(Account(), Server("another-accounts-token"), Serilog.Core.Logger.None, snapshotFile: file);
            Assert.False(someoneElse.Restore());
            Assert.False(someoneElse.HasData);

            var same = new PlexLibrary(Account(), Server(), Serilog.Core.Logger.None, snapshotFile: file);
            Assert.True(same.Restore());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Another_sign_in_on_the_same_server_gets_a_library_of_its_own_and_signing_out_lets_them_all_go()
    {
        var keeper = new PlexLibraryKeeper();
        var dropped = new List<string>();
        keeper.Dropped += dropped.Add;
        var account = Account();
        PlexLibrary Make(PlexServer s) => new(account, s, Serilog.Core.Logger.None);

        var first = keeper.Get(Server(), () => Make(Server()), Serilog.Core.Logger.None);
        Assert.Same(first, keeper.Get(Server(), () => Make(Server()), Serilog.Core.Logger.None));

        var other = keeper.Get(Server("another-accounts-token"), () => Make(Server("another-accounts-token")), Serilog.Core.Logger.None);
        Assert.NotSame(first, other);
        Assert.Equal("another-accounts-token", other.Server.AccessToken);
        Assert.Contains(PlayerToken(other), other.PlayerHeaders());
        Assert.Equal(["machine-1"], dropped);

        // The servers plex.tv lists now keep theirs; signed out, none is kept.
        Assert.Equal(0, keeper.KeepOnly([Server("another-accounts-token")], Serilog.Core.Logger.None));
        Assert.Equal(1, keeper.KeepOnly([], Serilog.Core.Logger.None));
        Assert.Empty(keeper.All);
        Assert.Null(keeper.Find("machine-1"));
    }

    private static string PlayerToken(PlexLibrary l) => "X-Plex-Token: " + l.Server.AccessToken;

    private sealed class MemoryKeys : Couch.Core.Secrets.IApiKeys
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }
}
