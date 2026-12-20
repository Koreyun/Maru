using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Logging;
using Couch.Media.Plex;
using Serilog;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// The servers' libraries kept while the shell runs, one per server (PlexRoute). A library is the
/// sign-in's that read it: its films, play states and the server's token for that account. Another
/// sign-in on the same server (signing out, then in as someone else) gets a library of its own, and
/// signing out lets them all go.
/// </summary>
public sealed class PlexLibraryKeeper
{
    private readonly Dictionary<string, PlexLibrary> _kept = new(StringComparer.Ordinal);

    /// <summary>Raised (under no lock) with the machine id of a library let go, so what was built on it goes too.</summary>
    public event Action<string>? Dropped;

    /// <summary>The same sign-in on the same server: the token the account was given for it is the same.</summary>
    public static bool SameSignIn(PlexServer kept, PlexServer now) =>
        string.Equals(kept.MachineId, now.MachineId, StringComparison.Ordinal) && string.Equals(kept.AccessToken, now.AccessToken, StringComparison.Ordinal);

    /// <summary>The server's library, made the first time, and made again for another sign-in.</summary>
    public PlexLibrary Get(PlexServer server, Func<PlexLibrary> make, ILogger log)
    {
        bool dropped = false;
        PlexLibrary library;
        lock (_kept)
        {
            if (_kept.TryGetValue(server.MachineId, out var kept))
            {
                if (SameSignIn(kept.Server, server))
                {
                    // Its addresses may have changed since (another network, a new lease).
                    kept.Server = server;
                    return kept;
                }
                log.Line($"plex: {server.Name}: another sign-in; the last one's films, shows and token are let go");
                dropped = true;
            }
            library = make();
            _kept[server.MachineId] = library;
        }
        if (dropped) Dropped?.Invoke(server.MachineId);
        return library;
    }

    public PlexLibrary? Find(string machineId)
    {
        lock (_kept) return _kept.GetValueOrDefault(machineId);
    }

    public IReadOnlyList<PlexLibrary> All
    {
        get { lock (_kept) return [.. _kept.Values]; }
    }

    /// <summary>
    /// Keeps only the libraries of these servers, as this sign-in has them; every one when signed
    /// out (<paramref name="servers"/> empty). Says how many were let go.
    /// </summary>
    public int KeepOnly(IReadOnlyList<PlexServer> servers, ILogger log)
    {
        List<string> gone;
        lock (_kept)
        {
            gone = [.. _kept.Where(k => !servers.Any(s => SameSignIn(k.Value.Server, s))).Select(k => k.Key)];
            foreach (var id in gone) _kept.Remove(id);
        }
        if (gone.Count > 0) log.Line($"plex: {gone.Count} server librar{(gone.Count == 1 ? "y" : "ies")} let go (signed out, or no longer this sign-in's)");
        foreach (var id in gone) Dropped?.Invoke(id);
        return gone.Count;
    }
}
