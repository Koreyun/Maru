using System;
using Couch.Shell.Input;

namespace Couch.Shell.Controls.Keyboard;

/// <summary>
/// Where the cursor is on the on-screen keyboard and how the D-pad moves it. Pure.
///
/// Wrap rules:
/// - Left and right wrap around within a row (from P, right goes to Q), so any key in a row is
///   at most half a row away.
/// - Up and down never wrap: from the top or bottom row they report <see cref="KeyMove.Leave"/>
///   and the page moves the focus to whatever lies above or below the keyboard (the results).
/// - Up and down keep the column: the cursor remembers where it was across wide keys, so going
///   down from E onto space and back up returns to E, not to the start of space.
/// </summary>
public sealed class KeyboardNavigator
{
    private double? _column;

    public KeyboardNavigator(KeyboardLayout layout) => Layout = layout;

    public KeyboardLayout Layout { get; private set; }
    public int Row { get; private set; }
    public int Index { get; private set; }

    public KeyDef Current => Layout.Rows[Row][Index];

    /// <summary>Puts the cursor on a key (for a touch, a click, or focus arriving from outside).</summary>
    public void MoveTo(int row, int index)
    {
        Row = Math.Clamp(row, 0, Layout.Rows.Count - 1);
        Index = Math.Clamp(index, 0, Layout.Rows[Row].Count - 1);
        _column = null;
    }

    /// <summary>Focus comes into the keyboard from above (top row) or below (bottom row), at x in key units.</summary>
    public void Enter(bool fromAbove, double x)
    {
        Row = fromAbove ? 0 : Layout.Rows.Count - 1;
        Index = Layout.IndexAt(Row, x);
        _column = x;
    }

    /// <summary>A different layout: the cursor stays on the same spot (same row, the key at the same place).</summary>
    public void Switch(KeyboardLayout layout)
    {
        double x = _column ?? Layout.CenterOf(Row, Index);
        Layout = layout;
        Row = Math.Min(Row, layout.Rows.Count - 1);
        Index = layout.IndexAt(Row, x);
    }

    public KeyMove Move(NavAction direction)
    {
        var keys = Layout.Rows[Row];
        switch (direction)
        {
            case NavAction.Left:
                Index = (Index - 1 + keys.Count) % keys.Count;
                _column = null;
                return KeyMove.Moved;
            case NavAction.Right:
                Index = (Index + 1) % keys.Count;
                _column = null;
                return KeyMove.Moved;
            case NavAction.Up or NavAction.Down:
                int row = Row + (direction == NavAction.Up ? -1 : 1);
                if (row < 0 || row >= Layout.Rows.Count) return KeyMove.Leave;
                double x = _column ??= Layout.CenterOf(Row, Index);
                Row = row;
                Index = Layout.IndexAt(row, x);
                return KeyMove.Moved;
            default:
                return KeyMove.None;
        }
    }
}

public enum KeyMove
{
    /// <summary>Not a direction.</summary>
    None,
    Moved,
    /// <summary>Off the top or bottom edge: the focus should leave the keyboard.</summary>
    Leave,
}
