using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>The words and the small facts for completion and your rating, the same on every games screen.</summary>
public static class GameMarkText
{
    /// <summary>The completion sheet's first choice, and the Completion row's value when none is set.</summary>
    public const string NoStatus = "No status";

    /// <summary>The Completion row's value: the status, or <see cref="NoStatus"/>.</summary>
    public static string Status(CompletionStatus? status) => status is { } s ? GameMarks.Name(s) : NoStatus;

    /// <summary>The Completion filter chip: "Any status", or the status chosen.</summary>
    public static string FilterLabel(CompletionStatus? status) => status is { } s ? GameMarks.Name(s) : "Any status";

    /// <summary>"4 of 5 stars", "Not rated".</summary>
    public static string Stars(int? stars) => stars is { } n and > 0 ? $"{n} of {GameMarks.MaxRating} stars" : "Not rated";

    /// <summary>
    /// The game's marks on its details page: the status as an outlined badge (a fact, never a
    /// control, like the age rating) and your stars. Null when the game has neither, so the page
    /// shows nothing rather than "No status".
    /// </summary>
    public static Control? Chips(GameMark mark)
    {
        if (mark.IsEmpty) return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.M, HorizontalAlignment = HorizontalAlignment.Left };
        if (mark.Completion is { } status) row.Children.Add(new RatingBadge { Text = GameMarks.Name(status), Tag = "completion" });
        if (mark.Rating is { } stars and > 0)
        {
            var starRow = new StarRating { Value = stars, Maximum = GameMarks.MaxRating, Tag = "rating" };
            Avalonia.Automation.AutomationProperties.SetName(starRow, Stars(stars));
            row.Children.Add(starRow);
        }
        return row;
    }
}
