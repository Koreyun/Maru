using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Logging;
using Couch.Media.Plex;
using Couch.Shell.Pages.Media;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// The player's Quality tab for Plex files (<see cref="IStreamChoices"/>): Automatic (the
/// server's own file, or 720p at 2 Mbps over Plex's relay), Original, or a step the server
/// converts down to (<see cref="PlexQuality"/>). The choice is kept for the films after it, in
/// <c>plex\quality.txt</c>. A converted copy is one transcode session on the server, ended when the
/// player leaves it.
/// </summary>
public sealed class PlexStreams(Func<long, PlexLibrary?> libraryOf, string? choiceFile) : IStreamChoices
{
    private PlexQuality? _chosen;
    private (PlexServerClient Client, string Session, Serilog.ILogger Log)? _open;
    // The file whose converted copy would not open: the original plays until a quality is chosen again.
    private long? _failedFile;

    private PlexQuality ChosenQuality
    {
        get
        {
            if (_chosen is { } kept) return kept;
            string? id = null;
            try { if (choiceFile is not null && System.IO.File.Exists(choiceFile)) id = System.IO.File.ReadAllText(choiceFile).Trim(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            return _chosen = PlexQuality.ById(id);
        }
    }

    public IReadOnlyList<StreamChoice> Choices(PlayRequest request) =>
        libraryOf(request.FileId) is { } library ? [.. PlexQuality.All.Select(q => new StreamChoice(q.Id, Label(q, library)))] : [];

    // "Automatic" says what it plays as on this connection.
    private static string Label(PlexQuality q, PlexLibrary library) =>
        q == PlexQuality.Automatic ? $"Automatic ({PlexQuality.Resolve(q, library.Route == "relay").Label})" : q.Label;

    public string Chosen(PlayRequest request) => ChosenQuality.Id;

    public void Choose(string id)
    {
        _failedFile = null;
        _chosen = PlexQuality.ById(id);
        if (choiceFile is null) return;
        try
        {
            if (System.IO.Path.GetDirectoryName(choiceFile) is { Length: > 0 } dir) System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(choiceFile, _chosen.Id);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    public string Address(PlayRequest request, TimeSpan? at)
    {
        if (libraryOf(request.FileId) is not { } library || library.Client is not { } client || library.Locate(request.FileId) is not { } place)
            return request.Path;
        var quality = PlexQuality.Resolve(ChosenQuality, library.Route == "relay");
        if (_failedFile == request.FileId)
        {
            library.Log.Line($"plex: {library.Server.Name}: playing the original file (the server's {quality.Label} copy would not open)");
            return request.Path;
        }
        if (quality.IsOriginal)
        {
            library.Log.Line($"plex: {library.Server.Name}: playing the original file ({ChosenQuality.Label})");
            return request.Path;
        }
        string session = Guid.NewGuid().ToString("N");
        _open = (client, session, library.Log);
        library.Log.Line($"plex: {library.Server.Name}: the server converts item {place.RatingKey} to {quality.Label} ({ChosenQuality.Label}), from {MediaText.Clock(at ?? TimeSpan.Zero)}");
        return client.TranscodeAddress(place.RatingKey, place.MediaIndex, place.PartIndex, quality, session, at ?? TimeSpan.Zero, local: library.Route == "local");
    }

    /// <summary>How long the player waits for the server to list a film's subtitle files before it goes on without them.</summary>
    public static readonly TimeSpan SubtitleWait = TimeSpan.FromSeconds(4);

    public async System.Threading.Tasks.Task<IReadOnlyList<StreamSubtitle>> SubtitlesAsync(PlayRequest request)
    {
        if (libraryOf(request.FileId) is not { } library || library.Client is not { } client
            || library.Locate(request.FileId) is not { } place || library.PartId(request.FileId) is not { } partId)
            return [];
        try
        {
            using var cts = new System.Threading.CancellationTokenSource(SubtitleWait);
            var subs = await client.SubtitlesAsync(place.RatingKey, partId, cts.Token).ConfigureAwait(false);
            library.Log.Line($"plex: {library.Server.Name}: item {place.RatingKey} has {subs.Count} subtitle file(s) on the server" +
                             (subs.Count > 0 ? $" ({string.Join(", ", subs.Select(s => s.Language ?? "?"))})" : ""));
            return [.. subs.Select(s => new StreamSubtitle(client.SubtitleAddress(s), s.Language))];
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or System.IO.IOException or PlexSignedOutException)
        {
            library.Log.Warn($"plex: {library.Server.Name}: item {place.RatingKey}'s subtitle files could not be listed ({ex.GetType().Name}); playing without them");
            return [];
        }
    }

    // Found once, they stay: the film's page and the player both ask.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, TimeSpan> _credits = new();

    public async System.Threading.Tasks.Task<TimeSpan?> CreditsStartAsync(long fileId)
    {
        if (_credits.TryGetValue(fileId, out var known)) return known;
        // The markers count from the start of the whole film: only its first part can use them.
        if (libraryOf(fileId) is not { } library || library.Client is not { } client || library.Locate(fileId) is not { PartIndex: 0 } place) return null;
        try
        {
            using var cts = new System.Threading.CancellationTokenSource(SubtitleWait);
            var start = await client.CreditsStartAsync(place.RatingKey, cts.Token).ConfigureAwait(false);
            if (start is { } at) _credits[fileId] = at;
            library.Log.Line($"plex: {library.Server.Name}: item {place.RatingKey}'s credits start {(start is { } s ? "at " + MediaText.Clock(s) : "is not known to the server; the whole length counts")}");
            return start;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or System.IO.IOException or PlexSignedOutException)
        {
            library.Log.Warn($"plex: {library.Server.Name}: item {place.RatingKey}'s credits could not be asked for ({ex.GetType().Name}); the whole length counts");
            return null;
        }
    }

    public void Failed(PlayRequest request, TimeSpan at)
    {
        _failedFile = request.FileId;
        if (libraryOf(request.FileId) is not { } library || library.Client is not { } client || library.Locate(request.FileId) is not { } place) return;
        var quality = PlexQuality.Resolve(ChosenQuality, library.Route == "relay");
        // Asked again for the log only: why the server would not make that copy.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                string said = await client.TranscodeDecisionAsync(place.RatingKey, place.MediaIndex, place.PartIndex, quality, at, library.Route == "local", cts.Token).ConfigureAwait(false);
                library.Log.Line($"plex: {library.Server.Name}: the server's decision on item {place.RatingKey} at {quality.Label}: {said}");
            }
            catch (Exception ex)
            {
                library.Log.Warn($"plex: {library.Server.Name}: the server's decision on item {place.RatingKey} at {quality.Label} could not be read ({ex.Message})");
            }
        });
    }

    public void Stopped()
    {
        if (_open is not { } open) return;
        _open = null;
        _ = open.Client.StopTranscodeAsync(open.Session).ContinueWith(t =>
        {
            if (t.Exception is { } ex) open.Log.Warn($"plex: the transcode could not be ended ({ex.InnerException?.Message})");
            else open.Log.Line("plex: the transcode ended");
        }, System.Threading.Tasks.TaskScheduler.Default);
    }
}
