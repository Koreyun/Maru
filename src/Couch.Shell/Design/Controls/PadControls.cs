using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A pad's battery, drawn by us: an outlined cell with a nub, filled to its level (a quarter per
/// XInput step, or the percent when Windows gives one). Quiet: TextSecondary; Low and Empty
/// (not charging) in Error, the only time it draws the eye. Nothing for an unknown level.
/// </summary>
public sealed class CouchBatteryGlyph : Control
{
    public static readonly StyledProperty<PadBattery> BatteryProperty =
        AvaloniaProperty.Register<CouchBatteryGlyph, PadBattery>(nameof(Battery), PadBattery.Unknown);

    static CouchBatteryGlyph() => AffectsRender<CouchBatteryGlyph>(BatteryProperty);

    public CouchBatteryGlyph()
    {
        Width = T.Size.BatteryWidth;
        Height = T.Size.BatteryHeight;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public PadBattery Battery { get => GetValue(BatteryProperty); set => SetValue(BatteryProperty, value); }

    /// <summary>How full the cell is drawn (0..1).</summary>
    public static double Fill(PadBattery b) => b.Percent is { } p ? Math.Clamp(p / 100.0, 0.08, 1) : b.Level switch
    {
        BatteryLevel.Empty => 0.08,
        BatteryLevel.Low => 0.25,
        BatteryLevel.Medium => 0.6,
        BatteryLevel.Full => 1,
        _ => 0,
    };

    /// <summary>The resource the battery is drawn in: Error when low, else TextSecondary.</summary>
    public static string ColourKey(PadBattery b) => b.IsLow ? "Error" : "TextSecondary";

    public override void Render(DrawingContext context)
    {
        if (Battery.Level == BatteryLevel.Unknown) return;
        double stroke = T.Size.BatteryStroke;
        var brush = Brush(ColourKey(Battery));
        double nub = stroke * 1.5;
        var body = new Rect(stroke / 2, stroke / 2, Bounds.Width - nub - stroke, Bounds.Height - stroke);
        double radius = body.Height * 0.25;
        context.DrawRectangle(null, new Pen(brush, stroke), body, radius, radius);
        double nubHeight = body.Height * 0.45;
        context.DrawRectangle(brush, null, new Rect(body.Right + stroke / 2, (Bounds.Height - nubHeight) / 2, nub, nubHeight), stroke / 2, stroke / 2);
        var inner = body.Deflate(stroke * 1.5);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        context.DrawRectangle(brush, null, inner.WithWidth(inner.Width * Fill(Battery)), radius / 2, radius / 2);
    }

    private static IBrush Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) == true && v is IBrush b ? b : Brushes.Gray;
}

/// <summary>
/// The pads' status, in the three places it shows:
/// <list type="bullet">
/// <item>Home's and Games' corner (<see cref="Corner"/>): per pad on its own battery, "Controller 80%",
/// with the player number when more than one pad is connected. Top right in the safe
/// area, not focusable, hidden for a wired pad or an unknown level.</item>
/// <item>The quick menu (<see cref="Strip"/>): every pad compact on one line, its player number
/// and battery (or Wired).</item>
/// <item>Settings › Controllers and remote (<see cref="Lines"/>): a line per pad, its name (and player
/// number), and the battery in words.</item>
/// </list>
/// </summary>
public static class PadStatusView
{
    /// <summary>Marks Home's corner (tests and screenshots find it by this).</summary>
    public const string CornerTag = "pad-status";

    /// <summary>"Controller 2" with more than one pad, else the pad's own name.</summary>
    public static string Title(PadInfo pad, bool showPlayer) => showPlayer ? $"Controller {pad.Player}" : pad.Name;

    /// <summary>What follows the title: the pad's name with players shown, then its battery ("DualSense · 80%").</summary>
    public static string Detail(PadInfo pad, bool showPlayer) =>
        showPlayer ? $"{pad.Name} · {PadBatteryRules.Words(pad)}" : PadBatteryRules.Words(pad);

