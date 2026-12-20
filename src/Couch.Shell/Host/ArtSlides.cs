using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Couch.Core.Idle;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Media;
using A = Couch.Core.Design.DesignTokens.ArtMode;

namespace Couch.Shell.Host;

/// <summary>
/// The pictures art mode walks through: the library's own art, wide and full of colour, and a few
/// of your own captures (one "On this day" first, AddCaptures): each
/// game's hero (or its header when it has none), each film's and show's backdrop. Hidden games
/// and apps are left out. Shuffled by the day and kept to <see cref="A.MaxSlides"/>
/// (ArtModeLayout.Order). Each picture is decoded through the cache its pages use, at the
/// screen's size, only when its turn comes near.
/// </summary>
public static class ArtSlides
{
    public static IReadOnlyList<ArtSlide> From(GamesContext? games, MediaShell? media, DateOnly day)
    {
        var all = new List<ArtSlide>();
        if (games is not null)
        {
            foreach (var g in GameQueries.Visible(games.Library.Games))
            {
                if (GameArt.Wide(g) is not { Length: > 0 } art) continue; // a hero whose file is gone: the header
                all.Add(new ArtSlide(g.Name, () => games.Images.Load(art, A.DecodeWidth)));
            }
        }
        if (media is not null)
        {
            try
            {
                int width = ArtworkLoader.PixelsFor(A.DecodeWidth);
                foreach (var f in media.Library.Films())
                    if (f.Fanart is { Length: > 0 } art) all.Add(new ArtSlide(f.Title, () => media.Artwork.LoadAsync(art, width)));
                foreach (var s in media.Library.Shows())
                    if (s.Fanart is { Length: > 0 } art) all.Add(new ArtSlide(s.Title, () => media.Artwork.LoadAsync(art, width)));
            }
            catch (Exception ex)
            {
                // The films library could not be read: the games' pictures are enough.
                media.Log.Warning(ex, "art mode: the films and shows could not be read for the screensaver");
            }
        }
        var ordered = ArtModeLayout.Order(all, day).ToList();
        if (games is not null) AddCaptures(games, ordered);
        return ordered;
    }

    /// <summary>
    /// Your own captures: "On this day" first, the rest
    /// spread through the library's art. The folders are read on a worker (WarmCaptures, at most
    /// every <see cref="CapturesFor"/>), never on the interface thread; the screensaver uses what
    /// was read. Screenshots for review do not read them.
    /// </summary>
    private static void AddCaptures(GamesContext games, List<ArtSlide> slides)
    {
        if (games.Capture) return;
        WarmCaptures(games); // the next start gets fresher ones; this one uses what is there
        if (Volatile.Read(ref _captures) is not { } read) return;
        // What was read may be another profile's (it stands 10 minutes): only the games this
        // profile sees now, so a Kids profile never gets a capture of a game its limits leave out.
        var seen = new HashSet<string>(GameQueries.Visible(games.Library.Games).Select(g => g.Name), StringComparer.Ordinal);
        var found = read.Where(c => seen.Contains(c.Game)).ToList();
        var picks = ArtCaptures.Pick(found, DateTime.Now, t => t.ToLocalTime());
        int every = picks.Count == 0 ? 0 : Math.Max(2, slides.Count / Math.Max(1, picks.Count));
        int at = 0;
        foreach (var p in picks)
        {
            var slide = new ArtSlide(p.Caption, () => games.Images.Load(p.Capture.Path, A.DecodeWidth));
            if (p.OnThisDay) { slides.Insert(0, slide); at = 1; continue; }
            at = Math.Min(slides.Count, at + every);
            slides.Insert(at, slide);
            at++;
        }
    }

    /// <summary>How long the captures read stand before the folders are read again.</summary>
    public static readonly TimeSpan CapturesFor = TimeSpan.FromMinutes(10);

    private static IReadOnlyList<ArtCapture>? _captures;
    private static long _capturesAt;
    private static int _reading;

    /// <summary>Reads the captures on a worker (one walk of the folders for all games, GameCaptures.FindTakenAll), unless fresh or already reading.</summary>
    public static void WarmCaptures(GamesContext games)
    {
        if (games.Capture) return;
        long now = Environment.TickCount64;
        if (Volatile.Read(ref _captures) is not null && now - Interlocked.Read(ref _capturesAt) < (long)CapturesFor.TotalMilliseconds) return;
        if (Interlocked.Exchange(ref _reading, 1) == 1) return;
        var visible = GameQueries.Visible(games.Library.Games).ToList();
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var found = GameCaptures.FindTakenAll(visible, GameCaptureFolders.Current)
                    .Select(x => new ArtCapture(x.Game.Name, x.Path, x.TakenUtc)).ToList();
                Volatile.Write(ref _captures, found);
                Interlocked.Exchange(ref _capturesAt, Environment.TickCount64);
            }
            catch (Exception) { /* the library's art is enough */ }
            finally { Interlocked.Exchange(ref _reading, 0); }
        });
    }
}
