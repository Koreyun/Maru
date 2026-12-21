using Couch.Media.Scanning;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

public class MediaScannerTests
{
    private readonly FakeMediaFileSystem _fs = new();
    private readonly List<string> _log = [];
    private MediaScanner Scanner() => new(_fs, ListSink.Logger(_log));

    private static KnownFile Known(MediaFileInfo f) => new(f.Path, f.Size, f.LastWriteUtc);

    [Fact]
    public void First_scan_finds_video_files_recursively_and_skips_everything_else()
    {
        _fs.Add(@"D:\Films\Alien (1979)\Alien (1979).mkv")
           .Add(@"D:\Films\Alien (1979)\Alien (1979).srt")
           .Add(@"D:\Films\Alien (1979)\poster.jpg")
           .Add(@"D:\Films\Heat.1995.1080p.BluRay.x264.MP4")
           .Add(@"D:\Shows\Severance\Season 1\Severance S01E01.mkv");

        var r = Scanner().Scan([@"D:\Films\", @"D:\Shows"], []);

        Assert.Equal(3, r.Added.Count);
        Assert.Empty(r.Changed);
        Assert.Empty(r.Removed);
        Assert.True(r.HasChanges);
        Assert.Contains(_log, l => l.Contains("3 new, 0 changed, 0 removed, 0 unchanged"));
    }

    [Fact]
    public void Rescan_reports_new_changed_and_removed_by_path_size_and_time()
    {
        _fs.Add(@"D:\Films\A.mkv").Add(@"D:\Films\B.mkv").Add(@"D:\Films\C.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();

        _fs.Add(@"D:\Films\B.mkv", size: 2_000_000);                               // re-encoded
        _fs.Add(@"D:\Films\C.mkv", written: FakeMediaFileSystem.T0.AddHours(1));   // replaced
        _fs.Files.Remove(@"D:\Films\A.mkv");
        _fs.Add(@"D:\Films\D.mkv");

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.Equal([@"D:\Films\D.mkv"], r.Added.Select(f => f.Path));
        Assert.Equal([@"D:\Films\B.mkv", @"D:\Films\C.mkv"], r.Changed.Select(f => f.Path).Order());
        Assert.Equal([@"D:\Films\A.mkv"], r.Removed);
        Assert.Equal(0, r.Unchanged);
    }

    [Fact]
    public void Another_disk_given_the_same_letter_does_not_wipe_the_library()
    {
        _fs.Add(@"E:\Alien (1979)\Alien (1979).mkv").Add(@"E:\Heat (1995)\Heat (1995).mkv").Add(@"E:\Up.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();
        _fs.Files.Clear();
        _fs.Add(@"E:\Photos\beach.jpg"); // a USB stick that also became E:

        var r = Scanner().Scan([@"E:\"], known);
        Assert.Empty(r.Removed);
        Assert.Contains(_log, l => l.Contains("another disk", StringComparison.Ordinal));

        // A film taken out of a folder that is still there goes as before.
        _fs.Add(@"E:\Heat (1995)\Heat (1995).srt");
        Assert.Equal([@"E:\Heat (1995)\Heat (1995).mkv"], Scanner().Scan([@"E:\"], known).Removed);
    }

    [Fact]
    public void Another_disk_with_films_of_its_own_in_the_same_folder_does_not_wipe_the_library()
    {
        foreach (var n in new[] { "A", "B", "C", "D", "E" }) _fs.Add($@"E:\Movies\{n} (2001)\{n} (2001).mkv");
        var known = _fs.Files.Values.Select(Known).ToList();
        _fs.Files.Clear();
        _fs.Add(@"E:\Movies\Other (2010).mkv").Add(@"E:\Movies\More (2011).mkv").Add(@"E:\Movies\Yet (2012).mkv");
        Assert.Empty(Scanner().Scan([@"E:\Movies"], known).Removed);
    }

    [Fact]
    public void A_folder_written_with_forward_slashes_still_holds_its_files()
    {
        _fs.Add(@"D:\Films\A.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();
        _fs.Files.Clear(); // the drive is off
        Assert.Empty(Scanner().Scan(["D:/Films"], known).Removed);
    }

    [Fact]
    public void Nothing_changed_means_no_changes()
    {
        _fs.Add(@"D:\Films\A.mkv").Add(@"D:\Films\B.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.False(r.HasChanges);
        Assert.Equal(2, r.Unchanged);
    }

    [Fact]
    public void A_sub_second_time_difference_is_not_a_change()
    {
        _fs.Add(@"D:\Films\A.mkv");
        var known = new[] { new KnownFile(@"D:\Films\A.mkv", 1_000_000, FakeMediaFileSystem.T0.AddMilliseconds(400)) };

        Assert.False(Scanner().Scan([@"D:\Films"], known).HasChanges);
    }

    [Fact]
    public void Files_on_an_unreachable_folder_are_kept_not_removed()
    {
        _fs.Add(@"\nas\films\A.mkv").Add(@"D:\Shows\S01E01.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();
        _fs.Offline.Add(@"\nas\films");

        var r = Scanner().Scan([@"\nas\films", @"D:\Shows"], known);

        Assert.Empty(r.Removed);
        Assert.Equal([@"\nas\films"], r.MissingFolders);
        Assert.Contains(_log, l => l.Contains("cannot be reached"));
    }

    [Fact]
    public void Files_of_a_folder_taken_out_of_the_settings_are_removed()
    {
        _fs.Add(@"D:\Old\A.mkv").Add(@"D:\Films\B.mkv");
        var known = _fs.Files.Values.Select(Known).ToList();

        var r = Scanner().Scan([@"D:\Films"], known);

        Assert.Equal([@"D:\Old\A.mkv"], r.Removed);
    }

    [Fact]
    public void Nested_media_folders_list_a_file_once()
    {
        _fs.Add(@"D:\Media\Films\A.mkv");

        var r = Scanner().Scan([@"D:\Media", @"D:\Media\Films", "", "  "], []);

        Assert.Single(r.Added);
    }

    [Theory]
    [InlineData(@"D:\Films\A.mkv", @"D:\Films", true)]
    [InlineData(@"D:\Films\Sub\A.mkv", @"D:\Films\", true)]
    [InlineData(@"D:\Films2\A.mkv", @"D:\Films", false)]
    [InlineData(@"d:\films\a.mkv", @"D:\Films", true)]
    public void IsUnder_respects_folder_boundaries(string path, string root, bool expected) =>
        Assert.Equal(expected, MediaScanner.IsUnder(path, root));

    [Theory]
    [InlineData("film.MKV", true)]
    [InlineData("film.m2ts", true)]
    [InlineData("film.iso", false)]
    [InlineData("film.nfo", false)]
    [InlineData("film", false)]
    public void Video_extensions(string name, bool expected) => Assert.Equal(expected, VideoFiles.IsVideo(name));
}