    /// <summary>
    /// The corner of a space: the pads with a battery worth showing, in quiet words on the tabs' line
    /// ("Controller 80%"), straight over the page's own ink; not visible when there is none.
    /// </summary>
    public static StackPanel Corner(PadSnapshot pads)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.L,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsHitTestVisible = false,
            Tag = CornerTag,
        };
        Fill(row, pads);
        return row;
    }

    /// <summary>Puts the pads into an existing corner (a page keeps one and refills it on every change).</summary>
    public static void Fill(StackPanel corner, PadSnapshot pads)
    {
        corner.Children.Clear();
        foreach (var pad in pads.WithBattery) corner.Children.Add(Words(pad, pads.ShowPlayers));
        corner.IsVisible = corner.Children.Count > 0;
    }

    /// <summary>"Controller 80%", "Controller 2 low": with more than one pad its player number, the percent when Windows gives one. Error when low.</summary>
    private static TextBlock Words(PadInfo pad, bool showPlayer)
    {
        string level = pad.Battery.Percent is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%" : pad.Battery.Level.ToString().ToLowerInvariant();
        var t = Text($"Controller {(showPlayer ? pad.Player + " " : "")}{level}", "caption numeric tertiary");
        if (pad.Battery.IsLow) t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("Error"));
        return t;
    }

    /// <summary>
    /// One pad, compact: the controller icon, the player number with more than one pad, and the
    /// battery (or "Wired" in the quick menu's strip, which lists every pad).
    /// </summary>
    public static StackPanel One(PadInfo pad, bool showPlayer)
    {
        var icon = Icon();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.S, Children = { icon } };
        if (showPlayer) row.Children.Add(Text(pad.Player.ToString(System.Globalization.CultureInfo.InvariantCulture), "caption secondary"));
        if (pad.ShowsBattery) row.Children.Add(new CouchBatteryGlyph { Battery = pad.Battery });
        else if (pad.Link == PadLink.Wired) row.Children.Add(Text("Wired", "caption secondary"));
        return row;
    }

    /// <summary>The quick menu's one line: every pad, compact, side by side (it wraps with bigger text).</summary>
    public static WrapPanel Strip(PadSnapshot pads)
    {
        var strip = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = T.Space.L, LineSpacing = T.Space.S, Focusable = false };
        foreach (var pad in pads.Pads) strip.Children.Add(One(pad, pads.ShowPlayers));
        return strip;
    }

    /// <summary>
    /// A line for the quick menu and Settings: icon, the battery glyph when it shows, then title and
    /// detail; and, with <paramref name="find"/>, a "Find" button for a pad that can rumble (Core
    /// PadFind: that pad alone buzzes), the design system's own button.
    /// </summary>
    /// <param name="findColumn">A line in a list with a Find somewhere: as tall as that button, with or without one, so the lines stay evenly apart.</param>
    public static Control Line(PadInfo pad, bool showPlayer, Action<PadInfo>? find = null, bool batteryColumn = false, bool findColumn = false)
    {
        // One line a pad ("Controller 2 · DualSense · 15%, low"), so the list stays short.
        var words = Text($"{Title(pad, showPlayer)} · {Detail(pad, showPlayer)}", "caption");
        var dock = new DockPanel { LastChildFill = true, MinHeight = findColumn ? T.Floor.GamesChipHeight : 0 };
        var icon = Icon();
        icon.Margin = new Thickness(0, 0, T.Space.M, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        if (pad.ShowsBattery)
        {
            // Beside the controller icon, as in Home's corner (icon, then battery): docked right it
            // sat a screen's width from its own line, next to another pad's Find.
            var battery = new CouchBatteryGlyph { Battery = pad.Battery, Margin = new Thickness(0, 0, T.Space.M, 0), VerticalAlignment = VerticalAlignment.Center, Tag = BatteryTag };
            DockPanel.SetDock(battery, Dock.Left);
            dock.Children.Add(battery);
        }
        else if (batteryColumn)
        {
            // A wired pad among pads with batteries keeps the battery's room: every line's words start on one edge.
            var room = new Control { Width = T.Size.BatteryWidth, Margin = new Thickness(0, 0, T.Space.M, 0) };
            DockPanel.SetDock(room, Dock.Left);
            dock.Children.Add(room);
        }
        if (find is not null && PadFind.CanFind(pad))
        {
            var button = new CouchButton { Content = PadFind.ButtonText, Margin = new Thickness(T.Space.M, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = FindTag + pad.Id, Classes = { "small" } };
            button.Click += (_, _) => find(pad);
            DockPanel.SetDock(button, Dock.Right);
            dock.Children.Add(button);
        }
        dock.Children.Add(words);
        return dock;
    }

    /// <summary>Marks a line's battery glyph (tests find it by this).</summary>
    public const string BatteryTag = "pad-battery";

    /// <summary>The Find button's tag, followed by the pad's id (tests and screenshots find it by this).</summary>
    public const string FindTag = "pad-find:";

    /// <summary>Every pad's line, or one quiet line when none is connected.</summary>
    public static StackPanel Lines(PadSnapshot pads, string noneText = "No controller connected", Action<PadInfo>? find = null)
    {
        // Lines as tall as a Find need less between them than bare words do.
        bool findColumn = find is not null && pads.Pads.Any(PadFind.CanFind);
        var list = new StackPanel { Spacing = findColumn ? T.Space.Xs : T.Space.S, Focusable = false };
        if (pads.Pads.Count == 0) list.Children.Add(Text(noneText, "caption secondary"));
        bool batteryColumn = pads.Pads.Any(p => p.ShowsBattery);
        foreach (var pad in pads.Pads) list.Children.Add(Line(pad, pads.ShowPlayers, find, batteryColumn, findColumn));
        return list;
    }

    private static PathIcon Icon()
    {
        var icon = new PathIcon
        {
            Data = Application.Current?.TryGetResource("IconController", null, out var g) == true ? g as Geometry : null,
            Width = T.Size.IconSize,
            Height = T.Size.IconSize,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.Bind(PathIcon.ForegroundProperty, icon.GetResourceObservable("TextSecondary"));
        return icon;
    }

    private static TextBlock Text(string text, string classes)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes.Split(' ')) t.Classes.Add(c);
        return t;
    }
}
