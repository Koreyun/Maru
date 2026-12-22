using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Gets the posters of Films and Shows onto the disk before they are asked for (setting
/// KeepPostersReady): scrolling through a library for the first time showed bare covers for as long
/// as its server took to answer. A few at a time, after anything a page asks for, and only at a
/// moment that disturbs nothing: Maru in front, no film or game on, the controller still for a
/// little. Call it on the interface thread; the fetching is not done there.
/// </summary>
/// <param name="posters">Every poster's source, in the order the pages show them.</param>
/// <param name="disturbs">Why now is not the moment, or null.</param>
public sealed class CoverKeeper(ArtworkLoader artwork, Func<IReadOnlyList<string?>> posters, Func<string?> disturbs, ILogger log)
{
    /// <summary>Fetched at once.</summary>
    private const int AtOnce = 3;

    /// <summary>A larger library's first posters only: the folder has room for these and the pages' large pictures.</summary>
    public const int Most = 3000;

    /// <summary>This many in a row that could not be had: the server is not there.</summary>
    private const int GiveUpAfter = 9;

    /// <summary>How long the controller has been still.</summary>
    public static readonly TimeSpan Still = TimeSpan.FromSeconds(3);

    /// <summary>How long between two looks whether now is the moment.</summary>
    public TimeSpan LookEvery { get; init; } = TimeSpan.FromSeconds(2);

    private bool _running, _again;

    /// <summary>The library may have posters that are not here yet.</summary>
    public async Task Look()
    {
        _again = true;
        if (_running) return;
        _running = true;
        try
        {
            while (_again)
            {
                _again = false;
                await Pass().ConfigureAwait(true);
            }
        }
        catch (Exception ex) { log.Warn($"media: posters could not be made ready: {ex.Message}"); } // a page fetches its own as before
        finally { _running = false; }
    }

    private async Task Moment()
    {
        do await Task.Delay(LookEvery).ConfigureAwait(true);
        while (disturbs() is not null);
    }

    private async Task Pass()
    {
        await Moment().ConfigureAwait(true);
        var all = posters();
        var missing = await Task.Run(() => all.OfType<string>().Distinct().Take(Most).Where(artwork.NeedsDownload).ToList()).ConfigureAwait(true);
        if (missing.Count == 0) return;
        log.Line($"media: {missing.Count} of {all.Count} posters are not on this PC yet; fetched while nothing else happens (setting KeepPostersReady)");
        int had = 0, failed = 0;
        foreach (var few in missing.Chunk(AtOnce))
        {
            if (disturbs() is not null) await Moment().ConfigureAwait(true);
            foreach (bool ok in await Task.WhenAll(few.Select(artwork.KeepAsync)).ConfigureAwait(true))
                if (ok) { had++; failed = 0; } else failed++;
            if (failed < GiveUpAfter) continue;
            log.Warn($"media: {had} poster(s) fetched, then none came; tried again when the library changes");
            return;
        }
        log.Line($"media: {had} poster(s) fetched and kept");
    }
}
