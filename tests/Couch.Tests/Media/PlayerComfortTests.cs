using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// Player comfort below the Shell: skip-intro chapter names,
/// the language defaults and per-file track memory, the trailer finder, the per-file side table
/// and what mpv is told for sync, timing and night mode.
/// </summary>
public sealed class PlayerComfortTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly FakeMpv _mpv = new();
    private readonly MediaDatabase _db;
    private readonly FakeMediaFileSystem _fs = new();

    public PlayerComfortTests() => _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log));

    public void Dispose() => _db.Dispose();

    // ---- intro chapters ----

    [Theory]
    [InlineData("Intro", SkipKind.Intro)]
    [InlineData("intro", SkipKind.Intro)]
    [InlineData("INTRO", SkipKind.Intro)]
    [InlineData("Opening", SkipKind.Intro)]
    [InlineData("OP", SkipKind.Intro)]
    [InlineData("OP1", SkipKind.Intro)]
    [InlineData("Opening 2", SkipKind.Intro)]
    [InlineData("Opening Credits", SkipKind.Intro)]
    [InlineData("Opening Titles", SkipKind.Intro)]
    [InlineData("01 - Intro", SkipKind.Intro)]
    [InlineData("Chapter 2: Opening", SkipKind.Intro)]
    [InlineData("Vorspann", SkipKind.Intro)]
    [InlineData("Générique", SkipKind.Intro)]
    [InlineData("Générique de début", SkipKind.Intro)]
    [InlineData("Apertura", SkipKind.Intro)]
    [InlineData("Abertura", SkipKind.Intro)]
    [InlineData("Sigla", SkipKind.Intro)]
    [InlineData("オープニング", SkipKind.Intro)]
    [InlineData("오프닝", SkipKind.Intro)]
    [InlineData("Recap", SkipKind.Recap)]
    [InlineData("Previously On", SkipKind.Recap)]
    [InlineData("Previously on...", SkipKind.Recap)]
    [InlineData("Rückblick", SkipKind.Recap)]
    [InlineData("Credits", SkipKind.Credits)]
    [InlineData("End Credits", SkipKind.Credits)]
    [InlineData("Ending", SkipKind.Credits)]
    [InlineData("ED", SkipKind.Credits)]
    [InlineData("Abspann", SkipKind.Credits)]
    [InlineData("Générique de fin", SkipKind.Credits)]
    [InlineData("Titoli di coda", SkipKind.Credits)]
    [InlineData("エンディング", SkipKind.Credits)]
    public void Chapter_names_for_openings_recaps_and_credits_are_known(string name, SkipKind kind) =>
        Assert.Equal(kind, IntroChapters.Classify(name));

    [Theory]
    [InlineData("Chapter 1")]
    [InlineData("Chapter 01")]
    [InlineData("Opening Night")]
    [InlineData("The Intro Lesson")]
    [InlineData("Introducing Mr. Blonde")]
    [InlineData("Operation")]
    [InlineData("Prologue")]
    [InlineData("Cold Open")]
    [InlineData("Edward")]
    [InlineData("")]
    [InlineData(null)]
    public void Story_chapters_are_never_skipped(string? name) => Assert.Null(IntroChapters.Classify(name));

    [Fact]
    public void A_skippable_chapter_ends_where_the_next_starts_or_at_the_end_of_the_file()
    {
        var chapters = new List<Chapter>
        {
            new(TimeSpan.Zero, "Previously on"), new(TimeSpan.FromSeconds(45), "Opening"), new(TimeSpan.FromSeconds(135), "Chapter 1"),
            new(TimeSpan.FromSeconds(1500), "A stray mark"), new(TimeSpan.FromSeconds(2500), "End Credits"),
        };
        var spans = IntroChapters.Find(chapters, TimeSpan.FromSeconds(2600));
        Assert.Equal(
        [
            new SkipSpan(SkipKind.Recap, TimeSpan.Zero, TimeSpan.FromSeconds(45), "Previously on"),
            new SkipSpan(SkipKind.Intro, TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(135), "Opening"),
            new SkipSpan(SkipKind.Credits, TimeSpan.FromSeconds(2500), TimeSpan.FromSeconds(2600), "End Credits"),
        ], spans);
        Assert.Equal(SkipKind.Intro, IntroChapters.At(spans, TimeSpan.FromSeconds(60))!.Kind);
        Assert.Null(IntroChapters.At(spans, TimeSpan.FromSeconds(135))); // the story starts at the intro's end
        // The last chapter's end is unknown until the length is: not offered yet.
        Assert.DoesNotContain(IntroChapters.Find(chapters, null), s => s.Kind == SkipKind.Credits);
    }

    [Fact]
    public void A_marker_too_short_to_be_an_intro_is_not_offered() =>
        Assert.Empty(IntroChapters.Find([new(TimeSpan.Zero, "Intro"), new(TimeSpan.FromSeconds(3), "Chapter 1")], TimeSpan.FromMinutes(40)));

    // ---- the language defaults and the per-file memory ----

    private static MediaTrack Audio(int id, string? lang, bool selected = false, bool isDefault = false, string? title = null) =>
        new(id, TrackKind.Audio, title, lang, "ac3", isDefault, false, false, selected, 6);

    private static MediaTrack Sub(int id, string? lang, bool selected = false, bool forced = false, bool isDefault = false, string? title = null) =>
        new(id, TrackKind.Subtitle, title, lang, "subrip", isDefault, forced, false, selected, null);

    [Theory]
    [InlineData("eng", "English")]
    [InlineData("en", "eng")]
    [InlineData("ger", "deu")]
    [InlineData("fre", "fr")]
    public void Language_codes_in_any_form_are_the_same_language(string a, string b) => Assert.True(TrackChoice.SameLanguage(a, b));

    [Fact]
    public void A_file_with_sound_never_plays_with_no_track_chosen()
    {
        IReadOnlyList<MediaTrack> tracks = [Audio(1, "eng", title: "Commentary"), Audio(2, "jpn", isDefault: true), Audio(3, "eng")];
        Assert.Equal(2, TrackChoice.Audio(tracks, null, "auto"));   // nothing playing: the file's default
        Assert.Equal(2, TrackChoice.Audio(tracks, null, "fra"));    // not in the file either
        Assert.Equal(3, TrackChoice.Audio(tracks, null, "eng"));    // the language still wins
        IReadOnlyList<MediaTrack> plain = [Audio(1, "eng", title: "Commentary"), Audio(2, "eng")];
        Assert.Equal(2, TrackChoice.Audio(plain, null, "auto"));    // no default: the first that is not commentary
        Assert.Null(TrackChoice.Audio([], null, "auto"));
    }

    [Fact]
    public void A_new_file_opens_in_the_preferred_sound_language_but_never_on_a_commentary()
    {
        IReadOnlyList<MediaTrack> tracks = [Audio(1, "jpn", selected: true, isDefault: true), Audio(2, "eng", title: "Commentary"), Audio(3, "eng")];
        Assert.Equal(3, TrackChoice.Audio(tracks, null, "eng"));
        Assert.Null(TrackChoice.Audio(tracks, null, "auto"));        // the file's default stays
        Assert.Null(TrackChoice.Audio(tracks, null, "jpn"));         // already playing it
        Assert.Null(TrackChoice.Audio(tracks, null, "fra"));         // not in the file: the file's default stays
    }

    [Fact]
    public void A_new_file_opens_with_the_preferred_subtitles_and_off_keeps_forced_lines()
    {
        IReadOnlyList<MediaTrack> subs = [Sub(1, "eng", selected: true, isDefault: true), Sub(2, "eng", forced: true), Sub(3, "fra", title: "SDH"), Sub(4, "fra")];
        Assert.Equal(new TrackChoice.SubtitlePick(4), TrackChoice.Subtitle(subs, null, "fra", "eng"));   // full French, not the SDH one
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle(subs, null, "none", "eng"));  // off, but the forced English lines show
        Assert.Equal(new TrackChoice.SubtitlePick(null), TrackChoice.Subtitle(subs, null, "none", "jpn")); // nothing forced in Japanese: off
        Assert.Null(TrackChoice.Subtitle(subs, null, "auto", "eng"));                                    // as the file says
        Assert.Null(TrackChoice.Subtitle(subs, null, "eng", "eng"));                                     // already showing English
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle(subs, null, "kor", "eng"));   // no Korean: the forced lines only
    }

    [Fact]
    public void Automatic_never_keeps_forced_lines_in_another_language_than_the_sound()
    {
        // Avengers Endgame Encore (desk, 2026-11-19): English sound, mpv showed "Italian (forced)".
        IReadOnlyList<MediaTrack> subs = [Sub(1, "ita", selected: true, forced: true, isDefault: true), Sub(2, "ita"), Sub(3, "eng", title: "SDH")];
        Assert.Equal(new TrackChoice.SubtitlePick(null), TrackChoice.Subtitle(subs, null, "auto", "eng"));   // off: nothing forced in English
        Assert.Null(TrackChoice.Subtitle(subs, null, "auto", "ita"));                                         // Italian sound: the forced Italian lines are right
        IReadOnlyList<MediaTrack> both = [Sub(1, "ita", selected: true, forced: true), Sub(2, "eng", forced: true)];
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle(both, null, "auto", "eng"));      // the forced English lines instead
        Assert.Null(TrackChoice.Subtitle(subs, null, "auto", null));                                          // sound's language unknown: as mpv chose
        IReadOnlyList<MediaTrack> untagged = [Sub(1, null, selected: true, forced: true), Sub(2, "und", forced: true)];
        Assert.Null(TrackChoice.Subtitle(untagged, null, "auto", "eng"));                                     // an untagged forced track is kept (often the film's own language)
        IReadOnlyList<MediaTrack> und = [Sub(1, "und", selected: true, forced: true)];
        Assert.Null(TrackChoice.Subtitle(und, null, "auto", "eng"));
        var kept = new FileSettings { SubtitleChosen = true, SubtitleTrack = 1, SubtitleLanguage = "ita" };
        Assert.Null(TrackChoice.Subtitle(subs, kept, "auto", "eng"));                                         // chosen by hand for this file: kept
    }

    [Fact]
    public void A_file_set_up_before_gets_its_own_tracks_back_whatever_the_language_settings_say()
    {
        IReadOnlyList<MediaTrack> audio = [Audio(1, "eng", selected: true), Audio(2, "jpn")];
        IReadOnlyList<MediaTrack> subs = [Sub(1, "eng"), Sub(2, "deu")];
        var kept = new FileSettings { AudioTrack = 2, AudioLanguage = "jpn", SubtitleChosen = true, SubtitleTrack = 2, SubtitleLanguage = "deu" };
        Assert.Equal(2, TrackChoice.Audio(audio, kept, "eng"));
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle(subs, kept, "none", "jpn"));
        // Subtitles turned off for this file stay off, even with English preferred.
        Assert.Equal(new TrackChoice.SubtitlePick(null), TrackChoice.Subtitle([Sub(1, "eng", selected: true)], new FileSettings { SubtitleChosen = true }, "eng", "eng"));
    }

    [Fact]
    public void A_kept_track_is_found_by_its_language_when_the_tracks_were_renumbered()
    {
        // A subtitle file was added beside the film: German is no longer track 2.
        IReadOnlyList<MediaTrack> subs = [Sub(1, "eng"), Sub(2, "fra"), Sub(3, "deu")];
        var kept = new FileSettings { SubtitleChosen = true, SubtitleTrack = 2, SubtitleLanguage = "deu" };
        Assert.Equal(new TrackChoice.SubtitlePick(3), TrackChoice.Subtitle(subs, kept, "auto", "eng"));
    }

    // ---- the file_settings side table ----

    private long AddFile(string path)
    {
        _fs.Add(path);
        new MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(maxYear: 2027)).Update([@"D:\Media"]);
        return _db.FileByPath(path)!.Id;
    }

    [Fact]
    public void Per_file_settings_round_trip_and_leave_the_schema_version_alone()
    {
        long id = AddFile(@"D:\Media\Films\Alien (1979)\Alien (1979).mkv");
        Assert.Null(_db.GetFileSettings(id));
        var s = new FileSettings
        {
            AudioTrack = 2, AudioLanguage = "eng", SubtitleChosen = true, SubtitleTrack = null, SubtitleLanguage = null,
            AudioDelayMs = 200, SubtitleDelayMs = -100, Speed = 1.25,
        };
        _db.SaveFileSettings(id, s);
        Assert.Equal(s, _db.GetFileSettings(id));
        _db.SaveFileSettings(id, s with { AudioDelayMs = 250 });
        Assert.Equal(250, _db.GetFileSettings(id)!.AudioDelayMs);
        // A side table like media_extras: the installed build (schema 2) still opens this library.
        Assert.Equal(2, MediaDatabase.SchemaVersion);
        Assert.Equal(2, _db.Version);
    }

    [Fact]
    public void Settings_back_to_the_defaults_are_forgotten_and_a_removed_file_takes_its_row()
    {
        long id = AddFile(@"D:\Media\Films\Alien (1979)\Alien (1979).mkv");
        _db.SaveFileSettings(id, new FileSettings { AudioDelayMs = 100 });
        _db.SaveFileSettings(id, new FileSettings { Speed = 1 });
        Assert.Null(_db.GetFileSettings(id));

        _db.SaveFileSettings(id, new FileSettings { SubtitleDelayMs = -50 });
        Assert.True(_db.RemoveFile(@"D:\Media\Films\Alien (1979)\Alien (1979).mkv"));
        Assert.Null(_db.GetFileSettings(id));
        // Nothing is kept against a file the library does not have (a trailer).
        _db.SaveFileSettings(9999, new FileSettings { AudioDelayMs = 100 });
        Assert.Null(_db.GetFileSettings(9999));
    }

    [Fact]
    public void The_side_table_survives_reopening_a_library_on_disk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "media.db");
        try
        {
            long id;
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log)))
            {
                id = db.AddFile(new Couch.Media.Scanning.MediaFileInfo(@"D:\Media\a.mkv", 1, DateTime.UtcNow));
                db.SaveFileSettings(id, new FileSettings { AudioDelayMs = 200, SubtitleDelayMs = -100 });
            }
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log)))
            {
                Assert.Equal(new FileSettings { AudioDelayMs = 200, SubtitleDelayMs = -100 }, db.GetFileSettings(id));
                Assert.Equal(2, db.Version);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // ---- trailers ----

    private static Func<string, IEnumerable<string>> Folder(params string[] files) =>
        dir => files.Where(f => string.Equals(Path.GetDirectoryName(f), dir, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void A_trailer_beside_the_film_is_found_in_Kodis_and_Plexs_names()
    {
        const string film = @"D:\movies\Alien (1979).mkv";
        Assert.Equal(@"D:\movies\Alien (1979)-trailer.mp4",
            Trailers.Find([film], Folder(film, @"D:\movies\Alien (1979)-trailer.mp4", @"D:\movies\Aliens (1986)-trailer.mp4")));
        Assert.Equal(@"D:\movies\Alien (1979) - Trailer.mkv", Trailers.Find([film], Folder(film, @"D:\movies\Alien (1979) - Trailer.mkv")));
    }

    [Fact]
    public void Another_films_trailer_or_a_non_video_is_not_this_films()
    {
        const string film = @"D:\movies\Alien (1979).mkv";
        Assert.Null(Trailers.Find([film], Folder(film, @"D:\movies\Aliens (1986)-trailer.mp4", @"D:\movies\Alien (1979)-trailer.srt",
            @"D:\movies\Alien (1979)-trailers-and-more.mkv", @"D:\other\Alien (1979)-trailer.mkv")));
        Assert.Null(Trailers.Find([film], _ => throw new IOException("the drive is not connected")));
    }

    [Fact]
    public void A_stacked_film_shares_one_trailer()
    {
        string[] parts = [@"D:\movies\Dune\Dune cd1.mkv", @"D:\movies\Dune\Dune cd2.mkv"];
        Assert.Equal(@"D:\movies\Dune\Dune-trailer.mkv", Trailers.Find(parts, Folder([.. parts, @"D:\movies\Dune\Dune-trailer.mkv"])));
    }

    // ---- what mpv is told ----

    private MpvPlayer Player(MpvPlayerOptions? options = null) =>
        new(_mpv, options ?? new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);

    [Fact]
    public void Sync_and_timing_are_mpvs_audio_delay_and_sub_delay_in_seconds()
    {
        using var p = Player();
        p.SetAudioDelay(TimeSpan.FromMilliseconds(200));
        p.SetSubtitleDelay(TimeSpan.FromMilliseconds(-100));
        Assert.Equal(["set audio-delay=0.2", "set sub-delay=-0.1"], _mpv.Calls.TakeLast(2));
        Assert.Equal(TimeSpan.FromMilliseconds(200), p.AudioDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(-100), p.SubtitleDelay);
        Assert.Contains(_log, l => l.Contains("player: sound sync +200 ms (was 0 ms)"));
        Assert.Contains(_log, l => l.Contains("player: subtitle timing -100 ms (was 0 ms)"));
    }

    [Fact]
    public void Night_mode_is_an_acompressor_in_mpvs_af_and_off_empties_it()
    {
        Assert.Equal("@maru-night:lavfi=[acompressor=threshold=0.1:ratio=4:attack=10:release=250:makeup=3]", MpvPlayerOptions.DefaultNightModeFilter);
        using var p = Player();
        Assert.DoesNotContain(_mpv.Calls, c => c.StartsWith("option af"));
        Assert.False(p.NightMode);
        Assert.True(p.SetNightMode(true));
        Assert.Equal("set af=" + MpvPlayerOptions.DefaultNightModeFilter, _mpv.Calls[^1]);
        Assert.True(p.NightMode);
        Assert.True(p.SetNightMode(false));
        Assert.Equal("set af=", _mpv.Calls[^1]);
        Assert.False(p.NightMode);
        Assert.Contains(_log, l => l.Contains("player: night mode on"));
    }

    [Fact]
    public void The_night_mode_setting_starts_mpv_with_the_filter()
    {
        using var p = Player(new MpvPlayerOptions { NightMode = true });
        Assert.Contains("option af=" + MpvPlayerOptions.DefaultNightModeFilter, _mpv.Calls);
        Assert.True(p.NightMode);
    }

    [Fact]
    public void Chapter_names_are_read_with_their_starts()
    {
        using var p = Player();
        _mpv.Properties["chapter-list/count"] = "3";
        _mpv.Properties["chapter-list/0/time"] = "0";
        _mpv.Properties["chapter-list/0/title"] = "Previously on";
        _mpv.Properties["chapter-list/1/time"] = "45";
        _mpv.Properties["chapter-list/1/title"] = " Intro ";
        _mpv.Properties["chapter-list/2/time"] = "130";
        p.Handle(new MpvEvent(MpvEventId.PropertyChange, ReplyUserdata: 5));
        Assert.Equal([new Chapter(TimeSpan.Zero, "Previously on"), new Chapter(TimeSpan.FromSeconds(45), "Intro"), new Chapter(TimeSpan.FromSeconds(130), null)], p.NamedChapters);
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(130)], p.Chapters);
    }
}
