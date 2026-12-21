using Couch.Media.Scanning;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// Bug hunt item C: a subfolder the walk skips (access denied, a junction to a disk that is off)
/// must not count its films as removed, or their watched state and resume points are deleted.
/// </summary>
public class MediaScannerHiddenFolderTests
{
    private readonly FakeMediaFileSystem _fs = new();
    private readonly List<string> _log = [];
    private MediaScanner Scanner() => new(_fs, ListSink.Logger(_log));

    private List<KnownFile> KnownNow() => [.. _fs.Files.Values.Select(f => new KnownFile(f.Path, f.Size, f.LastWriteUtc))];

    [Fact]
    public void Films_in_a_folder_that_cannot_be_listed_are_kept()
    {
        _fs.Add(@"D:\Films\Heat (1995)\Heat.mkv").Add(@"D:\Films\Archive\Alien (1979)\Alien.mkv").Add(@"D:\Films\Archive\Big.mkv");
        var known = KnownNow();
        _fs.Unlistable.Add(@"D:\Films\Archive");   // a junction to a USB disk that is off

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.Empty(r.Removed);
        Assert.Equal(1, r.Unchanged);
        Assert.Contains(_log, l => l.Contains("2 not seen but kept"));
    }

    [Fact]
    public void A_film_folder_deleted_for_real_is_still_removed()
    {
        _fs.Add(@"D:\Films\Heat (1995)\Heat.mkv").Add(@"D:\Films\Alien (1979)\Alien.mkv");
        var known = KnownNow();
        _fs.Files.Remove(@"D:\Films\Alien (1979)\Alien.mkv");

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.Equal([@"D:\Films\Alien (1979)\Alien.mkv"], r.Removed);
    }

    [Fact]
    public void A_film_deleted_beside_a_folder_that_cannot_be_listed_is_still_removed()
    {
        _fs.Add(@"D:\Films\Heat.mkv").Add(@"D:\Films\Gone.mkv").Add(@"D:\Films\Locked\Alien.mkv");
        var known = KnownNow();
        _fs.Files.Remove(@"D:\Films\Gone.mkv");
        _fs.Unlistable.Add(@"D:\Films\Locked");

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.Equal([@"D:\Films\Gone.mkv"], r.Removed);
    }

    [Fact]
    public void When_the_folder_can_be_listed_again_its_films_are_unchanged()
    {
        _fs.Add(@"D:\Films\Archive\Alien.mkv").Add(@"D:\Films\Heat.mkv");
        var known = KnownNow();
        _fs.Unlistable.Add(@"D:\Films\Archive");
        Assert.Empty(Scanner().Scan([@"D:\Films"], known).Removed);

        _fs.Unlistable.Clear();
        var r = Scanner().Scan([@"D:\Films"], known);
        Assert.Empty(r.Removed);
        Assert.Empty(r.Added);
        Assert.Equal(2, r.Unchanged);
    }
}
