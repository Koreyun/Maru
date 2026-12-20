namespace Couch.Media.Playback;

/// <summary>
/// One picture handed to the player to draw over the video (mpv's overlay-add): premultiplied
/// BGRA, 4 bytes a pixel (B, G, R, A in memory), <see cref="Stride"/> bytes a row, the first pixel
/// at <see cref="Offset"/> in <see cref="Pixels"/>. It is placed at (<see cref="X"/>,
/// <see cref="Y"/>) in the video window's pixels and drawn <see cref="DisplayWidth"/> x
/// <see cref="DisplayHeight"/> there (the same as its size unless it is scaled).
/// </summary>
public sealed record OverlayImage(int X, int Y, int Width, int Height, int Stride, byte[] Pixels, int Offset, int DisplayWidth, int DisplayHeight);

/// <summary>What changed in one band of the overlay since the last frame.</summary>
public enum OverlayBandChange
{
    /// <summary>The band has something new to draw: show <see cref="OverlayBandUpdate.Image"/>.</summary>
    Show,
    /// <summary>The band became wholly transparent: take its picture away.</summary>
    Remove,
}

/// <summary>One band's change: its overlay id, and the picture (for Show).</summary>
public sealed record OverlayBandUpdate(int Id, OverlayBandChange Change, OverlayImage? Image);

/// <summary>
/// The player's overlay as mpv draws it: the full-screen overlay picture is cut into horizontal
/// bands, each its own mpv overlay (ids <c>firstId</c> up), so a frame sends mpv only the bands
/// whose pixels changed, and
/// a band with nothing in it is removed rather than sent as transparent pixels. Each band is
/// trimmed to its drawn pixels' box, so a lone Skip intro button is a small picture. Pure pixel
/// logic: the frames come from the shell (an Avalonia drawing), the updates go to <see cref="IPlayer"/>.
/// </summary>
public sealed class OverlayBands
{
    /// <summary>mpv takes overlay ids 0 to 63.</summary>
    public const int MaxIds = 64;

    private readonly int _bandCount;
    private readonly int _firstId;
    private byte[]? _previous;
    private int _width, _height;
    private readonly bool[] _shown;

    public OverlayBands(int bandCount = 8, int firstId = 0)
    {
        if (bandCount < 1 || firstId < 0 || firstId + bandCount > MaxIds) throw new ArgumentOutOfRangeException(nameof(bandCount), $"bands {bandCount} from id {firstId} do not fit mpv's {MaxIds} overlay ids");
        _bandCount = bandCount;
        _firstId = firstId;
        _shown = new bool[bandCount];
    }

    public int BandCount => _bandCount;

    /// <summary>True when any band is on screen.</summary>
    public bool AnyShown => _shown.Any(s => s);

    /// <summary>The overlay ids this uses, for taking every band away.</summary>
    public IEnumerable<int> Ids => Enumerable.Range(_firstId, _bandCount);

    /// <summary>The rows of band <paramref name="band"/> in a frame <paramref name="height"/> rows high.</summary>
    public (int Top, int Bottom) Rows(int band, int height)
    {
        int top = (int)((long)height * band / _bandCount);
        int bottom = (int)((long)height * (band + 1) / _bandCount);
        return (top, bottom);
    }

