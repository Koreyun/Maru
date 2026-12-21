using Couch.Media.Browse;
using Couch.Media.Data;
using Couch.Media.Playback;

namespace Couch.Tests.Media;

/// <summary>
/// Round three of 2026-12-09's features: Shuffle a show
/// (ShuffleEpisodes) and Hide spoilers (Spoilers), the pure rules.
/// </summary>
public class ShuffleEpisodesTests
{
    private static EpisodeState E(int season, int number, long? file) => new(season, number, file, PlayState.None);

    private static readonly EpisodeState[] Show =
    [
        E(1, 1, 11), E(1, 2, 12), E(1, 3, 13), E(2, 1, 21), E(2, 2, null), // one without a file
        E(0, 1, 91), // a special
    ];

    [Fact]
    public void Every_episode_with_a_file_plays_once_before_any_plays_again()
    {
        var random = new Random(7);
        var played = new List<long>();
        for (int i = 0; i < 4; i++)
        {
            var next = ShuffleEpisodes.Pick(Show, played, random)!;
            Assert.DoesNotContain(next.FileId!.Value, played);
            played = [.. ShuffleEpisodes.After(played, next.FileId.Value)];
        }
        Assert.Equal([11L, 12, 13, 21], played.Order());
    }

    [Fact]
    public void Specials_and_episodes_without_a_file_are_never_picked()
    {
        var random = new Random(1);
        for (int i = 0; i < 200; i++)
        {
            var e = ShuffleEpisodes.Pick(Show, [], random)!;
            Assert.NotNull(e.FileId);
            Assert.False(e.IsSpecial);
        }
    }

    [Fact]
    public void A_new_round_starts_after_everything_played_but_not_with_the_one_just_played()
    {
        long[] all = [12, 21, 11, 13]; // 13 played last
        for (int seed = 0; seed < 50; seed++)
        {
            var next = ShuffleEpisodes.Pick(Show, all, new Random(seed))!;
            Assert.NotEqual(13, next.FileId);
            // The round starts over from it alone.
            Assert.Equal([next.FileId!.Value], ShuffleEpisodes.After(all, next.FileId.Value));
        }
    }

    [Fact]
    public void The_order_is_random_not_the_show_order()
    {
        var firsts = Enumerable.Range(0, 100).Select(seed => ShuffleEpisodes.Pick(Show, [], new Random(seed))!.FileId).Distinct().Count();
        Assert.Equal(4, firsts); // every one of the four can come first
    }

    [Fact]
    public void A_multi_episode_file_is_one_play_and_a_show_with_no_file_has_nothing()
    {
        EpisodeState[] doubled = [E(1, 1, 5), E(1, 2, 5), E(1, 3, 6)];
        var first = ShuffleEpisodes.Pick(doubled, [], new Random(3))!;
        var second = ShuffleEpisodes.Pick(doubled, [first.FileId!.Value], new Random(3))!;
        Assert.NotEqual(first.FileId, second.FileId);
        Assert.Null(ShuffleEpisodes.Pick([E(1, 1, null)], [], new Random(1)));
        // One file only: a new round can only be that one again.
        Assert.Equal(6, ShuffleEpisodes.Pick([E(1, 1, 6)], [6], new Random(1))!.FileId);
    }

    // ---- Hide spoilers ----

    [Fact]
    public void Spoilers_are_hidden_only_with_the_setting_and_only_for_episodes_not_watched_or_started()
    {
        var fresh = PlayState.None;
        var started = new PlayState(600, 2600, 0, DateTime.UtcNow);
        var watched = new PlayState(null, 2600, 1, DateTime.UtcNow);
        var rewatching = new PlayState(300, 2600, 1, DateTime.UtcNow);
        Assert.False(Spoilers.Hidden(false, fresh));
        Assert.True(Spoilers.Hidden(true, fresh));
        Assert.False(Spoilers.Hidden(true, started));
        Assert.False(Spoilers.Hidden(true, watched));
        Assert.False(Spoilers.Hidden(true, rewatching));
    }

    [Fact]
    public void Both_settings_are_off_by_default()
    {
        var s = new Couch.Core.Settings.CouchSettings();
        Assert.False(s.HideSpoilers);
        Assert.False(s.ShuffleShows);
    }
}
