using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Secrets;
using Microsoft.Extensions.Configuration;

namespace Couch.Shell.Pages.Settings;

/// <summary>The key store for this shell: DPAPI-encrypted keys.dat on Windows, none elsewhere.</summary>
public static class ApiKeyAccess
{
    private static IApiKeys? _store;

    public static IApiKeys Store()
    {
        if (_store is not null) return _store;
        _store = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            ? Couch.Platform.Windows.Secrets.DpapiProtector.OpenStore(Couch.Platform.Windows.WindowsAppPaths.Create())
            : NoApiKeys.Instance;
        return _store;
    }

    /// <summary>The developer's user-secrets (Couch.Media's), the fallback after the key store.</summary>
    public static IConfiguration UserSecrets() => Couch.Media.Metadata.TmdbOptions.UserSecrets();
}

/// <summary>Checks a key against its service. Only ever called when the person presses Test.</summary>
public interface IApiKeyTester
{
    /// <summary>True with a message when the service accepted the key; never includes the key.</summary>
    Task<(bool Ok, string Message)> TestAsync(string name, IConfiguration keys, CancellationToken ct = default);
}

/// <summary>
/// One harmless authenticated request per service: SteamGridDB's grids for Team Fortress 2
/// (GET), TMDB's authentication check (GET), OpenSubtitles' list of formats (GET), and for IGDB the Twitch sign-in that every IGDB
/// request needs (a POST: IGDB has no GET that proves a client id and secret).
/// </summary>
public sealed class HttpApiKeyTester(HttpClient http) : IApiKeyTester
{
    public async Task<(bool Ok, string Message)> TestAsync(string name, IConfiguration keys, CancellationToken ct = default)
    {
        using var request = Request(name, keys, out string service);
        if (request is null) return (false, $"Enter the {service} key first.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => (true, $"{service} accepted the key."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest => (false, $"{service} did not accept the key ({(int)response.StatusCode})."),
                HttpStatusCode.TooManyRequests => (false, $"{service} asked to slow down. Try again in a minute."),
                _ => (false, $"{service} answered {(int)response.StatusCode}. Try again later."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, $"{service} could not be reached. Check the network.");
        }
    }

    private static HttpRequestMessage? Request(string name, IConfiguration keys, out string service)
    {
        switch (name)
        {
            case ApiKeyNames.SteamGridDb:
            {
                service = "SteamGridDB";
                if (keys[name] is not { Length: > 0 } key) return null;
                var r = new HttpRequestMessage(HttpMethod.Get, Couch.Library.Artwork.SteamGridDbArtwork.BaseUrl + "grids/steam/440?dimensions=600x900");
                r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return r;
            }
            case ApiKeyNames.IgdbClientId or ApiKeyNames.IgdbClientSecret:
            {
                service = "IGDB";
                if (keys[ApiKeyNames.IgdbClientId] is not { Length: > 0 } id || keys[ApiKeyNames.IgdbClientSecret] is not { Length: > 0 } secret) return null;
                return new HttpRequestMessage(HttpMethod.Post, Couch.Library.Artwork.IgdbArtwork.TokenUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = id, ["client_secret"] = secret, ["grant_type"] = "client_credentials",
                    }),
                };
            }
            case ApiKeyNames.SteamWebApi or ApiKeyNames.SteamId:
            {
                // The lightest GET that needs the key: the list of Steam's web methods (403 for a key it does not know).
                service = "Steam";
                if (keys[ApiKeyNames.SteamWebApi] is not { Length: > 0 } key) return null;
                return new HttpRequestMessage(HttpMethod.Get, Couch.Library.Import.SteamOwnedGames.ApiBase + "ISteamWebAPIUtil/GetSupportedAPIList/v1/?key=" + Uri.EscapeDataString(key));
            }
            case ApiKeyNames.OpenSubtitles:
            {
                // infos/formats: the lightest GET that needs the Api-Key header (and costs no download).
                service = "OpenSubtitles";
                if (keys[name] is not { Length: > 0 } key) return null;
                var r = new HttpRequestMessage(HttpMethod.Get, new Uri(Couch.Media.Subtitles.OpenSubtitlesClient.DefaultBase, "infos/formats"));
                r.Headers.TryAddWithoutValidation("Api-Key", key);
                r.Headers.UserAgent.ParseAdd(Couch.Media.Subtitles.OpenSubtitlesClient.UserAgentFor(Couch.Core.Brand.AppName, typeof(HttpApiKeyTester).Assembly.GetName().Version));
                return r;
            }
            default:
            {
                service = "TMDB";
                if (keys[ApiKeyNames.Tmdb] is not { Length: > 0 } key) return null;
                bool bearer = key.StartsWith("eyJ", StringComparison.Ordinal);
                var r = new HttpRequestMessage(HttpMethod.Get, new Uri(Couch.Media.Metadata.TmdbClient.BaseAddress,
                    "authentication" + (bearer ? "" : "?api_key=" + Uri.EscapeDataString(key))));
                if (bearer) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return r;
            }
        }
    }
}

