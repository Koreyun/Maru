using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Couch.Core.Logging;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace Couch.Media.Metadata;

/// <summary>
/// The TMDB key and language. The key is never in the repository: on a development PC it lives
/// in dotnet user-secrets for Couch.Media,
///   dotnet user-secrets set "Tmdb:ApiKey" "&lt;key&gt;" --project src/Couch.Media
/// and either a v3 API key or a v4 read access token (starts "eyJ") works.
/// TMDB's terms ask for attribution in the app ("This product uses the TMDB API but is not
/// endorsed or certified by TMDB") — the Shell's about screen must show it.
/// </summary>
public sealed record TmdbOptions
{
    public const string Section = "Tmdb";

    public string? ApiKey { get; init; }

    /// <summary>Language of titles and overviews, as TMDB writes it ("en-US", "de-DE").</summary>
    public string Language { get; init; } = "en-US";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Whose certifications are shown when nothing else is set: Canada (G, PG, 14A, 18A, R).</summary>
    public const string DefaultRegion = "CA";

    /// <summary>
    /// Whose certification a film or show shows ("CA": PG, 14A, 18A; "US": PG-13, R): the
    /// RatingCountry setting (passed in by the scan), else Tmdb:Region, else Canada. When TMDB
    /// has none for that country, the US one is used.
    /// </summary>
    public string? Region { get; init; }

    public string CertificationCountry => Region is { Length: 2 } r ? r.ToUpperInvariant() : DefaultRegion;

    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    public static TmdbOptions FromConfiguration(IConfiguration config)
    {
        var s = config.GetSection(Section);
        return new TmdbOptions
        {
            ApiKey = s["ApiKey"],
            Language = s["Language"] is { Length: > 0 } l ? l : "en-US",
            Region = s["Region"] is { Length: > 0 } region ? region : null,
        };
    }

    /// <summary>This PC's user-secrets for Couch.Media (empty on a PC without the SDK's secrets folder).</summary>
    public static IConfiguration UserSecrets() =>
        new ConfigurationBuilder().AddUserSecrets(typeof(TmdbOptions).Assembly, optional: true).Build();

    /// <summary>
    /// Couch's own TMDB key, built into the app the way Kodi ships its scrapers' key, so films
    /// get details without the person registering anything. Empty unless a build supplies
    /// one. A key the person saves in
    /// Settings always wins over it.
    ///
    /// The value is NOT in the source: a build injects it from the MSBuild property
    /// MaruTmdbKey (the MARU_TMDB_KEY environment variable, or a git-ignored
    /// Directory.Build.local.props), which stamps it into this assembly's metadata. A build
    /// without it has no built-in key. See docs/API-KEYS.md.
    /// </summary>
    public static readonly string BuiltInApiKey =
        typeof(TmdbOptions).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TmdbBuiltInKey")?.Value ?? "";

    /// <summary>Where the key in use came from (for the log; never the key itself).</summary>
    public string KeySource { get; init; } = "none";

    /// <summary>
    /// The key to use, in order: the one the person saved in Settings (the key store), Couch's
    /// built-in key, the developer's user-secrets, else none (offline: names from files, local artwork).
    /// </summary>
    public static TmdbOptions Resolve(Couch.Core.Secrets.IApiKeys store, IConfiguration? userSecrets, string? builtInKey = null)
    {
        builtInKey ??= BuiltInApiKey;
        var fromSecrets = userSecrets is null ? new TmdbOptions() : FromConfiguration(userSecrets);
        if (store.Get(Couch.Core.Secrets.ApiKeyNames.Tmdb) is { Length: > 0 } saved)
            return fromSecrets with { ApiKey = saved, KeySource = "saved in Settings" };
        if (!string.IsNullOrWhiteSpace(builtInKey))
            return fromSecrets with { ApiKey = builtInKey.Trim(), KeySource = "built in" };
        if (fromSecrets.HasKey) return fromSecrets with { KeySource = "user-secrets" };
        return fromSecrets with { ApiKey = null, KeySource = "none" };
    }
}

/// <summary>
/// TMDB's v3 API: search/movie, search/tv and tv/{id}/season/{n}. The HttpClient is passed in
/// so the host owns its lifetime and tests can answer from recorded JSON.
/// </summary>
public sealed class TmdbClient(HttpClient http, TmdbOptions options, ILogger log) : IMetadataClient
{
    public static readonly Uri BaseAddress = new("https://api.themoviedb.org/3/");
    public const string ImageBase = "https://image.tmdb.org/t/p/";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public bool IsAvailable => options.HasKey;

