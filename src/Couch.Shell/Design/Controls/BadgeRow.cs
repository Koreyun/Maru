using Avalonia;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A list row with a short outlined badge at its end ("Matches this file" on a subtitle found
/// for this exact release, P6). The badge is drawn in the row's own foreground, so it reads on
/// the dark row and on the white focused one alike; it is never focusable and never filled
/// (badges are outlined everywhere, as the certification's). Value goes under the title
/// (<see cref="CouchListRow.ValueBelow"/>) when the row says two things.
/// </summary>
public class CouchBadgeRow : CouchListRow
{
    public static readonly StyledProperty<string?> BadgeProperty = AvaloniaProperty.Register<CouchBadgeRow, string?>(nameof(Badge));

    public string? Badge { get => GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
}
