using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Profiles;
using Couch.Media.Data;
using Couch.Shell.Pages.Media;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// The films and shows as the profile in use sees them: a Kids profile
/// gets only those its Canadian film limit allows (the certification TMDB gave, Canada first, else
/// the US), so the Watch space, its grids, its smart rows, Home's rows and a film's own page all
/// agree. Play states and watched marks pass straight through: the library is shared.
/// </summary>
public sealed class ProfileMediaLibrary(IMediaLibrary inner, Func<ProfileScope> scope) : IMediaLibrary
{
    public IReadOnlyList<FilmItem> Films()
    {
        var s = scope();
        var all = inner.Films();
        return s.Kids ? [.. all.Where(f => s.AllowsWatch(f.Extras.Certification))] : all;
    }

    public IReadOnlyList<ShowItem> Shows()
    {
        var s = scope();
        var all = inner.Shows();
        return s.Kids ? [.. all.Where(x => s.AllowsWatch(x.Extras.Certification))] : all;
    }

    public FilmItem? Film(long id) => inner.Film(id) is { } f && scope().AllowsWatch(f.Extras.Certification) ? f : null;

    public ShowItem? Show(long id) => inner.Show(id) is { } x && scope().AllowsWatch(x.Extras.Certification) ? x : null;

    public PlayState GetPlayState(long fileId) => inner.GetPlayState(fileId);

    public void SavePlayState(long fileId, PlayState state) => inner.SavePlayState(fileId, state);

    public void SetWatched(IReadOnlyList<long> fileIds, bool watched) => inner.SetWatched(fileIds, watched);

    // Shared like the watched marks; what a Kids profile may not see is left out where it is shown (Films and Shows above).
    public IReadOnlyList<WatchlistEntry> Watchlist() => inner.Watchlist();
    // The pause screen's "Also in your library" names only what this profile may see: a Kids
    // profile never reads the title of a film its limit leaves out.
    public IReadOnlyList<CastLink> Cast(string kind, long id)
    {
        var cast = inner.Cast(kind, id);
        if (!scope().Kids || cast.Count == 0) return cast;
        var films = new HashSet<long>(Films().SelectMany(f => f.RowIds.Count > 0 ? f.RowIds : [f.Id]));
        var shows = new HashSet<long>(Shows().Select(x => x.Id));
        return [.. cast.Select(c => c with { AlsoIn = [.. c.AlsoIn.Where(w => w.Kind == "film" ? films.Contains(w.Id) : shows.Contains(w.Id))] })];
    }

    public void SetOnWatchlist(string kind, long id, bool on) => inner.SetOnWatchlist(kind, id, on);
}