    public async Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string?> { ["query"] = title, ["include_adult"] = "false", ["year"] = year?.ToString(CultureInfo.InvariantCulture) };
        var page = await GetAsync<SearchPage<MovieResult>>("search/movie", query, ct);
        var best = Pick(page?.Results ?? [], title, year, r => [r.Title, r.OriginalTitle], r => YearOf(r.ReleaseDate));
        if (best is null && year is not null)
        {
            // A wrong year in the file name ("Alien (1978)") should not hide the film.
            page = await GetAsync<SearchPage<MovieResult>>("search/movie", query.Where(kv => kv.Key != "year").ToDictionary(), ct);
            best = Pick(page?.Results ?? [], title, year, r => [r.Title, r.OriginalTitle], r => YearOf(r.ReleaseDate));
        }
        log.Line($"tmdb: film \"{title}\"{(year is { } y ? $" ({y})" : "")} -> " + (best is null ? "no match" : $"{best.Id} \"{best.Title}\" ({best.ReleaseDate})"));
        return best is null ? null : new RemoteFilm(best.Id, best.Title ?? title, YearOf(best.ReleaseDate), Blank(best.Overview),
            Image("w500", best.PosterPath), Image("w1280", best.BackdropPath)) { Genres = TmdbGenres.Film(best.GenreIds) };
    }

    public async Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string?> { ["query"] = title, ["include_adult"] = "false", ["first_air_date_year"] = year?.ToString(CultureInfo.InvariantCulture) };
        var page = await GetAsync<SearchPage<TvResult>>("search/tv", query, ct);
        var best = Pick(page?.Results ?? [], title, year, r => [r.Name, r.OriginalName], r => YearOf(r.FirstAirDate));
        if (best is null && year is not null)
        {
            // As for a film: a wrong year in the folder's name should not hide the show.
            page = await GetAsync<SearchPage<TvResult>>("search/tv", query.Where(kv => kv.Key != "first_air_date_year").ToDictionary(), ct);
            best = Pick(page?.Results ?? [], title, year, r => [r.Name, r.OriginalName], r => YearOf(r.FirstAirDate));
        }
        log.Line($"tmdb: show \"{title}\"{(year is { } y ? $" ({y})" : "")} -> " + (best is null ? "no match" : $"{best.Id} \"{best.Name}\" ({best.FirstAirDate})"));
        return best is null ? null : new RemoteShow(best.Id, best.Name ?? title, YearOf(best.FirstAirDate), Blank(best.Overview),
            Image("w500", best.PosterPath), Image("w1280", best.BackdropPath)) { Genres = TmdbGenres.Show(best.GenreIds) };
    }

    /// <summary>The most results Identify shows: TMDB's first page.</summary>
    public const int SearchLimit = 20;

    public async Task<IReadOnlyList<RemoteFilm>> SearchFilmsAsync(string query, int? year, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var q = new Dictionary<string, string?> { ["query"] = query.Trim(), ["include_adult"] = "false", ["year"] = year?.ToString(CultureInfo.InvariantCulture) };
        var page = await GetAsync<SearchPage<MovieResult>>("search/movie", q, ct);
        // A year that is off (a re-release, a wrong guess) should not leave the list empty.
        if (year is not null && (page?.Results ?? []).Count == 0)
            page = await GetAsync<SearchPage<MovieResult>>("search/movie", q.Where(kv => kv.Key != "year").ToDictionary(), ct);
        var list = (page?.Results ?? []).Take(SearchLimit).Select(r => Film(r, query)).ToList();
        log.Line($"tmdb: search films \"{query}\"{(year is { } y ? $" ({y})" : "")} -> {list.Count} result(s)");
        return list;
    }

    public async Task<IReadOnlyList<RemoteShow>> SearchShowsAsync(string query, int? year, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var q = new Dictionary<string, string?> { ["query"] = query.Trim(), ["include_adult"] = "false", ["first_air_date_year"] = year?.ToString(CultureInfo.InvariantCulture) };
        var page = await GetAsync<SearchPage<TvResult>>("search/tv", q, ct);
        if (year is not null && (page?.Results ?? []).Count == 0)
            page = await GetAsync<SearchPage<TvResult>>("search/tv", q.Where(kv => kv.Key != "first_air_date_year").ToDictionary(), ct);
        var list = (page?.Results ?? []).Take(SearchLimit).Select(r => Show(r, query)).ToList();
        log.Line($"tmdb: search shows \"{query}\"{(year is { } y ? $" ({y})" : "")} -> {list.Count} result(s)");
        return list;
    }

    public async Task<RemoteFilm?> GetFilmAsync(int tmdbId, CancellationToken ct = default)
    {
        string? body = await GetTextAsync($"movie/{tmdbId}", new Dictionary<string, string?>(), ct);
        var film = body is null ? null : ParseFilm(body);
        log.Line($"tmdb: film {tmdbId} -> " + (film is null ? "not found" : $"\"{film.Title}\" ({film.Year?.ToString(CultureInfo.InvariantCulture) ?? "no year"})"));
        return film;
    }

    public async Task<RemoteShow?> GetShowAsync(int tmdbId, CancellationToken ct = default)
    {
        string? body = await GetTextAsync($"tv/{tmdbId}", new Dictionary<string, string?>(), ct);
        var show = body is null ? null : ParseShow(body);
        log.Line($"tmdb: show {tmdbId} -> " + (show is null ? "not found" : $"\"{show.Title}\" ({show.Year?.ToString(CultureInfo.InvariantCulture) ?? "no year"})"));
        return show;
    }

    public async Task<RemoteFilm?> FindFilmByImdbAsync(string imdbId, CancellationToken ct = default)
    {
        var found = await FindByImdbAsync(imdbId, ct);
        var film = found?.MovieResults?.FirstOrDefault() is { } r ? Film(r, r.Title ?? imdbId) : null;
        log.Line($"tmdb: IMDb {imdbId} -> " + (film is null ? "no film" : $"film {film.TmdbId} \"{film.Title}\""));
        return film;
    }

    public async Task<RemoteShow?> FindShowByImdbAsync(string imdbId, CancellationToken ct = default)
    {
        var found = await FindByImdbAsync(imdbId, ct);
        var show = found?.TvResults?.FirstOrDefault() is { } r ? Show(r, r.Name ?? imdbId) : null;
        log.Line($"tmdb: IMDb {imdbId} -> " + (show is null ? "no show" : $"show {show.TmdbId} \"{show.Title}\""));
        return show;
    }

    private Task<FindResult?> FindByImdbAsync(string imdbId, CancellationToken ct) =>
        GetAsync<FindResult>($"find/{Uri.EscapeDataString(imdbId.Trim())}", new Dictionary<string, string?> { ["external_source"] = "imdb_id" }, ct);

    private static RemoteFilm Film(MovieResult r, string fallback) =>
        new(r.Id, r.Title ?? fallback, YearOf(r.ReleaseDate), Blank(r.Overview), Image("w500", r.PosterPath), Image("w1280", r.BackdropPath))
        { Genres = TmdbGenres.Film(r.GenreIds) };

    private static RemoteShow Show(TvResult r, string fallback) =>
        new(r.Id, r.Name ?? fallback, YearOf(r.FirstAirDate), Blank(r.Overview), Image("w500", r.PosterPath), Image("w1280", r.BackdropPath))
        { Genres = TmdbGenres.Show(r.GenreIds) };

    /// <summary>movie/{id}: the film itself (its genres come as objects there, not ids).</summary>
    public static RemoteFilm? ParseFilm(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) || !id.TryGetInt32(out int tmdb)) return null;
            return new RemoteFilm(tmdb, Text(root, "title") ?? "", YearOf(Text(root, "release_date")), Blank(Text(root, "overview")),
                Image("w500", Text(root, "poster_path")), Image("w1280", Text(root, "backdrop_path"))) { Genres = GenreNames(root) };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>tv/{id}: the show itself.</summary>
    public static RemoteShow? ParseShow(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) || !id.TryGetInt32(out int tmdb)) return null;
            return new RemoteShow(tmdb, Text(root, "name") ?? "", YearOf(Text(root, "first_air_date")), Blank(Text(root, "overview")),
                Image("w500", Text(root, "poster_path")), Image("w1280", Text(root, "backdrop_path"))) { Genres = GenreNames(root) };
        }
        catch (JsonException) { return null; }
    }

    private static IReadOnlyList<string> GenreNames(JsonElement root) =>
        root.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array
            ? [.. g.EnumerateArray().Select(x => Blank(Text(x, "name"))).OfType<string>().Distinct()]
            : [];

    public async Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default)
    {
        var s = await GetAsync<SeasonResult>($"tv/{showId}/season/{season}", new Dictionary<string, string?>(), ct);
        var episodes = (s?.Episodes ?? [])
            .Select(e => new RemoteEpisode(e.SeasonNumber, e.EpisodeNumber, Blank(e.Name), Blank(e.Overview), Image("w300", e.StillPath),
                DateOnly.TryParseExact(e.AirDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null))
            .ToList();
        log.Line($"tmdb: show {showId} season {season} -> {episodes.Count} episode(s)");
        return episodes;
    }

    public async Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default)
    {
        string? body = await GetTextAsync($"movie/{tmdbId}", new Dictionary<string, string?> { ["append_to_response"] = "release_dates,credits,images", ["include_image_language"] = LogoLanguages }, ct);
        var extras = body is null ? null : ParseFilmExtras(body, options.CertificationCountry);
        log.Line($"tmdb: film {tmdbId} details -> " + (extras is null ? "none" : $"{extras.Certification?.Badge ?? "no certification"}, {extras.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture) ?? "?"} min, collection {extras.CollectionName ?? "none"}"));
        return extras;
    }

    public async Task<RemoteExtras?> GetShowExtrasAsync(int tmdbId, CancellationToken ct = default)
    {
        string? body = await GetTextAsync($"tv/{tmdbId}", new Dictionary<string, string?> { ["append_to_response"] = "content_ratings,credits,images,external_ids", ["include_image_language"] = LogoLanguages }, ct);
        var extras = body is null ? null : ParseShowExtras(body, options.CertificationCountry);
        log.Line($"tmdb: show {tmdbId} details -> " + (extras is null ? "none" : extras.Certification?.Badge ?? "no certification"));
        return extras;
    }

    /// <summary>The logos asked for: English ones, then those with no words to translate.</summary>
    internal const string LogoLanguages = "en,null";

    /// <summary>
    /// The title's logo from images.logos (visual upgrade 3): English first, then one with no
    /// language; within those the best voted, then the widest. Drawn at w500, a PNG with
    /// transparency, as Home and the details pages show it. Null when there is none.
    /// </summary>
    internal static string? Logo(JsonElement root)
    {
        if (!root.TryGetProperty("images", out var images) || !images.TryGetProperty("logos", out var logos) || logos.ValueKind != JsonValueKind.Array) return null;
        var best = logos.EnumerateArray()
            .Select(l => (Path: Text(l, "file_path"), Lang: Text(l, "iso_639_1"),
                Votes: l.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0,
                Width: l.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 0))
            .Where(l => !string.IsNullOrEmpty(l.Path) && (l.Lang is null or "en"))
            .OrderBy(l => l.Lang == "en" ? 0 : 1).ThenByDescending(l => l.Votes).ThenByDescending(l => l.Width)
            .FirstOrDefault();
        return Image("w500", best.Path);
    }

    /// <summary>Countries tried, in order, for a certification: the viewer's (Canada by default), then the US.</summary>
    internal static IEnumerable<string> CertificationOrder(string country) => new[] { country, "US" }.Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// movie/{id}?append_to_response=release_dates,credits: runtime, imdb_id,
    /// belongs_to_collection, the certification (release_dates: per country, a list of releases;
    /// the theatrical one (type 3) first, then any with a certification), and the first five of the cast.
    /// </summary>
    public static RemoteExtras? ParseFilmExtras(string json, string country)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            Couch.Core.Browse.AgeRating? cert = null;
            if (root.TryGetProperty("release_dates", out var rd) && rd.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var want in CertificationOrder(country))
                {
                    foreach (var r in results.EnumerateArray())
                    {
                        if (!string.Equals(Text(r, "iso_3166_1"), want, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!r.TryGetProperty("release_dates", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                        var releases = list.EnumerateArray().Select(x => (Type: x.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0, Cert: Text(x, "certification")))
                            .Where(x => !string.IsNullOrWhiteSpace(x.Cert)).OrderBy(x => x.Type == 3 ? 0 : 1).ToList();
                        foreach (var rel in releases)
                            if (Couch.Core.Browse.AgeRatings.Certification(want, rel.Cert) is { } c) { cert = c; break; }
                    }
                    if (cert is not null) break;
                }
            }
            int? collectionId = null;
            string? collectionName = null;
            if (root.TryGetProperty("belongs_to_collection", out var col) && col.ValueKind == JsonValueKind.Object)
            {
                collectionId = col.TryGetProperty("id", out var cid) && cid.ValueKind == JsonValueKind.Number ? cid.GetInt32() : null;
                collectionName = Blank(Text(col, "name"));
            }
            return new RemoteExtras(PositiveInt(root, "runtime"), cert, Cast(root), collectionId, collectionName, Logo(root), ImdbScores.ValidId(Text(root, "imdb_id")));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>tv/{id}?append_to_response=content_ratings,credits,external_ids: a typical episode's length, the certification per country, the cast, the IMDb id.</summary>
    public static RemoteExtras? ParseShowExtras(string json, string country)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            Couch.Core.Browse.AgeRating? cert = null;
            if (root.TryGetProperty("content_ratings", out var cr) && cr.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var want in CertificationOrder(country))
                {
                    foreach (var r in results.EnumerateArray())
                        if (string.Equals(Text(r, "iso_3166_1"), want, StringComparison.OrdinalIgnoreCase) && Couch.Core.Browse.AgeRatings.Certification(want, Text(r, "rating")) is { } c) { cert = c; break; }
                    if (cert is not null) break;
                }
            }
            int? runtime = root.TryGetProperty("episode_run_time", out var ert) && ert.ValueKind == JsonValueKind.Array
                ? ert.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.GetInt32() > 0).Select(x => (int?)x.GetInt32()).FirstOrDefault()
                : null;
            string? imdb = root.TryGetProperty("external_ids", out var ids) ? Text(ids, "imdb_id") : null;
            return new RemoteExtras(runtime, cert, Cast(root), LogoUrl: Logo(root), ImdbId: ImdbScores.ValidId(imdb));
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? PositiveInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) && i > 0 ? i : null;

    /// <summary>The cast shown on a details page.</summary>
    public const int CastShown = 5;

    private static IReadOnlyList<string> Cast(JsonElement root)
    {
        if (!root.TryGetProperty("credits", out var credits) || !credits.TryGetProperty("cast", out var cast) || cast.ValueKind != JsonValueKind.Array) return [];
        return [.. cast.EnumerateArray().Select(c => Blank(Text(c, "name"))).OfType<string>().Distinct().Take(CastShown)];
    }

    // ---- choosing a result ----

    /// <summary>
    /// TMDB orders by popularity. Prefer an exact title, then the year (one year either way:
    /// release dates differ by country), and keep TMDB's order between equals.
    /// </summary>
    internal static T? Pick<T>(IReadOnlyList<T> results, string title, int? year, Func<T, string?[]> titles, Func<T, int?> yearOf) where T : class
    {
        if (results.Count == 0) return null;
        string want = Normalize(title);
        int Score(T r)
        {
            int score = 0;
            if (titles(r).Any(t => t is not null && Normalize(t) == want)) score += 2;
            if (year is { } y && yearOf(r) is { } ry)
            {
                if (ry == y) score += 2;
                else if (Math.Abs(ry - y) == 1) score += 1;
            }
            return score;
        }
        var scored = results.Select((r, i) => (r, i, s: Score(r))).ToList();
        // With a year to go on, a result that matches neither the title nor the year is not a match.
        var best = scored.OrderByDescending(x => x.s).ThenBy(x => x.i).First();
        if (year is not null && best.s == 0) return null;
        return best.r;
    }

    internal static string Normalize(string s)
    {
        var decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (c == '&') sb.Append("and");
        }
        string n = sb.ToString();
        return n.StartsWith("the", StringComparison.Ordinal) && n.Length > 3 ? n[3..] : n;
    }

    // ---- HTTP ----

    private async Task<T?> GetAsync<T>(string path, IReadOnlyDictionary<string, string?> query, CancellationToken ct) where T : class
    {
        string? body = await GetTextAsync(path, query, ct);
        if (body is null) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(body, Json);
        }
        catch (JsonException ex)
        {
            throw new MetadataUnavailableException("TMDB sent something that is not the expected JSON", ex);
        }
    }

    /// <summary>One GET to TMDB: the body, or null on 404; throws MetadataUnavailableException when TMDB cannot be asked.</summary>
    private async Task<string?> GetTextAsync(string path, IReadOnlyDictionary<string, string?> query, CancellationToken ct)
    {
        if (!options.HasKey) throw new MetadataUnavailableException("no TMDB key configured");

        bool bearer = options.ApiKey!.StartsWith("eyJ", StringComparison.Ordinal);
        var q = query.Where(kv => kv.Value is not null).Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}").ToList();
        q.Add("language=" + Uri.EscapeDataString(options.Language));
        if (!bearer) q.Add("api_key=" + Uri.EscapeDataString(options.ApiKey));
        var uri = new Uri(BaseAddress, path + "?" + string.Join('&', q));

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (bearer) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, timeout.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new MetadataUnavailableException($"TMDB cannot be reached: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new MetadataUnavailableException($"TMDB did not answer within {options.Timeout.TotalSeconds:0} s", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new MetadataUnavailableException($"TMDB rejected the key ({(int)response.StatusCode})");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new MetadataUnavailableException("TMDB asked to slow down (429)");
            if (!response.IsSuccessStatusCode)
                throw new MetadataUnavailableException($"TMDB answered {(int)response.StatusCode}");

            return await response.Content.ReadAsStringAsync(ct);
        }
    }

    private static string? Image(string size, string? path) => string.IsNullOrEmpty(path) ? null : ImageBase + size + path;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    internal static int? YearOf(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int y) ? y : null;

    // ---- TMDB's JSON ----

    private sealed record SearchPage<T>([property: JsonPropertyName("results")] List<T>? Results);

    private sealed record MovieResult(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("original_title")] string? OriginalTitle,
        [property: JsonPropertyName("release_date")] string? ReleaseDate,
        [property: JsonPropertyName("overview")] string? Overview,
        [property: JsonPropertyName("poster_path")] string? PosterPath,
        [property: JsonPropertyName("backdrop_path")] string? BackdropPath,
        [property: JsonPropertyName("genre_ids")] List<int>? GenreIds = null);

    private sealed record TvResult(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("original_name")] string? OriginalName,
        [property: JsonPropertyName("first_air_date")] string? FirstAirDate,
        [property: JsonPropertyName("overview")] string? Overview,
        [property: JsonPropertyName("poster_path")] string? PosterPath,
        [property: JsonPropertyName("backdrop_path")] string? BackdropPath,
        [property: JsonPropertyName("genre_ids")] List<int>? GenreIds = null);

    private sealed record FindResult(
        [property: JsonPropertyName("movie_results")] List<MovieResult>? MovieResults,
        [property: JsonPropertyName("tv_results")] List<TvResult>? TvResults);

    private sealed record SeasonResult([property: JsonPropertyName("episodes")] List<EpisodeResult>? Episodes);

    private sealed record EpisodeResult(
        [property: JsonPropertyName("season_number")] int SeasonNumber,
        [property: JsonPropertyName("episode_number")] int EpisodeNumber,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("overview")] string? Overview,
        [property: JsonPropertyName("still_path")] string? StillPath,
        [property: JsonPropertyName("air_date")] string? AirDate);
}

