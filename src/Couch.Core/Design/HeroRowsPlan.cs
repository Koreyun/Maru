namespace Couch.Core.Design;

/// <summary>How much of a row shows below the top shelf.</summary>
public enum RowShow
{
    /// <summary>Scrolled away above, or below the screen: nothing of it shows.</summary>
    Hidden,

    /// <summary>
    /// Only its title. No longer used by the plan: a title peeking alone under the shelf read as a
    /// stray label. Kept so the rows' code reads the same.
    /// </summary>
    TitleOnly,

    /// <summary>The whole row, title and tiles.</summary>
    Full,
}

/// <summary>Where a hero-and-rows page (Home, Films and shows) stands for one focus position.</summary>
public sealed record HeroRowsLayout(bool Compact, double HeroHeight, double Offset, IReadOnlyList<RowShow> Rows)
{
    /// <summary>The height left for the rows under the shelf.</summary>
    public double Viewport(double pageHeight) => pageHeight - HeroHeight;
}

/// <summary>
/// The tvOS home rule, as numbers. With focus on the shelf or the first row the shelf is full
/// size (shrunk only as far as needed for the first row to fit whole) and the first row sits
/// under it. Moving down past the first row, the shelf shrinks to its compact height and the
/// rows move up one row per press: the focused row is always the top one, whole, with its
/// title. Below it, every row that fits whole above the hint bar's band shows; nothing else
/// does (no cut row, no title alone). Moving back up to the first row restores the shelf.
/// </summary>
public static class HeroRowsPlan
{
    /// <param name="focusedRow">The row holding focus; -1 for the shelf itself.</param>
    /// <param name="rowHeights">Each row's height: title, tiles and the room after them.</param>
    /// <param name="titleHeight">A row title's height plus the gap to its tiles (what a title-only peek needs).</param>
    /// <param name="pageHeight">The page (the 1080 design canvas).</param>
    /// <param name="bottomInset">What must stay clear at the bottom (the hint bar's band): a whole row's tiles end above it.</param>
    /// <param name="rowTail">The room each row keeps after its tiles (for the lift's shadow); it may run into the safe area.</param>
    private const double Slack = 0.5; // layout rounding

    public static HeroRowsLayout For(int focusedRow, IReadOnlyList<double> rowHeights, double titleHeight,
        double pageHeight = DesignTokens.ReferenceHeight, double heroHeight = DesignTokens.Size.TopShelfHeight,
        double compactHeight = DesignTokens.Size.TopShelfCompactHeight, double bottomInset = DesignTokens.Size.HintBarReserve,
        double rowTail = DesignTokens.Space.Xxl)
    {
        bool compact = focusedRow >= 1 && focusedRow < rowHeights.Count;
        double hero = compact ? compactHeight
            : rowHeights.Count == 0 ? heroHeight
            : Math.Min(heroHeight, pageHeight - bottomInset - (rowHeights[0] - rowTail));
        double viewport = pageHeight - hero;
        double offset = 0;
        if (compact)
        {
            // The focused row goes to the top, unless that would leave the screen below it empty:
            // near the end the rows stop where the last one ends above the hint bar's band, on a
            // row boundary, so rows above the focused one stay in view (no near-empty Home).
            double total = rowHeights.Sum(), before = 0;
            for (int i = 0; i < focusedRow; i++) before += rowHeights[i];
            double end = total - rowTail - (viewport - bottomInset);
            double boundary = 0;
            for (int i = 0; i < rowHeights.Count && boundary < end - Slack; i++) boundary += rowHeights[i];
            offset = Math.Min(before, Math.Max(0, boundary));
        }
        var rows = new RowShow[rowHeights.Count];
        double top = -offset;
        bool cut = false;
        for (int i = 0; i < rowHeights.Count; i++)
        {
            double bottom = top + rowHeights[i];
            if (top < -Slack || cut) rows[i] = RowShow.Hidden;
            else if (bottom - rowTail <= viewport - bottomInset + Slack) rows[i] = RowShow.Full;
            else
            {
                // The first row that does not fit whole, and every one after it: nothing shows.
                rows[i] = RowShow.Hidden;
                cut = true;
            }
            top = bottom;
        }
        return new HeroRowsLayout(compact, hero, offset, rows);
    }
}
