using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Core.Settings;
using Couch.Media.Data;
using Couch.Media.Subtitles;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The subtitle search for the running shell: one OpenSubtitles client (one rate gate and one
/// quota for the whole shell), its key read again for every request from the key store, then
/// the developer's user-secrets (the optional account the same way), downloads kept in
/// %LOCALAPPDATA%\Maru\subtitles, and the subtitle settings read when a search starts.
/// </summary>
public static class SubtitleServices
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly object Gate = new();
    private static SubtitleFinder? _finder;

    /// <summary>Set in tests and captures: the finder to use instead of the real one.</summary>
    public static SubtitleFinder? Override { get; set; }

    /// <summary>Set in tests and captures: the preferences to use instead of the settings file.</summary>
    public static SubtitlePreferences? PreferencesOverride { get; set; }

    private static IAppPaths Paths() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
        ? Couch.Platform.Windows.WindowsAppPaths.Create()
        : new AppPaths(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The shell's finder, made the first time it is needed.</summary>
    public static SubtitleFinder Finder(ILogger log)
    {
        if (Override is { } o) return o;
        lock (Gate)
        {
            if (_finder is not null) return _finder;
            var store = Settings.ApiKeyAccess.Store();
            IConfiguration secrets = Settings.ApiKeyAccess.UserSecrets();
            string? Key(string name) => store.Get(name) is { Length: > 0 } saved ? saved : secrets[name];
            var credentials = new OpenSubtitlesCredentials(() => Key(ApiKeyNames.OpenSubtitles),
                () => Key(ApiKeyNames.OpenSubtitlesUsername), () => Key(ApiKeyNames.OpenSubtitlesPassword));
            string folder = Path.Combine(Paths().DataDirectory, "subtitles");
            string agent = OpenSubtitlesClient.UserAgentFor(Couch.Core.Brand.AppName, typeof(SubtitleServices).Assembly.GetName().Version);
            var client = new OpenSubtitlesClient(Http, credentials, agent, log, new SubtitleQuotaStore(Path.Combine(folder, "quota.json")));
            // Where the key comes from, never the key.
            string origin = store.Get(ApiKeyNames.OpenSubtitles) is { Length: > 0 } ? "the key store"
                : !string.IsNullOrWhiteSpace(secrets[ApiKeyNames.OpenSubtitles]) ? "user-secrets" : "not set";
            log.Line($"subtitles: OpenSubtitles key: {origin}; account: {(credentials.Account is null ? "none" : "set")}; kept in {folder}");
            _finder = new SubtitleFinder(client, new SubtitleFiles(folder, log), log);
            return _finder;
        }
    }

    /// <summary>The subtitle settings as they are now (CouchSettings.Subtitles.cs and the subtitle language).</summary>
    public static SubtitlePreferences Preferences(ILogger log)
    {
        if (PreferencesOverride is { } p) return p;
        CouchSettings s;
        try { s = new SettingsLoader(new PhysicalFileSystem(), Paths()).Load().Settings; }
        catch (Exception ex)
        {
            log.Warn($"subtitles: settings could not be read ({ex.Message}); defaults");
            s = new CouchSettings();
        }
        return From(s);
    }

    public static SubtitlePreferences From(CouchSettings s) => new()
    {
        Languages = SubtitleLanguages.ToAskFor(s.SubtitleDownloadLanguages, s.PreferredSubtitleLanguage),
        PreferHearingImpaired = s.PreferHearingImpairedSubtitles,
        SaveBesideFilm = s.SaveSubtitlesNextToFilm,
        AutoFetch = s.AutoFetchSubtitles,
        PreferredSubtitleLanguage = s.PreferredSubtitleLanguage,
        DownloadLanguagesSetting = s.SubtitleDownloadLanguages,
    };

    /// <summary>
    /// What is known about a file to play: its path, the title, and the TMDB id of the film (or
    /// of the show, with the season and episode) from the library. Null for a trailer.
    /// </summary>
    public static SubtitleTarget? TargetFor(MediaShell shell, PlayRequest request)
    {
        if (request.IsExtra) return null;
        // The media shell's library is a MediaDatabase; TMDB ids live there, not on the page items.
        var db = shell.FileMemory as MediaDatabase;
        int? tmdb = null;
        try
        {
            if (request.FilmId is { } filmId) tmdb = db?.Films().FirstOrDefault(f => f.Id == filmId)?.TmdbId;
            else if (request.ShowId is { } showId) tmdb = db?.Shows().FirstOrDefault(s => s.Id == showId)?.TmdbId;
        }
        catch (Exception ex) { shell.Log.Warn($"subtitles: the library could not be read for the TMDB id ({ex.Message})"); }
        if (request.IsRemote) return null;
        bool episode = request.ShowId is not null;
        return new SubtitleTarget(request.FileId, request.Path, request.Title)
        {
            Year = request.Info.Year, TmdbId = tmdb,
            Season = episode ? request.Season : null, Episode = episode ? request.Episode : null,
        };
    }

    /// <summary>
    /// Gives a player its subtitle search (the one line PlayerPage adds): the shell's finder, the
    /// settings read at each use, and the library's TMDB ids. Captures and tests get only an
    /// <see cref="Override"/>, never this PC's key store.
    /// </summary>
    public static void Attach(PlayerViewModel vm, MediaShell shell)
    {
        // A stream from a Plex server has no file here to match subtitles to: its own tracks only.
        vm.SubtitleFinder = Override ?? (shell.Capture || shell.Remote ? null : Finder(shell.Log));
        vm.SubtitlePreferences = () => Preferences(shell.Log);
        vm.SubtitleTargetFor = r => TargetFor(shell, r);
    }

    /// <summary>The line under the heading: the film's title, or "Severance · S1 · E3 · Pilot".</summary>
    public static string ForLine(PlayRequest request) =>
        request.ShowId is not null && request.Subtitle is { Length: > 0 } ep ? $"{request.Title} · {ep}" : request.Title;
}
