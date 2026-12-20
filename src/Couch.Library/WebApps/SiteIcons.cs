using System.Text.RegularExpressions;
using Couch.Core.Logging;
using Couch.Core.WebApps;
using Serilog;

namespace Couch.Library.WebApps;

/// <summary>
/// A web app's tile picture: the site's own icon, fetched from the site when the person adds the
/// app (or asks for it in the desk's settings window), or by itself the first time Home shows an
/// app with none (setting WebAppIconsAuto), never shipped with Maru. A built-in app's own large
/// icon (WebApp.IconUrl) first; then its page's
/// &lt;link rel="apple-touch-icon"&gt; first (180 px, made for home screens), then the largest
/// &lt;link rel="icon"&gt;, then /apple-touch-icon.png and /favicon.ico. Only PNG, JPEG and ICO
/// pictures under <see cref="MaxBytes"/> are kept (no SVG: the tile cannot draw it), in
/// %LOCALAPPDATA%\Maru\webapps\icons. Only icons are asked for, with Maru's plain name.
/// </summary>
public sealed partial class SiteIcons(HttpClient http, ILogger log)
{
    public const int MaxBytes = 1 << 20;
    public const int MaxPageBytes = 2 << 20;

    /// <summary>How long one address may take, answer and contents together (HttpClient's own limit ends with the headers).</summary>
    public TimeSpan AnswerLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The contents, or null once they are longer than <paramref name="max"/>.</summary>
    private static async Task<byte[]?> ReadUpToAsync(HttpContent content, int max, CancellationToken cancel)
    {
        await using var from = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var all = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await from.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
            if (all.Length + read > max) return null;
            all.Write(buffer, 0, read);
        }
        return all.ToArray();
    }

    /// <summary>The icon addresses a page offers, best first (touch icons, then icons by size, largest first), then the usual places.</summary>
    public static IReadOnlyList<Uri> Candidates(string? html, Uri page)
    {
        var found = new List<(Uri Url, int Rank, int Size)>();
        foreach (Match link in LinkTag().Matches(html ?? ""))
        {
            string tag = link.Value;
            string rel = Attribute(tag, "rel").ToLowerInvariant();
            string href = System.Net.WebUtility.HtmlDecode(Attribute(tag, "href"));
            if (href.Length == 0 || !Uri.TryCreate(page, href, out var url) || url.Scheme != Uri.UriSchemeHttps) continue;
            if (url.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || Attribute(tag, "type").Contains("svg", StringComparison.OrdinalIgnoreCase)) continue;
            var rels = rel.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int rank = rels.Contains("apple-touch-icon") || rels.Contains("apple-touch-icon-precomposed") ? 0 : rels.Contains("icon") ? 1 : -1;
            if (rank < 0) continue;
            found.Add((url, rank, LargestSize(Attribute(tag, "sizes"))));
        }
        var list = found.OrderBy(f => f.Rank).ThenByDescending(f => f.Size).Select(f => f.Url).ToList();
        foreach (var path in new[] { "/apple-touch-icon.png", "/favicon.ico" })
        {
            var url = new Uri(page, path);
            if (!list.Contains(url)) list.Add(url);
        }
        return list;
    }

    /// <summary>The kind of picture these bytes are by their first bytes (".png", ".jpg", ".ico"), or null for anything else.</summary>
    public static string? PictureKind(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [0x00, 0x00, 0x01, 0x00, ..] => ".ico",
        _ => null,
    };

    /// <summary>
    /// Fetches the site's icon for this app and keeps it in <paramref name="dataDirectory"/>; the
    /// file, or null (logged) when the site offers none the tile can use.
    /// </summary>
    public async Task<string?> FetchAsync(WebApp app, string dataDirectory, CancellationToken cancel = default)
    {
        if (WebAppRules.ValidateUrl(app.Url) is { } bad)
        {
            log.Warn($"webapps: no icon fetched for {app.Name}: {bad}");
            return null;
        }
        // A built-in app's own large icon first (WebApp.IconUrl): the page's are often 16 to 64 px.
        if (app.IconUrl is { } own && Uri.TryCreate(own, UriKind.Absolute, out var ownUrl) && ownUrl.Scheme == Uri.UriSchemeHttps
            && await TryAsync(app, ownUrl, dataDirectory, cancel).ConfigureAwait(false) is { } kept)
            return kept;
        var page = new Uri(app.Url);
        string? html = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(AnswerLimit);
            using var response = await http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            // Tags and addresses are plain ASCII in every character set a page comes in, so the set it
            // names is not needed (one .NET does not know made reading it as text fail).
            if (response.IsSuccessStatusCode && await ReadUpToAsync(response.Content, MaxPageBytes, limit.Token).ConfigureAwait(false) is { } bytes)
                html = System.Text.Encoding.UTF8.GetString(bytes);
            page = response.RequestMessage?.RequestUri ?? page; // after redirects, links are relative to where the page is
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            log.Line($"webapps: {app.Name}'s page could not be read for its icon ({ex.Message}); trying the usual places");
        }
        foreach (var url in Candidates(html, page))
            if (await TryAsync(app, url, dataDirectory, cancel).ConfigureAwait(false) is { } file) return file;
        log.Line($"webapps: {app.Name}'s site offers no icon the tile can show; its letter is used");
        return null;
    }

    /// <summary>Fetches one address and keeps it as the app's icon if it is a picture the tile can draw; null otherwise (logged).</summary>
    private async Task<string?> TryAsync(WebApp app, Uri url, string dataDirectory, CancellationToken cancel)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(AnswerLimit);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
            if (await ReadUpToAsync(response.Content, MaxBytes, limit.Token).ConfigureAwait(false) is not { Length: > 0 } bytes || PictureKind(bytes) is not { } ext) return null;
            string file = WebAppRules.IconFile(dataDirectory, app.Id, ext, bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, bytes, cancel).ConfigureAwait(false);
            log.Line($"webapps: {app.Name}'s icon is {url} ({bytes.Length} bytes), kept as {file}");
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            log.Line($"webapps: {url} could not be used for {app.Name}'s icon: {ex.Message}");
            return null;
        }
    }

    private static int LargestSize(string sizes)
    {
        int best = 0;
        foreach (var s in sizes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wh = s.ToLowerInvariant().Split('x');
            if (wh.Length == 2 && int.TryParse(wh[0], out int w)) best = Math.Max(best, w);
            else if (s.Equals("any", StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, 512);
        }
        return best;
    }

    private static string Attribute(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\b{name}\s*=\s*(""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups["v"].Value.Trim() : "";
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();
}
