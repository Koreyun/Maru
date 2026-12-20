using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Media.Data;
using Couch.Shell.Pages.Media;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// Watch's library: the media folders' films and shows, then those of every Plex server the
/// account is on (<see cref="PlexLibrary"/>), as one library, so Plex titles sit in the same
/// rows (Continue watching, Recently added, genres, the grids), in search and on Home. A Plex
/// title that is also in the media folders (the same name and year) is left out: the file on
/// this PC plays without the network. Plex ids are negative (PlexLibrary), so every read and
/// write goes to the library its id belongs to.
/// </summary>
public sealed class CombinedMediaLibrary(IMediaLibrary local, Func<IReadOnlyList<PlexLibrary>> remotes) : IMediaLibrary
{
    public IMediaLibrary Local => local;

    private static string Key(string title, int? year) => title.Trim().ToLowerInvariant() + "|" + (year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");

    public IReadOnlyList<FilmItem> Films()
    {
        var mine = local.Films();
        var servers = remotes();
        if (servers.Count == 0) return mine;
        var seen = new HashSet<string>(mine.Select(f => Key(f.Title, f.Year)));
        var all = new List<FilmItem>(mine);
        foreach (var server in servers)
            foreach (var f in server.Films())
                if (seen.Add(Key(f.Title, f.Year))) all.Add(f);
        return all;
    }

    public IReadOnlyList<ShowItem> Shows()
    {
        var mine = local.Shows();
        var servers = remotes();
        if (servers.Count == 0) return mine;
        // Shows by name alone: a show's year is often missing from a folder's name.
        var seen = new HashSet<string>(mine.Select(s => Key(s.Title, null)));
        var all = new List<ShowItem>(mine);
        foreach (var server in servers)
            foreach (var s in server.Shows())
                if (seen.Add(Key(s.Title, null))) all.Add(s);
        return all;
    }

    private PlexLibrary? Owner(Func<PlexLibrary, bool> has) => remotes().FirstOrDefault(has);

    public FilmItem? Film(long id) => id >= 0 ? local.Film(id) : Owner(r => r.Film(id) is not null)?.Film(id);

    public ShowItem? Show(long id) => id >= 0 ? local.Show(id) : Owner(r => r.Show(id) is not null)?.Show(id);

    // Null for a streamed file no server here knows (signed out while it plays): its progress has
    // nowhere to go. The folders' database refuses such an id, which ended the player with an error.
    private IMediaLibrary? For(long fileId) => fileId >= 0 ? local : Owner(r => r.HasFile(fileId));

    public PlayState GetPlayState(long fileId) => For(fileId)?.GetPlayState(fileId) ?? PlayState.None;

    public void SavePlayState(long fileId, PlayState state) => For(fileId)?.SavePlayState(fileId, state);

    public void SetWatched(IReadOnlyList<long> fileIds, bool watched)
    {
        foreach (var group in fileIds.GroupBy(For))
            group.Key?.SetWatched([.. group], watched);
    }

    public IReadOnlyList<WatchlistEntry> Watchlist() =>
        [.. local.Watchlist().Concat(remotes().SelectMany(r => r.Watchlist())).OrderByDescending(e => e.AddedUtc)];

    public IReadOnlyList<CastLink> Cast(string kind, long id) => id >= 0 ? local.Cast(kind, id) : [];

    public void SetOnWatchlist(string kind, long id, bool on)
    {
        if (id >= 0) local.SetOnWatchlist(kind, id, on);
        else
            foreach (var r in remotes()) r.SetOnWatchlist(kind, id, on);
    }
}
