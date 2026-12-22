using Couch.Media.Metadata;
using Couch.Shell.Pages.Media;
using Serilog.Core;

namespace Couch.Tests.Shell.Media;

public sealed class CoverKeeperTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-keeper-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _asked = [];

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private ArtworkLoader Loader(TmdbArtworkCache disk, Func<bool>? there = null) => new(Logger.None, diskCache: disk)
    {
        Fetch = ("plex-art://", (source, _) => { lock (_asked) _asked.Add(source); return Task.FromResult(there?.Invoke() == false ? null : new byte[100]); }),
    };

    private static string Poster(int i) => $"plex-art://server/poster/{i}";

    [Fact]
    public async Task Each_poster_is_fetched_once_and_kept()
    {
        var disk = new TmdbArtworkCache(_dir, Logger.None);
        disk.Put(Poster(3), new byte[50]);
        var keeper = new CoverKeeper(Loader(disk), () => [.. Enumerable.Range(0, 20).Select(Poster), null, Poster(1), @"D:\Films\poster.jpg"], () => null, Logger.None) { LookEvery = TimeSpan.Zero };
        await keeper.Look();
        await keeper.Look();
        Assert.Equal(19, _asked.Count);
        Assert.All(Enumerable.Range(0, 20), i => Assert.True(disk.Has(Poster(i))));
    }

    [Fact]
    public async Task Nothing_is_fetched_while_a_film_is_on()
    {
        bool film = true;
        int looks = 0;
        var keeper = new CoverKeeper(Loader(new TmdbArtworkCache(_dir, Logger.None)), () => [.. Enumerable.Range(0, 5).Select(Poster)], () =>
        {
            if (++looks == 5) { lock (_asked) Assert.Empty(_asked); film = false; }
            return film ? "a film is on" : null;
        }, Logger.None) { LookEvery = TimeSpan.FromMilliseconds(1) };
        await keeper.Look();
        Assert.Equal(5, _asked.Count);
        Assert.True(looks >= 5);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_is_left_alone()
    {
        var keeper = new CoverKeeper(Loader(new TmdbArtworkCache(_dir, Logger.None), () => false), () => [.. Enumerable.Range(0, 500).Select(Poster)], () => null, Logger.None) { LookEvery = TimeSpan.Zero };
        await keeper.Look();
        Assert.Equal(9, _asked.Count);
    }
}
