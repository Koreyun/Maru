using System;
using System.Collections.Generic;

namespace Couch.Core.Design;

/// <summary>
/// How much decoded artwork the shell keeps in memory (setting ShellArtworkMemoryMb), per
/// picture cache (games, films and shows). At the TV's size a cover is 560 x 840 (1.9 MB), a
/// wide tile 960 x 540 (2.1 MB) and the shelf's art 3840 x 2160 (33 MB): 512 MB keeps one
/// screen of Home or a space (the shelf, its logo, 16 tiles: about 65 MB), a screen either
/// side to glide into, and nine more shelf pictures to move back to (a row of 12 games whole),
/// without decoding again. Pictures past the bound are only dropped from the cache: one still on
/// screen stays until its control lets go of it.
/// </summary>
public static class PictureMemory
{
    public const int DefaultMb = 512;

    /// <summary>One picture at the TV's size, 4 bytes a pixel.</summary>
    public static long BytesOf(int width, int height) => (long)Math.Max(0, width) * Math.Max(0, height) * 4;

    /// <summary>The bound for the setting: null (no bound) when it is 0 or less, else that many MB.</summary>
    public static long? BytesFor(int megabytes) => megabytes <= 0 ? null : megabytes * 1024L * 1024L;
}

/// <summary>
/// A cache that keeps what was used most recently, up to a number of bytes (null: no bound).
/// The newest entry is always kept, even alone over the bound. Thread-safe. Each entry's size
/// is given when it is added (a picture's is known only once it is decoded).
/// </summary>
public sealed class LruByBytes<TKey, TValue>(long? bound) where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, long Bytes)>> _map = new();
    private readonly LinkedList<(TKey Key, TValue Value, long Bytes)> _order = new();
    private long _bytes;
    private int _evicted;

    public long? Bound { get; } = bound;

    /// <summary>The bytes kept now.</summary>
    public long Bytes { get { lock (_gate) return _bytes; } }

    public int Count { get { lock (_gate) return _map.Count; } }

    /// <summary>Entries dropped for the bound so far.</summary>
    public int Evicted { get { lock (_gate) return _evicted; } }

    /// <summary>The kept value, which becomes the most recent.</summary>
    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    /// <summary>Keeps <paramref name="value"/> as the most recent (replacing one under the same key), then drops the least recent past the bound.</summary>
    public void Add(TKey key, TValue value, long bytes)
    {
        bytes = Math.Max(0, bytes);
        lock (_gate)
        {
            if (_map.Remove(key, out var old))
            {
                _order.Remove(old);
                _bytes -= old.Value.Bytes;
            }
            _map[key] = _order.AddFirst((key, value, bytes));
            _bytes += bytes;
            while (Bound is { } limit && _bytes > limit && _order.Last is { } last && last != _order.First)
            {
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
                _evicted++;
            }
        }
    }
}