/// <summary>
/// TMDB's genre ids (search results carry ids only). The ids and English names are TMDB's
/// fixed lists (genre/movie/list and genre/tv/list), kept here so a match needs no extra
/// request; an id TMDB adds later is skipped until it is listed.
/// </summary>
public static class TmdbGenres
{
    private static readonly Dictionary<int, string> Films = new()
    {
        [28] = "Action", [12] = "Adventure", [16] = "Animation", [35] = "Comedy", [80] = "Crime", [99] = "Documentary",
        [18] = "Drama", [10751] = "Family", [14] = "Fantasy", [36] = "History", [27] = "Horror", [10402] = "Music",
        [9648] = "Mystery", [10749] = "Romance", [878] = "Science Fiction", [10770] = "TV Movie", [53] = "Thriller",
        [10752] = "War", [37] = "Western",
    };

    private static readonly Dictionary<int, string> Shows = new()
    {
        [10759] = "Action & Adventure", [16] = "Animation", [35] = "Comedy", [80] = "Crime", [99] = "Documentary",
        [18] = "Drama", [10751] = "Family", [10762] = "Kids", [9648] = "Mystery", [10763] = "News", [10764] = "Reality",
        [10765] = "Sci-Fi & Fantasy", [10766] = "Soap", [10767] = "Talk", [10768] = "War & Politics", [37] = "Western",
    };

    public static IReadOnlyList<string> Film(IEnumerable<int>? ids) => Names(ids, Films);

    public static IReadOnlyList<string> Show(IEnumerable<int>? ids) => Names(ids, Shows);

    private static List<string> Names(IEnumerable<int>? ids, Dictionary<int, string> table) =>
        [.. (ids ?? []).Select(i => table.GetValueOrDefault(i)).OfType<string>().Distinct()];
}
