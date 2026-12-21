using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using Couch.Media.Playback;
using Couch.Media.Subtitles;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// P6, subtitles from OpenSubtitles, in Couch.Media: the moviehash, the client against fake HTTP
/// (the documented headers, parameter order, rate limits, the download quota, the optional
/// account), ranking, the path rules for downloaded files, the language codes and the
/// auto-fetch rule. Nothing here reaches the network.
/// </summary>
public sealed class SubtitlesTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
    private readonly List<string> _log = [];
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maru-p6-tests", Guid.NewGuid().ToString("N"));
    private DateTime _now = Start;
    private readonly List<TimeSpan> _waits = [];

    public SubtitlesTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- the moviehash ----

    /// <summary>A seekable stream of a given length whose bytes come from a rule: a 4 GiB file without the disk.</summary>
    private sealed class RuleStream(long length, Func<long, byte> at) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => _pos = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, length - _pos);
            for (int i = 0; i < n; i++) buffer[offset + i] = at(_pos + i);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => length + offset };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The algorithm written out a second way (big integers, mod 2^64), to check the real one against.</summary>
    private static string Reference(long length, Func<long, byte> at)
    {
        BigInteger sum = length;
        foreach (long start in new[] { 0L, length - 65536 })
            for (long i = start; i < start + 65536; i += 8)
            {
                var word = new byte[8];
                for (int b = 0; b < 8; b++) word[b] = at(i + b);
                sum += BinaryPrimitives.ReadUInt64LittleEndian(word);
            }
        return ((ulong)(sum % BigInteger.Pow(2, 64))).ToString("x16");
    }

    [Fact]
    public void Hash_of_zeros_is_the_size_written_as_sixteen_hex_digits()
    {
        Assert.Equal("0000000000020000", OpenSubtitlesHash.Compute(new RuleStream(131072, _ => 0)));
        // The OSHash page's large test file is a little over 4 GiB: the size alone needs 33 bits.
        Assert.Equal("0000000100010001", OpenSubtitlesHash.Compute(new RuleStream(4295032833, _ => 0)));
    }

    [Fact]
    public void Hash_wraps_around_at_64_bits()
    {
        // Every word 0xFFFF_FFFF_FFFF_FFFF (that is -1): 16,384 of them take 16,384 off the size.
        Assert.Equal((131072L - 16384).ToString("x16"), OpenSubtitlesHash.Compute(new RuleStream(131072, _ => 0xFF)));
    }

    [Theory]
    [InlineData(131072L)]           // the two ends meet
    [InlineData(12909756L)]         // breakdance.avi's size (OSHash test vector)
    [InlineData(4295033890L)]       // the OSHash page's 4 GiB test file's size: past 2^32
    public void Hash_matches_the_algorithm_written_another_way(long length)
    {
        static byte Rule(long i) => (byte)((i * 7 + (i >> 9) * 13 + 3) & 0xFF);
        Assert.Equal(Reference(length, Rule), OpenSubtitlesHash.Compute(new RuleStream(length, Rule)));
    }

    [Fact]
    public void Hash_reads_little_endian_words()
    {
        // The first byte is the lowest of the first word: 0x01 at offset 0 adds 1, at offset 7 adds 2^56.
        Assert.Equal("0000000000020001", OpenSubtitlesHash.Compute(new RuleStream(131072, i => i == 0 ? (byte)1 : (byte)0)));
        Assert.Equal("0100000000020000", OpenSubtitlesHash.Compute(new RuleStream(131072, i => i == 7 ? (byte)1 : (byte)0)));
    }

    [Fact]
    public void A_file_smaller_than_two_chunks_has_no_hash()
    {
        Assert.Null(OpenSubtitlesHash.Compute(new RuleStream(131071, _ => 0)));
        string path = Path.Combine(_scratch, "tiny.mkv");
        File.WriteAllBytes(path, new byte[1000]);
        Assert.Null(OpenSubtitlesHash.OfFile(path));
        Assert.Null(OpenSubtitlesHash.OfFile(Path.Combine(_scratch, "missing.mkv")));
    }

    [Fact]
    public void Hash_of_a_real_file_reads_only_its_two_ends()
    {
        string path = Path.Combine(_scratch, "film.mkv");
        var bytes = new byte[300_000];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 31 + 5);
        File.WriteAllBytes(path, bytes);
        Assert.Equal(Reference(bytes.Length, i => bytes[i]), OpenSubtitlesHash.OfFile(path));
    }

    /// <summary>
    /// The OSHash page's own files (breakdance.avi and the file inside dummy.rar), when a person
    /// has put them in the folder MARU_OSHASH_SAMPLES names. They are not in the repository (12 MB
    /// and 4 GB) and are never downloaded by a test, so without that folder this checks nothing.
    /// </summary>
    [Fact]
    public void Official_test_files_give_the_published_hashes_when_present()
    {
        if (Environment.GetEnvironmentVariable("MARU_OSHASH_SAMPLES") is not { Length: > 0 } dir) return;
        foreach (var (file, hash) in new[] { ("breakdance.avi", "8e245d9679d31e12"), ("dummy.bin", "61f7751fc2a72bfb") })
        {
            string path = Path.Combine(dir, file);
            if (File.Exists(path)) Assert.Equal(hash, OpenSubtitlesHash.OfFile(path));
        }
    }

    // ---- the client ----

    private OpenSubtitlesClient Client(ScriptedHttp http, string? key = SubtitleFixtures.Key, bool account = false, SubtitleQuotaStore? quota = null) =>
        new(new HttpClient(http), new OpenSubtitlesCredentials(() => key, account ? () => SubtitleFixtures.User : null, account ? () => SubtitleFixtures.Password : null),
            OpenSubtitlesClient.UserAgentFor("Maru", new Version(1, 2, 3)), ListSink.Logger(_log), quota, () => _now,
            (wait, _) => { _waits.Add(wait); _now += wait; return Task.CompletedTask; });

    private static SubtitleQuery Film(string? hash = "8e245d9679d31e12", int? tmdb = 348, params string[] languages) => new()
    {
        FilePath = @"D:\Films\Sample Film (1979)\Sample Film (1979).mkv", MovieHash = hash, TmdbId = tmdb, Title = "Sample Film", Year = 1979,
        Languages = languages.Length == 0 ? ["en"] : languages,
    };

    [Fact]
    public async Task Search_sends_the_documented_headers_and_sorted_lowercase_parameters()
    {
        var http = new ScriptedHttp()
            .Fixture(HttpMethod.Get, "moviehash=", "search-hash.json")
            .Fixture(HttpMethod.Get, "tmdb_id=", "search-tmdb.json");
        var outcome = await Client(http).SearchAsync(Film(languages: ["fr", "en"]));

        Assert.Equal(SubtitleProblem.None, outcome.Problem);
        Assert.Equal(2, http.Seen.Count);
        var first = http.Seen[0];
        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?languages=en,fr&moviehash=8e245d9679d31e12", first.Uri.ToString());
        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?languages=en,fr&tmdb_id=348", http.Seen[1].Uri.ToString());
        Assert.Equal(SubtitleFixtures.Key, first.Headers["Api-Key"]);
        Assert.Equal("Maru v1.2.3", first.Headers["User-Agent"]);
        Assert.Contains("application/json", first.Headers["Accept"]);
        Assert.False(first.Headers.ContainsKey("Authorization"));
        // Found both ways, kept once, and still a hash match.
        Assert.Equal([9001L, 9002, 9003, 9004], outcome.Results.Select(r => r.FileId).Order());
        Assert.True(outcome.Results.Single(r => r.FileId == 9001).HashMatch);
        Assert.False(outcome.Results.Single(r => r.FileId == 9003).HashMatch);
        Assert.True(outcome.Results.Single(r => r.FileId == 9004).MachineTranslated);
    }

    [Fact]
    public void Query_strings_are_alphabetical_with_spaces_as_plus()
    {
        var p = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["year"] = "1979", ["query"] = "sample film & co", ["languages"] = "en,pt-br", ["type"] = "movie" };
        Assert.Equal("languages=en,pt-br&query=sample+film+%26+co&type=movie&year=1979", OpenSubtitlesClient.QueryString(p));
    }

    [Fact]
    public async Task An_episode_is_asked_by_the_shows_tmdb_id_season_and_episode()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Get, "subtitles?", "search-empty.json");
        await Client(http).SearchAsync(new SubtitleQuery
        {
            FilePath = @"D:\Shows\Sample Show\Season 1\Sample Show S01E03.mkv", MovieHash = null, TmdbId = 95396, Title = "Sample Show",
            Season = 1, Episode = 3, Languages = ["en"],
        });
        Assert.Equal(
        [
            "https://api.opensubtitles.com/api/v1/subtitles?episode_number=3&languages=en&parent_tmdb_id=95396&season_number=1",
            // Nothing found by id: the name, as an episode.
            "https://api.opensubtitles.com/api/v1/subtitles?episode_number=3&languages=en&query=sample+show&season_number=1&type=episode",
        ], http.Seen.Select(s => s.Uri.ToString()));
    }

    [Fact]
    public async Task The_name_is_asked_only_when_hash_and_id_found_nothing()
    {
        var http = new ScriptedHttp()
            .Fixture(HttpMethod.Get, "moviehash=", "search-empty.json")
            .Fixture(HttpMethod.Get, "tmdb_id=", "search-empty.json")
            .Fixture(HttpMethod.Get, "query=", "search-tmdb.json");
        var outcome = await Client(http).SearchAsync(Film());
        Assert.Equal(3, http.Seen.Count);
        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?languages=en&query=sample+film&type=movie&year=1979", http.Seen[2].Uri.ToString());
        Assert.Equal(3, outcome.Results.Count);

        var found = new ScriptedHttp().Fixture(HttpMethod.Get, "subtitles?", "search-hash.json");
        await Client(found).SearchAsync(Film());
        Assert.DoesNotContain(found.Seen, s => s.Uri.Query.Contains("query=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_hash_only_search_asks_nothing_else()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Get, "subtitles?", "search-empty.json");
        await Client(http).SearchAsync(Film() with { HashOnly = true });
        Assert.Single(http.Seen);
        Assert.Contains("moviehash=", http.Seen[0].Uri.Query);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_asked()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Get, "subtitles?", "search-hash.json");
        var client = Client(http, key: null);
        Assert.False(client.HasKey);
        Assert.Equal(SubtitleProblem.NoKey, (await client.SearchAsync(Film())).Problem);
        Assert.Equal(SubtitleProblem.NoKey, (await client.DownloadAsync(new SubtitleResult { FileId = 1, Language = "en" })).Problem);
        Assert.Empty(http.Seen);
    }

    [Fact]
    public async Task Offline_and_refused_keys_are_said_plainly()
    {
        Assert.Equal(SubtitleProblem.Offline, (await Client(new ScriptedHttp().Offline("subtitles?")).SearchAsync(Film())).Problem);
        Assert.Equal(SubtitleProblem.KeyRefused, (await Client(new ScriptedHttp().Json(HttpMethod.Get, "subtitles?", "{}", HttpStatusCode.Unauthorized)).SearchAsync(Film())).Problem);
        Assert.Equal(SubtitleProblem.KeyRefused, (await Client(new ScriptedHttp().Json(HttpMethod.Get, "subtitles?", "{}", HttpStatusCode.Forbidden)).SearchAsync(Film())).Problem);
        Assert.Equal(SubtitleProblem.ServiceError, (await Client(new ScriptedHttp().Json(HttpMethod.Get, "subtitles?", "oops", HttpStatusCode.ServiceUnavailable)).SearchAsync(Film())).Problem);
        Assert.Equal(SubtitleProblem.ServiceError, (await Client(new ScriptedHttp().Json(HttpMethod.Get, "subtitles?", "not json")).SearchAsync(Film())).Problem);
    }

    [Fact]
    public async Task Requests_are_spaced_and_a_429_waits_for_retry_after()
    {
        var http = new ScriptedHttp()
            .TooMany("moviehash=", TimeSpan.FromSeconds(2), times: 1)
            .Fixture(HttpMethod.Get, "moviehash=", "search-hash.json")
            .Fixture(HttpMethod.Get, "tmdb_id=", "search-tmdb.json");
        var outcome = await Client(http).SearchAsync(Film());
        Assert.Equal(SubtitleProblem.None, outcome.Problem);
        Assert.Equal(3, http.Seen.Count);
        Assert.Contains(TimeSpan.FromSeconds(2), _waits);
        // The fake clock only moves by the waits: every request after the first was spaced.
        Assert.True(_waits.Count(w => w <= OpenSubtitlesClient.MinSpacing) >= 1);
        Assert.Contains(_log, l => l.Contains("asked to slow down (429); waiting 2 s", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Too_many_429s_give_up_with_rate_limited()
    {
        var http = new ScriptedHttp().TooMany("subtitles?", retryAfter: null, times: 10);
        var outcome = await Client(http).SearchAsync(Film(tmdb: null));
        Assert.Equal(SubtitleProblem.RateLimited, outcome.Problem);
        Assert.Equal(OpenSubtitlesClient.MaxRetries + 1, http.Seen.Count);
        // Without Retry-After: a second, then two.
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], _waits.Where(w => w >= TimeSpan.FromSeconds(1)));

        var longWait = new ScriptedHttp().TooMany("subtitles?", TimeSpan.FromMinutes(5), times: 10);
        Assert.Equal(SubtitleProblem.RateLimited, (await Client(longWait).SearchAsync(Film(tmdb: null))).Problem);
        Assert.Single(longWait.Seen);
    }

    // ---- downloads and the quota ----

    private ScriptedHttp DownloadHttp() => new ScriptedHttp()
        .Fixture(HttpMethod.Post, "/api/v1/download", "download.json")
        .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);

    [Fact]
    public async Task Download_posts_the_file_id_fetches_the_link_without_the_key_and_records_the_quota()
    {
        var http = DownloadHttp();
        var store = new SubtitleQuotaStore(Path.Combine(_scratch, "quota.json"));
        var client = Client(http, quota: store);
        Assert.Null(client.Quota);

        var d = await client.DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" });

        Assert.Equal(SubtitleProblem.None, d.Problem);
        Assert.Equal(SubtitleFixtures.Srt, d.Content);
        Assert.Equal(HttpMethod.Post, http.Seen[0].Method);
        Assert.Equal("{\"file_id\":9001}", http.Seen[0].Body);
        Assert.Equal(SubtitleFixtures.Key, http.Seen[0].Headers["Api-Key"]);
        // The temporary link is a file server's: no key, no token.
        Assert.False(http.Seen[1].Headers.ContainsKey("Api-Key"));
        Assert.False(http.Seen[1].Headers.ContainsKey("Authorization"));
        Assert.Equal("Maru v1.2.3", http.Seen[1].Headers["User-Agent"]);
        Assert.Equal(2, client.Quota!.Remaining);
        Assert.Equal(new DateTime(2026, 11, 16, 3, 30, 0, DateTimeKind.Utc), client.Quota.ResetUtc);
        Assert.Equal(2, client.Quota.Left(_now));
        // Kept on disk, so a restart still knows.
        Assert.Equal(2, store.Load()!.Remaining);
        Assert.Equal(2, Client(new ScriptedHttp(), quota: store).Quota!.Remaining);
    }

    [Fact]
    public async Task A_spent_quota_belongs_to_the_key_it_was_spent_with()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Post, "/download", "download-limit.json", HttpStatusCode.NotAcceptable);
        var store = new SubtitleQuotaStore(Path.Combine(_scratch, "quota.json"));
        await Client(http, quota: store).DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" });
        Assert.DoesNotContain(SubtitleFixtures.Key, File.ReadAllText(store.FilePath));
        int asked = http.Seen.Count;

        var other = Client(http, key: "another-key", quota: store);
        Assert.Null(other.Quota);
        await other.DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" });
        Assert.True(http.Seen.Count > asked);
    }

    [Fact]
    public async Task A_clock_set_back_does_not_hold_the_next_search_for_hours()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Post, "/download", "download-limit.json", HttpStatusCode.NotAcceptable);
        await Client(http).SearchAsync(Film());
        var client = Client(http);
        await client.SearchAsync(Film());
        _now -= TimeSpan.FromHours(3);
        await client.SearchAsync(Film());
        Assert.All(_waits, w => Assert.True(w < TimeSpan.FromMinutes(1), w.ToString()));
    }

    [Fact]
    public async Task A_spent_quota_is_not_asked_again_until_its_reset()
    {
        var http = new ScriptedHttp().Fixture(HttpMethod.Post, "/download", "download-limit.json", HttpStatusCode.NotAcceptable);
        var store = new SubtitleQuotaStore(Path.Combine(_scratch, "quota.json"));
        var client = Client(http, quota: store);

        var first = await client.DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" });
        Assert.Equal(SubtitleProblem.QuotaReached, first.Problem);
        Assert.True(client.Quota!.IsSpent(_now));
        Assert.Equal(new DateTime(2026, 11, 16, 3, 30, 0, DateTimeKind.Utc), client.Quota.ResetUtc);
        Assert.Single(http.Seen);

        // Before the reset: no request at all.
        var again = await client.DownloadAsync(new SubtitleResult { FileId = 9002, Language = "en" });
        Assert.Equal(SubtitleProblem.QuotaReached, again.Problem);
        Assert.Single(http.Seen);
        // A restart remembers it.
        Assert.True(Client(http, quota: store).Quota!.IsSpent(_now));

        // After the reset, the service is asked again.
        _now = new DateTime(2026, 11, 16, 3, 31, 0, DateTimeKind.Utc);
        Assert.Null(client.Quota.Left(_now));
        await client.DownloadAsync(new SubtitleResult { FileId = 9002, Language = "en" });
        Assert.Equal(2, http.Seen.Count);
    }

    [Fact]
    public void Quota_rules()
    {
        var q = new SubtitleQuota(0, null, Start);
        Assert.True(q.IsSpent(Start.AddHours(23)));
        Assert.False(q.IsSpent(Start.AddHours(24)));
        Assert.Equal(0, q.Left(Start.AddHours(1)));
        Assert.Null(q.Left(Start.AddDays(2)));
        var some = new SubtitleQuota(4, Start.AddHours(3), Start);
        Assert.False(some.IsSpent(Start));
        Assert.Equal(4, some.Left(Start.AddHours(2)));
        Assert.Null(some.Left(Start.AddHours(3)));
        // A broken file reads as nothing known.
        string path = Path.Combine(_scratch, "broken.json");
        File.WriteAllText(path, "{ not json");
        Assert.Null(new SubtitleQuotaStore(path).Load());
    }

    [Fact]
    public async Task The_account_signs_in_once_and_its_token_and_address_are_used_for_downloads()
    {
        var http = new ScriptedHttp()
            .Fixture(HttpMethod.Post, "/api/v1/login", "login.json")
            .Fixture(HttpMethod.Post, "/api/v1/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        var client = Client(http, account: true);
        await client.DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" });
        await client.DownloadAsync(new SubtitleResult { FileId = 9002, Language = "en" });

        var logins = http.Seen.Where(s => s.Uri.AbsolutePath.EndsWith("/login", StringComparison.Ordinal)).ToList();
        Assert.Single(logins);
        Assert.Equal("https://api.opensubtitles.com/api/v1/login", logins[0].Uri.ToString());
        Assert.Contains(SubtitleFixtures.User, logins[0].Body);
        var downloads = http.Seen.Where(s => s.Uri.AbsolutePath.EndsWith("/download", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, downloads.Count);
        Assert.All(downloads, d =>
        {
            Assert.Equal("vip-api.opensubtitles.com", d.Uri.Host);
            Assert.Equal("Bearer " + SubtitleFixtures.Token, d.Headers["Authorization"]);
        });
    }

    [Fact]
    public async Task An_account_taken_out_stops_its_token_and_a_password_put_right_signs_in_again()
    {
        string? user = SubtitleFixtures.User, password = "wrong";
        var http = new ScriptedHttp()
            .Json(HttpMethod.Post, "/login", "{}", HttpStatusCode.Unauthorized, times: 1)
            .Fixture(HttpMethod.Post, "/api/v1/login", "login.json")
            .Fixture(HttpMethod.Post, "/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        var client = new OpenSubtitlesClient(new HttpClient(http), new OpenSubtitlesCredentials(() => SubtitleFixtures.Key, () => user, () => password),
            OpenSubtitlesClient.UserAgentFor("Maru", new Version(1, 2, 3)), ListSink.Logger(_log), null, () => _now,
            (wait, _) => { _waits.Add(wait); _now += wait; return Task.CompletedTask; });
        await client.DownloadAsync(new SubtitleResult { FileId = 1, Language = "en" }); // refused
        password = SubtitleFixtures.Password;
        await client.DownloadAsync(new SubtitleResult { FileId = 2, Language = "en" });
        Assert.Equal(2, http.Seen.Count(s => s.Uri.AbsolutePath.EndsWith("/login", StringComparison.Ordinal)));
        Assert.Equal("Bearer " + SubtitleFixtures.Token, http.Seen.Last(s => s.Uri.AbsolutePath.EndsWith("/download", StringComparison.Ordinal)).Headers["Authorization"]);

        user = null; // the account taken out in Settings
        await client.DownloadAsync(new SubtitleResult { FileId = 3, Language = "en" });
        var last = http.Seen.Last(s => s.Uri.AbsolutePath.EndsWith("/download", StringComparison.Ordinal));
        Assert.False(last.Headers.ContainsKey("Authorization"));
        Assert.Equal("api.opensubtitles.com", last.Uri.Host);
    }

    [Fact]
    public async Task A_refused_account_downloads_anonymously()
    {
        var http = new ScriptedHttp()
            .Json(HttpMethod.Post, "/login", "{\"message\":\"Error, invalid username/password\"}", HttpStatusCode.Unauthorized)
            .Fixture(HttpMethod.Post, "/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        var client = Client(http, account: true);
        Assert.Equal(SubtitleProblem.None, (await client.DownloadAsync(new SubtitleResult { FileId = 9001, Language = "en" })).Problem);
        await client.DownloadAsync(new SubtitleResult { FileId = 9002, Language = "en" });
        Assert.Single(http.Seen, s => s.Uri.AbsolutePath.EndsWith("/login", StringComparison.Ordinal));
        Assert.All(http.Seen.Where(s => s.Uri.AbsolutePath.EndsWith("/download", StringComparison.Ordinal)), d => Assert.False(d.Headers.ContainsKey("Authorization")));
    }

    [Fact]
    public async Task No_key_password_or_token_ever_reaches_the_log()
    {
        var http = new ScriptedHttp()
            .Fixture(HttpMethod.Post, "/login", "login.json")
            .Fixture(HttpMethod.Get, "moviehash=", "search-hash.json")
            .TooMany("tmdb_id=", TimeSpan.FromSeconds(1), times: 1)
            .Fixture(HttpMethod.Get, "tmdb_id=", "search-tmdb.json")
            .Fixture(HttpMethod.Post, "/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        var client = Client(http, account: true);
        var finder = new SubtitleFinder(client, new SubtitleFiles(Path.Combine(_scratch, "own"), ListSink.Logger(_log)), ListSink.Logger(_log), _ => "8e245d9679d31e12");
        var target = new SubtitleTarget(42, Path.Combine(_scratch, "films", "Sample Film (1979).mkv"), "Sample Film") { TmdbId = 348 };
        var found = await finder.FindAsync(target, new SubtitlePreferences());
        await finder.FetchAsync(target, found.Results[0], new SubtitlePreferences());
        // And every failure path.
        await Client(new ScriptedHttp().Offline("subtitles?"), account: true).SearchAsync(Film());
        await Client(new ScriptedHttp().Json(HttpMethod.Post, "/login", "{}", HttpStatusCode.Unauthorized), account: true).DownloadAsync(found.Results[0]);

        Assert.NotEmpty(_log);
        foreach (var secret in new[] { SubtitleFixtures.Key, SubtitleFixtures.Password, SubtitleFixtures.Token, SubtitleFixtures.User })
            Assert.DoesNotContain(_log, l => l.Contains(secret, StringComparison.Ordinal));
    }

    // ---- ranking ----

    private static SubtitleResult R(long id, bool hash = false, long downloads = 0, bool sdh = false, bool machine = false) =>
        new() { FileId = id, Language = "en", HashMatch = hash, DownloadCount = downloads, HearingImpaired = sdh, MachineTranslated = machine };

    [Fact]
    public void Ranking_is_hash_match_then_downloads_then_the_hearing_impaired_preference()
    {
        var results = new[] { R(1, downloads: 50000), R(2, hash: true, downloads: 10), R(3, hash: true, downloads: 900), R(4, downloads: 300, sdh: true), R(5, downloads: 300) };
        Assert.Equal([3L, 2, 1, 5, 4], SubtitleRanking.Rank(results, preferHearingImpaired: false).Select(r => r.FileId));
        Assert.Equal([3L, 2, 1, 4, 5], SubtitleRanking.Rank(results, preferHearingImpaired: true).Select(r => r.FileId));
        // Equal in every way: the service's order is kept.
        Assert.Equal([7L, 6], SubtitleRanking.Rank([R(7), R(6)], false).Select(r => r.FileId));
    }

    [Fact]
    public void Auto_fetch_takes_only_a_hash_match_and_never_a_machine_translation()
    {
        Assert.Null(SubtitleRanking.BestHashMatch([R(1, downloads: 99999)], false));
        Assert.Equal(3, SubtitleRanking.BestHashMatch([R(1, downloads: 99999), R(2, hash: true, downloads: 5000, machine: true), R(3, hash: true, downloads: 10)], false)!.FileId);
    }

    [Theory]
    [InlineData("Sample.Film.1979.Directors.Cut.1080p.BluRay.x264-GROUP", "Sample Film 1979 Directors Cut 1080p BluRay x264-GROUP")]
    [InlineData("Sample_Film__1979.srt", "Sample Film 1979")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    [InlineData("A.very.long.release.name.with.many.words.that.goes.on.and.on.past.the.limit.of.sixty.characters", "A very long release name with many words that goes on and…")]
    public void Release_names_are_trimmed_for_the_list(string? release, string shown) => Assert.Equal(shown, SubtitleRanking.TrimRelease(release));

    // ---- languages ----

    [Theory]
    [InlineData("eng", "en")]
    [InlineData("en", "en")]
    [InlineData("fra", "fr")]
    [InlineData("fre", "fr")]
    [InlineData("ger", "de")]
    [InlineData("por", "pt-pt")]
    [InlineData("pob", "pt-br")]
    [InlineData("chi", "zh-cn")]
    [InlineData("English", "en")]
    [InlineData("auto", null)]
    [InlineData("none", null)]
    [InlineData("xx-nope", null)]
    [InlineData("", null)]
    public void Language_codes_become_opensubtitles_codes(string code, string? expected) => Assert.Equal(expected, SubtitleLanguages.ToOpenSubtitles(code));

    [Fact]
    public void The_languages_asked_for_follow_the_settings()
    {
        Assert.Equal(["en", "fr"], SubtitleLanguages.ToAskFor("eng,fra,eng", "deu"));
        Assert.Equal(["de"], SubtitleLanguages.ToAskFor("auto", "deu"));
        Assert.Equal(["en"], SubtitleLanguages.ToAskFor("auto", "auto"));
        Assert.Equal(["en"], SubtitleLanguages.ToAskFor("auto", "none"));
        Assert.Equal("eng", SubtitleLanguages.ForPlayer("en"));
        Assert.Equal("por", SubtitleLanguages.ForPlayer("pt-br"));
        Assert.Equal("Portuguese (Brazil)", SubtitleLanguages.Name("pt-br"));
        Assert.Equal("French", SubtitleLanguages.Name("fr"));
    }

    // ---- where downloads go ----

    private string FilmFile(string folder, string name = "Sample Film (1979).mkv")
    {
        string dir = Path.Combine(_scratch, folder);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public void Beside_the_film_only_when_allowed()
    {
        string film = FilmFile("films");
        var files = new SubtitleFiles(Path.Combine(_scratch, "Maru", "subtitles"));

        var own = files.Save(film, 42, "en", SubtitleFixtures.Srt, besideFilm: false)!;
        Assert.False(own.BesideFilm);
        Assert.Equal(Path.Combine(_scratch, "Maru", "subtitles", "42", "Sample Film (1979).en.srt"), own.Path);
        Assert.Null(own.Note);
        Assert.False(File.Exists(Path.Combine(_scratch, "films", "Sample Film (1979).en.srt")));
        Assert.Equal([own.Path], files.KeptFor(42));
        Assert.Empty(files.KeptFor(43));

        var beside = files.Save(film, 42, "en", SubtitleFixtures.Srt, besideFilm: true)!;
        Assert.True(beside.BesideFilm);
        Assert.Equal(Path.Combine(_scratch, "films", "Sample Film (1979).en.srt"), beside.Path);
        Assert.Equal(SubtitleFixtures.Srt, File.ReadAllBytes(beside.Path));
        Assert.Equal(files.PlannedPath(film, 42, "en", besideFilm: true), beside.Path);
        Assert.Equal(files.PlannedPath(film, 42, "en", besideFilm: false), own.Path);
    }

    [Fact]
    public void Nothing_beside_a_film_is_ever_replaced()
    {
        string film = FilmFile("films2");
        string mine = Path.Combine(_scratch, "films2", "Sample Film (1979).en.srt");
        File.WriteAllText(mine, "the owner's own subtitle");
        var files = new SubtitleFiles(Path.Combine(_scratch, "own"));
        var saved = files.Save(film, 7, "en", SubtitleFixtures.Srt, besideFilm: true)!;
        Assert.Equal(Path.Combine(_scratch, "films2", "Sample Film (1979).en.2.srt"), saved.Path);
        Assert.Equal("the owner's own subtitle", File.ReadAllText(mine));
        Assert.Equal("en", SubtitleFiles.LanguageOf(saved.Path));
        Assert.Equal("pt-br", SubtitleFiles.LanguageOf(@"C:\x\Film.pt-br.srt"));
    }

    [Fact]
    public void A_film_folder_that_cannot_be_written_keeps_it_in_the_own_folder_and_says_so()
    {
        // A folder that is gone (a drive unplugged, a share without rights) cannot be written to.
        string film = Path.Combine(_scratch, "not-there", "Sample Film (1979).mkv");
        var files = new SubtitleFiles(Path.Combine(_scratch, "own"), ListSink.Logger(_log));
        var saved = files.Save(film, 9, "fr", SubtitleFixtures.Srt, besideFilm: true)!;
        Assert.False(saved.BesideFilm);
        Assert.Equal(Path.Combine(_scratch, "own", "9", "Sample Film (1979).fr.srt"), saved.Path);
        Assert.Equal("The film's folder cannot be written to, so Maru keeps this subtitle in its own folder.", saved.Note);
        Assert.Contains(_log, l => l.Contains("the film's folder cannot be written", StringComparison.Ordinal));
    }

    [Fact]
    public void A_read_only_subtitle_beside_the_film_is_left_alone()
    {
        string film = FilmFile("films3");
        string existing = Path.Combine(_scratch, "films3", "Sample Film (1979).en.srt");
        File.WriteAllText(existing, "kept");
        File.SetAttributes(existing, FileAttributes.ReadOnly);
        try
        {
            var saved = new SubtitleFiles(Path.Combine(_scratch, "own")).Save(film, 3, "en", SubtitleFixtures.Srt, besideFilm: true)!;
            Assert.NotEqual(existing, saved.Path);
            Assert.Equal("kept", File.ReadAllText(existing));
        }
        finally { File.SetAttributes(existing, FileAttributes.Normal); }
    }

    // ---- the finder and auto-fetch ----

    [Fact]
    public async Task Finder_ranks_and_saves_by_the_rules()
    {
        var http = new ScriptedHttp()
            .Fixture(HttpMethod.Get, "moviehash=", "search-hash.json")
            .Fixture(HttpMethod.Get, "tmdb_id=", "search-tmdb.json")
            .Fixture(HttpMethod.Post, "/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        string film = FilmFile("films4");
        var finder = new SubtitleFinder(Client(http), new SubtitleFiles(Path.Combine(_scratch, "own")), ListSink.Logger(_log), _ => "8e245d9679d31e12");
        var target = new SubtitleTarget(5, film, "Sample Film") { TmdbId = 348, Year = 1979 };
        var found = await finder.FindAsync(target, new SubtitlePreferences { Languages = ["en", "fr"] });
        Assert.Equal([9001L, 9002, 9003, 9004], found.Results.Select(r => r.FileId));

        var fetched = await finder.FetchAsync(target, found.Results[0], new SubtitlePreferences { SaveBesideFilm = false });
        Assert.Equal(SubtitleProblem.None, fetched.Problem);
        Assert.Equal(Path.Combine(_scratch, "own", "5", "Sample Film (1979).en.srt"), fetched.Saved!.Path);
        Assert.Equal(2, fetched.Quota!.Remaining);
    }

    [Fact]
    public async Task Auto_fetch_asks_by_hash_only_and_downloads_only_a_match()
    {
        var none = new ScriptedHttp().Fixture(HttpMethod.Get, "subtitles?", "search-tmdb.json");
        string film = FilmFile("films5");
        var finder = new SubtitleFinder(Client(none), new SubtitleFiles(Path.Combine(_scratch, "own")), ListSink.Logger(_log), _ => "8e245d9679d31e12");
        var target = new SubtitleTarget(6, film, "Sample Film") { TmdbId = 348 };
        Assert.Null(await finder.AutoFetchAsync(target, "en", new SubtitlePreferences()));
        Assert.Single(none.Seen);
        Assert.DoesNotContain("tmdb_id", none.Seen[0].Uri.Query);
        Assert.DoesNotContain(none.Seen, s => s.Method == HttpMethod.Post);

        var match = new ScriptedHttp()
            .Fixture(HttpMethod.Get, "subtitles?", "search-hash.json")
            .Fixture(HttpMethod.Post, "/download", "download.json")
            .File("SAMPLE-TEMPORARY-LINK", SubtitleFixtures.Srt);
        var finder2 = new SubtitleFinder(Client(match), new SubtitleFiles(Path.Combine(_scratch, "own")), ListSink.Logger(_log), _ => "8e245d9679d31e12");
        var fetch = await finder2.AutoFetchAsync(target, "en", new SubtitlePreferences { PreferHearingImpaired = true });
        Assert.Equal(9001, fetch!.Result!.FileId); // downloads first, then the SDH preference
        Assert.Equal("{\"file_id\":9001}", match.Seen.Single(s => s.Method == HttpMethod.Post).Body);

        // No hash (a small or unreadable file): nothing asked.
        var noHash = new ScriptedHttp();
        var finder3 = new SubtitleFinder(Client(noHash), new SubtitleFiles(Path.Combine(_scratch, "own")), ListSink.Logger(_log), _ => null);
        Assert.Null(await finder3.AutoFetchAsync(target, "en", new SubtitlePreferences()));
        Assert.Empty(noHash.Seen);
    }

    private static MediaTrack Sub(int id, string? lang, bool forced = false) => new(id, TrackKind.Subtitle, null, lang, "subrip", false, forced, false, false, null);

    [Fact]
    public void Auto_fetch_rules()
    {
        var on = new SubtitlePreferences { AutoFetch = true, PreferredSubtitleLanguage = "eng" };
        Assert.Equal("en", AutoFetchRule.Decide(on, false, [Sub(1, "deu")], true, null, Start).Language);
        Assert.Equal("en", AutoFetchRule.Decide(on, false, [], true, null, Start).Language);
        // A forced track only (signs) is not subtitles for the film.
        Assert.Equal("en", AutoFetchRule.Decide(on, false, [Sub(1, "eng", forced: true)], true, null, Start).Language);

        Assert.Null(AutoFetchRule.Decide(on with { AutoFetch = false }, false, [], true, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on, isExtra: true, [], true, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on, false, [Sub(1, "eng")], true, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on, false, [Sub(1, "en")], true, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on, false, [], hasKey: false, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on, false, [], true, new SubtitleQuota(0, Start.AddHours(2), Start), Start).Language);
        Assert.Equal("en", AutoFetchRule.Decide(on, false, [], true, new SubtitleQuota(0, Start.AddHours(2), Start), Start.AddHours(3)).Language);
        // Off, or no language chosen anywhere: nothing.
        Assert.Null(AutoFetchRule.Decide(on with { PreferredSubtitleLanguage = "none" }, false, [], true, null, Start).Language);
        Assert.Null(AutoFetchRule.Decide(on with { PreferredSubtitleLanguage = "auto" }, false, [], true, null, Start).Language);
        // "auto" with download languages set: the first of them.
        Assert.Equal("fr", AutoFetchRule.Decide(on with { PreferredSubtitleLanguage = "auto", DownloadLanguagesSetting = "fra,eng" }, false, [], true, null, Start).Language);
        Assert.Equal("the file already has English subtitles", AutoFetchRule.Decide(on, false, [Sub(1, "eng")], true, null, Start).Why);
    }
}
