namespace Couch.Media.Data;

/// <summary>A film or show in the library, as "Also in your library" names it.</summary>
public sealed record CastWork(string Kind, long Id, string Title, int? Year);

/// <summary>Someone in a film or show, and the other films and shows in this library they are in.</summary>
public sealed record CastLink(string Name, IReadOnlyList<CastWork> AlsoIn);

// Cast on the pause screen: who is in what is playing, and where
// else in this library they are. Only what the library already keeps (media_extras.cast_names, from
// the film's or show's own details at TMDB, read when it was matched): no call goes out here, so it
// is the same offline and on the TV.
public sealed partial class MediaDatabase
{
    /// <summary>
    /// The first <paramref name="people"/> of a film's or show's cast (TMDB's billing order), each
    /// with at most <paramref name="perPerson"/> other films or shows of this library they are in
    /// (newest first). Empty when the details have no cast yet. Names match exactly (TMDB spells
    /// each person one way).
    /// </summary>
    public IReadOnlyList<CastLink> CastWithAlsoIn(string kind, long id, int people = 4, int perPerson = 2)
    {
        if (kind is not ("film" or "show")) throw new ArgumentException("film or show", nameof(kind));
        var mine = Query("SELECT cast_names FROM media_extras WHERE kind = $k AND item_id = $i", r => Str(r, 0), ("$k", kind), ("$i", id))
            .FirstOrDefault();
        if (mine is not { Length: > 0 }) return [];
        var names = mine.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(people).ToList();
        if (names.Count == 0) return [];
        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        // Every other film and show with a cast, with its title: a home library is hundreds, read once.
        var others = Query("""
            SELECT e.kind, e.item_id, e.cast_names, COALESCE(f.title, s.title), COALESCE(f.year, s.year), COALESCE(f.tmdb_id, s.tmdb_id)
            FROM media_extras e
            LEFT JOIN films f ON e.kind = 'film' AND f.id = e.item_id
            LEFT JOIN shows s ON e.kind = 'show' AND s.id = e.item_id
            WHERE e.cast_names IS NOT NULL AND NOT (e.kind = $k AND e.item_id = $i)
            """,
            r => (Kind: r.GetString(0), Id: r.GetInt64(1), Cast: r.GetString(2), Title: Str(r, 3), Year: Int(r, 4), Tmdb: r.IsDBNull(5) ? (long?)null : r.GetInt64(5)),
            ("$k", kind), ("$i", id));
        // A film kept as several rows (its versions, FilmVersions.Group: the same TMDB id, else the
        // same title and year) is one film: never "also in" itself, and never named twice.
        var me = Query($"SELECT title, year, tmdb_id FROM {(kind == "film" ? "films" : "shows")} WHERE id = $i",
            r => (Title: Str(r, 0), Year: Int(r, 1), Tmdb: r.IsDBNull(2) ? (long?)null : r.GetInt64(2)), ("$i", id)).FirstOrDefault();
        string Key(string k, string? title, int? year, long? tmdb) =>
            tmdb is { } t ? $"{k}:tmdb:{t}" : $"{k}:{(title ?? "").ToLowerInvariant()}:{year ?? 0}";
        string myKey = Key(kind, me.Title, me.Year, me.Tmdb), myTitleKey = Key(kind, me.Title, me.Year, null);
        var seen = names.ToDictionary(n => n, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var byName = names.ToDictionary(n => n, _ => new List<CastWork>(), StringComparer.Ordinal);
        foreach (var o in others)
        {
            if (o.Title is null) continue; // details kept for something no longer in the library
            string key = Key(o.Kind, o.Title, o.Year, o.Tmdb);
            if (key == myKey || Key(o.Kind, o.Title, o.Year, null) == myTitleKey) continue; // another version of what plays
            foreach (var n in o.Cast.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (wanted.Contains(n) && seen[n].Add(key)) byName[n].Add(new CastWork(o.Kind, o.Id, o.Title, o.Year));
        }
        return [.. names.Select(n => new CastLink(n, [.. byName[n].OrderByDescending(w => w.Year ?? 0).ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).Take(perPerson)]))];
    }
}