    /// <summary>
    /// Compares the new frame (premultiplied BGRA, <paramref name="width"/> x <paramref name="height"/>,
    /// rows packed: stride = width * 4) with the last one and says what to send. The frame is
    /// placed at (<paramref name="x"/>, <paramref name="y"/>) in the window and scaled by
    /// <paramref name="scale"/> (1: drawn pixel for pixel). The buffer is kept as the new "last
    /// frame": the caller must not write to it afterwards (hand in a fresh one each time).
    /// </summary>
    public IReadOnlyList<OverlayBandUpdate> Update(byte[] frame, int width, int height, int x = 0, int y = 0, double scale = 1)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int stride = width * 4;
        if (frame.Length < stride * height) throw new ArgumentException($"the frame has {frame.Length} bytes, {width} x {height} needs {stride * height}", nameof(frame));
        bool sizeChanged = _previous is null || width != _width || height != _height;
        var updates = new List<OverlayBandUpdate>();
        for (int b = 0; b < _bandCount; b++)
        {
            var (top, bottom) = Rows(b, height);
            if (bottom <= top) continue;
            if (!sizeChanged && SameRows(_previous!, frame, stride, top, bottom)) continue;
            var box = DrawnBox(frame, width, top, bottom);
            if (box is not { } r)
            {
                if (_shown[b]) updates.Add(new OverlayBandUpdate(_firstId + b, OverlayBandChange.Remove, null));
                _shown[b] = false;
                continue;
            }
            int dx = x + (int)Math.Round(r.Left * scale), dy = y + (int)Math.Round(r.Top * scale);
            int dw = Math.Max(1, x + (int)Math.Round(r.Right * scale) - dx), dh = Math.Max(1, y + (int)Math.Round(r.Bottom * scale) - dy);
            var image = new OverlayImage(dx, dy, r.Right - r.Left, r.Bottom - r.Top, stride, frame, r.Top * stride + r.Left * 4, dw, dh);
            updates.Add(new OverlayBandUpdate(_firstId + b, OverlayBandChange.Show, image));
            _shown[b] = true;
        }
        _previous = frame;
        _width = width;
        _height = height;
        return updates;
    }

    /// <summary>Every shown band to remove (the overlay hides, the page closes); forgets the last frame.</summary>
    public IReadOnlyList<OverlayBandUpdate> Clear()
    {
        var updates = new List<OverlayBandUpdate>();
        for (int b = 0; b < _bandCount; b++)
            if (_shown[b]) { updates.Add(new OverlayBandUpdate(_firstId + b, OverlayBandChange.Remove, null)); _shown[b] = false; }
        _previous = null;
        return updates;
    }

    private static bool SameRows(byte[] a, byte[] b, int stride, int top, int bottom) =>
        a.AsSpan(top * stride, (bottom - top) * stride).SequenceEqual(b.AsSpan(top * stride, (bottom - top) * stride));

    /// <summary>The box (left, top, right, bottom; right and bottom exclusive) of pixels with any alpha in the rows, or null.</summary>
    internal static (int Left, int Top, int Right, int Bottom)? DrawnBox(byte[] frame, int width, int top, int bottom)
    {
        int stride = width * 4;
        int left = width, right = -1, first = -1, last = -1;
        for (int row = top; row < bottom; row++)
        {
            var line = frame.AsSpan(row * stride, stride);
            int l = -1;
            for (int px = 0; px < width; px++) if (line[px * 4 + 3] != 0) { l = px; break; }
            if (l < 0) continue;
            int r = l;
            for (int px = width - 1; px > l; px--) if (line[px * 4 + 3] != 0) { r = px; break; }
            if (first < 0) first = row;
            last = row;
            left = Math.Min(left, l);
            right = Math.Max(right, r);
        }
        return first < 0 ? null : (left, first, right + 1, last + 1);
    }

    /// <summary>True when every colour byte is at most its pixel's alpha (what premultiplied BGRA means).</summary>
    public static bool IsPremultiplied(ReadOnlySpan<byte> bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (bgra[i] > a || bgra[i + 1] > a || bgra[i + 2] > a) return false;
        }
        return true;
    }

    /// <summary>Straight alpha to premultiplied, in place (for a drawing that comes back unpremultiplied).</summary>
    public static void Premultiply(Span<byte> bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 255) continue;
            bgra[i] = (byte)((bgra[i] * a + 127) / 255);
            bgra[i + 1] = (byte)((bgra[i + 1] * a + 127) / 255);
            bgra[i + 2] = (byte)((bgra[i + 2] * a + 127) / 255);
        }
    }
}
