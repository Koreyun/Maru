using Couch.Core.Audio;
using Couch.Tests.Fakes;

namespace Couch.Tests.Audio;

/// <summary>The music pause's list on disk (music-paused.json): what survives an agent restart, and nothing more.</summary>
public class MusicPauseStoreTests
{
    private readonly FakeFileSystem _files = new();
    private const string Path = @"C:\data\music-paused.json";

    [Fact]
    public void What_is_saved_reads_back_and_clearing_leaves_nothing()
    {
        var store = new FileMusicPauseStore(_files, Path);
        Assert.Null(store.Load()); // nothing saved yet
        var at = new DateTime(2026, 11, 20, 3, 0, 0, DateTimeKind.Utc);
        store.Save(new SavedMusicPause(638_000_000_000_000_000, at, new Dictionary<string, long> { ["Spotify.exe"] = 2, ["Chrome"] = 0 }));

        var back = new FileMusicPauseStore(_files, Path).Load(); // a new agent reads it
        Assert.NotNull(back);
        Assert.Equal(638_000_000_000_000_000, back.SessionTicks);
        Assert.Equal(at, back.SavedUtc);
        Assert.Equal(2, back.Paused["Spotify.exe"]);
        Assert.Equal(0, back.Paused["Chrome"]);

        store.Clear();
        Assert.False(_files.FileExists(Path));
        Assert.Null(store.Load());
        store.Clear(); // clearing twice is fine
    }

    [Fact]
    public async Task An_unreadable_list_is_dropped_and_never_plays_anything()
    {
        _files.WriteAllText(Path, "{ not json");
        var sessions = new List<string>();
        var log = new List<string>();
        // Spotify sits paused, so a list read as "Maru paused Spotify" would play it: only "no saved pause" plays nothing.
        var music = new MusicPause(new PausedSpotify(sessions), () => true, live: true, ListSink.Logger(log),
            store: new FileMusicPauseStore(_files, Path), sessionTicks: () => 1);
        music.Restore(inCouch: false, couchSessionTicks: 1);
        await music.Idle;
        Assert.Empty(sessions);
        Assert.False(_files.FileExists(Path)); // dropped, so it can't come back later
        Assert.Contains(log, l => l.Contains("unreadable"));
    }

    [Fact]
    public async Task The_same_paused_Spotify_plays_again_from_a_readable_list()
    {
        // The control for the test above: with a list it can read, the same fake is played again.
        new FileMusicPauseStore(_files, Path).Save(new SavedMusicPause(1, DateTime.UtcNow, new Dictionary<string, long> { ["Spotify.exe"] = 0 }));
        var sessions = new List<string>();
        var music = new MusicPause(new PausedSpotify(sessions), () => true, live: true, ListSink.Logger([]),
            store: new FileMusicPauseStore(_files, Path), sessionTicks: () => 1);
        music.Restore(inCouch: false, couchSessionTicks: 1);
        await music.Idle;
        Assert.Equal(["play Spotify.exe"], sessions);
    }

    private sealed class PausedSpotify(List<string> calls) : IMediaSessions
    {
        public Task<IReadOnlyList<MediaSessionInfo>> ListAsync() => Task.FromResult<IReadOnlyList<MediaSessionInfo>>([new("Spotify.exe", Playing: false)]);
        public Task<bool> PauseAsync(string id) { calls.Add("pause " + id); return Task.FromResult(false); }
        public Task<bool> PlayAsync(string id) { calls.Add("play " + id); return Task.FromResult(false); }
    }
}
