using Couch.Core.Support;
using Couch.Media.Playback;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>A film's page says when it would end if played now (setting ShowEndTime).</summary>
public sealed class FilmEndsAtTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private static readonly DateTime Evening = new(2026, 12, 8, 21, 30, 0, DateTimeKind.Local);

    public void Dispose() => _w.Dispose();

    private FilmDetailsViewModel Film()
    {
        var vm = new FilmDetailsViewModel(_w.Library, _w.Library.Films().Single().Id, PlaybackRules.Default);
        vm.Load();
        return vm;
    }

    private static string At(int hour, int minute) => "Ends at " + ClockWords.Time(new DateTime(2026, 12, 8, hour, minute, 0, DateTimeKind.Local));

    [Fact]
    public void A_started_film_ends_from_where_Resume_starts()
    {
        _w.Add(Alien);
        _w.Played(Alien, resume: 1200, duration: 7020, count: 0, when: MediaWorld.Start);
        Assert.Equal(At(23, 7), Film().EndsAt(Evening)); // 5,820 s left: 23:07
    }

    [Fact]
    public void A_film_never_played_ends_a_whole_length_from_now()
    {
        _w.Add(Alien);
        _w.Played(Alien, resume: null, duration: 7020, count: 0, when: MediaWorld.Start);
        Assert.Equal(At(23, 27), Film().EndsAt(Evening)); // 1:57 from 21:30
    }

    /// <summary>the owner, 2026-12-15: the end time should not include the credits.</summary>
    [Theory]
    [InlineData(6600, 23, 20)]  // credits at 1:50
    [InlineData(null, 23, 27)]  // not known: the whole length
    [InlineData(300, 23, 27)]   // opening credits are not the end
    [InlineData(7100, 23, 27)]  // past the end
    public void It_ends_where_its_credits_start_when_that_is_known(int? credits, int hour, int minute)
    {
        _w.Add(Alien);
        _w.Played(Alien, resume: null, duration: 7020, count: 0, when: MediaWorld.Start);
        var vm = Film();
        vm.CreditsStart = credits is { } s ? TimeSpan.FromSeconds(s) : null;
        Assert.Equal(At(hour, minute), vm.EndsAt(Evening));
    }

    [Fact]
    public void Resumed_inside_the_credits_it_ends_with_the_file()
    {
        Assert.Equal(TimeSpan.FromMinutes(7), ClockWords.LeftToWatch(TimeSpan.FromMinutes(117), TimeSpan.FromMinutes(110), TimeSpan.FromMinutes(108)));
    }

    [Fact]
    public void With_no_length_known_it_says_nothing()
    {
        _w.Add(Alien);
        Assert.Null(Film().EndsAt(Evening));
    }
}
