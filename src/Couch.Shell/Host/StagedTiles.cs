using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// A page of tile rows shows its first frame sooner (setting ShellStageRowTiles): the tiles past
/// the first screenful of each row, and all but the first tile of the rows below the screen's
/// foot, are built hidden, and shown again one row a frame, top down, once the page has drawn. Avalonia applies a tile's template when it is first measured, and a hidden
/// control is not measured, so the first layout of a freshly built page (the Games space on a
/// tab switch: 40-odd tiles) does only the tiles you can see. What you see does not change: the
/// hidden tiles stand past the screen's right edge or below its foot, the rows keep their height
/// (each row keeps its first tile), and every tile is back within a few frames.
/// </summary>
public sealed class StagedTiles
{
    /// <summary>Set by the shell at start from ShellStageRowTiles; off elsewhere (tests and screenshots build every tile at once).</summary>
    public static bool Enabled { get; set; }

    private readonly List<List<Control>> _rows = [];
    private Control? _page;
    private bool _waiting;
    private TimeSpan _lastFrame = TimeSpan.MinValue;

    /// <summary>
    /// The rows on screen when a row page opens: under the shelf (TopShelfHeight) the first row
    /// and the top of the second (HeroRows). Rows from here down keep only their first tile.
    /// </summary>
    public const int RowsOnScreen = 2;

    /// <summary>How many tiles of a row stay shown: those that fit across the screen and one more for the first move right; one below the screen.</summary>
    public static int Keep(double tileWidth, int rowIndex) => rowIndex >= RowsOnScreen ? 1 :
        (int)Math.Ceiling((T.ReferenceWidth - T.SafeArea.Horizontal) / (tileWidth + T.Size.TileGap)) + 1;

    /// <summary>Rows still holding hidden tiles (tests).</summary>
    public int Pending => _rows.Count;

    /// <summary>Hides the row's tiles past <see cref="Keep"/> (nothing when staging is off). Rows go in top to bottom.</summary>
    /// <param name="perFrame">At most this many of them come back a frame, for a long row (search's sixty); 0: the whole row in one.</param>
    public void Hide(Panel row, double tileWidth, int rowIndex, int perFrame = 0)
    {
        if (!Enabled) return;
        int keep = Keep(tileWidth, rowIndex);
        List<Control>? hidden = null;
        for (int i = keep; i < row.Children.Count; i++)
        {
            var c = row.Children[i];
            if (!c.IsVisible) continue; // hidden for its own reasons: left as it is
            c.IsVisible = false;
            (hidden ??= []).Add(c);
            if (perFrame > 0 && hidden.Count == perFrame)
            {
                _rows.Add(hidden);
                hidden = null;
            }
        }
        if (hidden is not null) _rows.Add(hidden);
    }

    /// <summary>Forgets what is hidden without showing it (the rows were built again).</summary>
    public void Clear() => _rows.Clear();

    /// <summary>Shows every hidden tile now.</summary>
    public void ShowAll()
    {
        foreach (var row in _rows) Show(row);
        _rows.Clear();
    }

    /// <summary>
    /// Once <paramref name="page"/> is on screen: lets the frame that first draws it go by, then
    /// shows one row a frame, top down. Call as the page is attached; when it leaves the screen
    /// first, the rest waits for the next time it is attached.
    /// </summary>
    public void ShowAfterFirstFrame(Control page)
    {
        _page = page;
        if (_rows.Count == 0 || _waiting || TopLevel.GetTopLevel(page) is null) return;
        _waiting = true;
        AtNextFrame(show: false);
    }

    /// <summary>
    /// At the start of the next frame (before its layout), shows the next row, so it is laid out
    /// and drawn in that frame alone; then waits for that frame to end (Background runs after the
    /// frame's layout and drawing) before asking for the next one.
    /// </summary>
    private void AtNextFrame(bool show)
    {
        if (_rows.Count == 0 || _page is null || TopLevel.GetTopLevel(_page) is not { } top)
        {
            _waiting = false; // done, or off screen: resumed when attached again
            return;
        }
        top.RequestAnimationFrame(frame =>
        {
            // One row a frame: a render that comes again within the same frame time waits for the next.
            if (show && frame != _lastFrame && _rows.Count > 0 && _page is not null && TopLevel.GetTopLevel(_page) is not null)
            {
                Show(_rows[0]);
                _rows.RemoveAt(0);
            }
            _lastFrame = frame;
            Dispatcher.UIThread.Post(() => AtNextFrame(show: true), DispatcherPriority.Background);
        });
    }

    private static void Show(List<Control> row)
    {
        foreach (var c in row) c.IsVisible = true;
    }
}
