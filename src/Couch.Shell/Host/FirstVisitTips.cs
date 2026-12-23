using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Browse;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>One thing worth knowing about a tab, shown the first time it is opened.</summary>
/// <param name="Id">Its name in views.json once it has been seen; never change one that has shipped.</param>
/// <param name="Buttons">The buttons it names, in order.</param>
/// <param name="Uses">The presses that show the person knows it: the line goes at once.</param>
public sealed record FirstVisitTip(string Id, string Route, IReadOnlyList<HintButton> Buttons, string Text, params NavAction[] Uses);

/// <summary>
/// The one-time hints: what the bumpers, Menu and X do, on the tab where they matter, the first
/// time it is opened. A line leaves when its button is used, or after Motion.TipHold on screen,
/// and never comes back. Leaving a tab early keeps its lines for the next visit. This class is
/// the rule; the frame draws the lines (NavigationFrame.ShowTips).
/// </summary>
public sealed class FirstVisitTips
{
    /// <summary>What the lines say, by tab. Music, Search and Settings explain themselves.</summary>
    public static IReadOnlyList<FirstVisitTip> All { get; } =
    [
        new("tip.home.tabs", ShellRoutes.Home, [HintButton.LB, HintButton.RB], "Switch tabs", NavAction.PreviousTab, NavAction.NextTab),
        new("tip.home.quick", ShellRoutes.Home, [HintButton.Menu], "Menu, with sound, power and more", NavAction.Menu, NavAction.View),
        new("tip.games.options", ShellRoutes.Games, [HintButton.X], "Favourites, hide and more", NavAction.X),
        new("tip.games.ingame", ShellRoutes.Games, [HintButton.View, HintButton.Menu], "Hold both for the menu in a game or app"),
        new("tip.watch.options", ShellRoutes.Media, [HintButton.X], "Mark watched and more", NavAction.X),
    ];

    /// <summary>How often the shell looks, while a tab has lines left.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    private readonly ViewMemory _memory;
    private readonly Func<string?> _route;
    private readonly Func<bool> _ready;
    private readonly Action<IReadOnlyList<FirstVisitTip>> _show;
    private IReadOnlyList<FirstVisitTip> _shown = [];
    private TimeSpan _held;

    /// <param name="route">The tab in front now, or null.</param>
    /// <param name="ready">Nothing covers it and a controller is connected: lines may show.</param>
    /// <param name="show">Draws these lines; none takes them away.</param>
    public FirstVisitTips(ViewMemory memory, Func<string?> route, Func<bool> ready, Action<IReadOnlyList<FirstVisitTip>> show)
    {
        (_memory, _route, _ready, _show) = (memory, route, ready, show);
    }

    private IReadOnlyList<FirstVisitTip> Left() => _route() is { } r ? [.. All.Where(t => t.Route == r && _memory.Get(t.Id) is null)] : [];

    /// <summary>The tab in front has lines nobody has seen: keep stepping.</summary>
    public bool Waiting => Left().Count > 0;

    /// <summary>Looks at the tab in front and shows, keeps or takes away its lines.</summary>
    public void Tick()
    {
        var now = _ready() ? Left() : [];
        if (now.Count > 0 && now.SequenceEqual(_shown))
        {
            _held += Step;
            if (_held < T.Motion.TipHold) return;
            foreach (var t in now) _memory.Set(t.Id, "seen");
            now = [];
        }
        Show(now);
    }

    /// <summary>A press: a line shown that names it has done its job.</summary>
    public void Pressed(NavAction action)
    {
        var used = _shown.Where(t => t.Uses.Contains(action)).ToList();
        if (used.Count == 0) return;
        foreach (var t in used) _memory.Set(t.Id, "seen");
        Show([.. _shown.Except(used)], keepTime: true);
    }

    private void Show(IReadOnlyList<FirstVisitTip> tips, bool keepTime = false)
    {
        if (tips.SequenceEqual(_shown)) return;
        if (!keepTime) _held = default;
        _shown = tips;
        _show(tips);
    }

    /// <summary>The lines as the toast surface holds them: the buttons, then what they do.</summary>
    public static Control View(IReadOnlyList<FirstVisitTip> tips)
    {
        var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), ColumnSpacing = T.Space.M, RowSpacing = T.Space.S };
        for (int i = 0; i < tips.Count; i++)
        {
            rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.Xs, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var b in tips[i].Buttons) buttons.Children.Add(new CouchButtonGlyph { Button = b });
            var text = new TextBlock { Text = tips[i].Text, VerticalAlignment = VerticalAlignment.Center, Classes = { "body" } };
            Grid.SetRow(buttons, i);
            Grid.SetRow(text, i);
            Grid.SetColumn(text, 1);
            rows.Children.Add(buttons);
            rows.Children.Add(text);
        }
        return rows;
    }

    /// <summary>Runs the rule on the shell: a timer that only goes while the tab in front has lines left.</summary>
    public static FirstVisitTips Attach(ShellHost host, ViewMemory memory, Func<bool> quiet)
    {
        var tips = new FirstVisitTips(memory, () => host.RouteOf(host.Frame.CurrentPage), () =>
            host.Window.IsVisible && host.Window.IsActive && CouchHintBar.HintsShown && !host.Frame.HasOverlay && host.Frame.ToastText is null && quiet(),
            host.Frame.ShowTips);
        var timer = new DispatcherTimer { Interval = Step };
        timer.Tick += (_, _) => { tips.Tick(); if (!tips.Waiting) timer.Stop(); };
        void Look() { if (tips.Waiting) timer.Start(); else tips.Tick(); }
        host.Frame.Changed += Look;
        host.ActionDispatched += (a, _) => tips.Pressed(a);
        Look();
        return tips;
    }
}