/// <summary>One key on the screen: never the value itself, only its masked form and where it comes from.</summary>
public sealed record ApiKeyRow(string Name, string Label, string Masked, string Origin, bool Saved);

/// <summary>
/// The "Online artwork and details" screen's logic: every key in ApiKeyNames.Entered, masked; entering one saves
/// it in the key store (never settings.json); Clear removes it from the store; Test asks the
/// service once. Nothing is logged but the key's name.
/// </summary>
public sealed class ApiKeysViewModel(IApiKeys store, IConfiguration? fallback, IApiKeyTester tester, Serilog.ILogger log)
{
    public static readonly IReadOnlyList<(string Name, string Label)> Keys =
    [
        (ApiKeyNames.SteamGridDb, "SteamGridDB key"),
        (ApiKeyNames.IgdbClientId, "IGDB Client ID"),
        (ApiKeyNames.IgdbClientSecret, "IGDB Client Secret"),
        (ApiKeyNames.Tmdb, "TMDB key"),
        (ApiKeyNames.OpenSubtitles, "OpenSubtitles key"),
    ];

    public IReadOnlyList<ApiKeyRow> Rows => Keys.Select(k => Row(k.Name)).ToList();

    public ApiKeyRow Row(string name)
    {
        string label = Keys.First(k => k.Name == name).Label;
        string? value = store.Get(name) ?? fallback?[name];
        return new ApiKeyRow(name, label, ApiKeySources.Mask(value), ApiKeySources.Origin(name, store, fallback), store.Get(name) is not null);
    }

    /// <summary>Saves what was typed. Returns a reason it was not saved, or null.</summary>
    public string? Enter(string name, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "Type the key, or go back to leave it as it was.";
        if (text.Any(char.IsWhiteSpace)) return "A key has no spaces in it.";
        // The key file can be locked or unreadable (a backup or virus scan holding it, Windows'
        // protection failing). Thrown on, that reached TextEntry.Ask, an async void, and ended
        // the shell; now it is the keyboard's reason, and the key can be typed again.
        try { store.Set(name, text); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            log.Warning("{Line:l}", $"settings: {name} could not be saved in the key store ({ex.GetType().Name}: {ex.Message})");
            return "The key could not be saved. Try again in a moment.";
        }
        log.Information("{Line:l}", $"settings: {name} saved in the key store");
        return null;
    }

    /// <summary>Removes the key from the store. False when it could not be (the file locked or unreadable).</summary>
    public bool Clear(string name)
    {
        try { store.Set(name, null); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            log.Warning("{Line:l}", $"settings: {name} could not be removed from the key store ({ex.GetType().Name}: {ex.Message})");
            return false;
        }
        log.Information("{Line:l}", $"settings: {name} removed from the key store");
        return true;
    }

    public Task<(bool Ok, string Message)> TestAsync(string name)
    {
        log.Information("{Line:l}", $"settings: testing {name} (asked for)");
        return tester.TestAsync(name, ApiKeySources.Build(store, fallback));
    }
}
