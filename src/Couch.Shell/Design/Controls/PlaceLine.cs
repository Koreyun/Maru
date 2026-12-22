using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>One place in a <see cref="PlaceLine"/>: its name, and how many it holds (null says nothing).</summary>
public sealed record Place(string Name, int? Count = null);

/// <summary>
/// The places inside a tab, by name in one line under the tabs (Watch: Up next, Films 785, Shows 483).
/// Moving onto one goes there, as along a show's seasons; the one you are in is tinted wood, and stays
/// so when focus leaves the line.
/// </summary>
public sealed class PlaceLine : StackPanel
{
    private List<string> _names = [];

    public PlaceLine()
    {
        Orientation = Orientation.Horizontal;
        Spacing = T.Floor.PlaceGap;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
    }

    /// <summary>The names, in order (tests).</summary>
    public IReadOnlyList<string> Names => _names;

    /// <summary>The place you are in.</summary>
    public CouchChip? Current => Children.OfType<CouchChip>().FirstOrDefault(c => c.IsSelected);

    /// <summary>Focus came to a place.</summary>
    public event Action<string>? Entered;

    /// <summary>A on a place.</summary>
    public event Action<string>? Pressed;

    /// <summary>These places, <paramref name="current"/> the one you are in. The pills stay the same ones while the names do, so focus on one stays too.</summary>
    public void Set(IReadOnlyList<Place> places, string current)
    {
        if (!_names.SequenceEqual(places.Select(p => p.Name)))
        {
            _names = [.. places.Select(p => p.Name)];
            Children.Clear();
            foreach (string name in _names)
            {
                var chip = new CouchChip { Classes = { "view", "place" }, Tag = ("place", name), Content = Words(name) };
                chip.GotFocus += (_, _) => Entered?.Invoke(name);
                chip.Click += (_, _) => Pressed?.Invoke(name);
                Children.Add(chip);
            }
        }
        for (int i = 0; i < places.Count; i++)
        {
            var chip = (CouchChip)Children[i];
            string count = places[i].Count?.ToString("N0", CultureInfo.InvariantCulture) ?? "";
            var said = (TextBlock)((StackPanel)chip.Content!).Children[1];
            said.Text = count;
            said.IsVisible = count.Length > 0;
            AutomationProperties.SetName(chip, count.Length > 0 ? $"{places[i].Name}, {count}" : places[i].Name);
        }
        Choose(current);
    }

    /// <summary>You are in this place now.</summary>
    public void Choose(string current)
    {
        foreach (var chip in Children.OfType<CouchChip>()) chip.IsSelected = chip.Tag is (string, string name) && name == current;
    }

    private static StackPanel Words(string name)
    {
        var count = new TextBlock { TextWrapping = TextWrapping.NoWrap, Classes = { "count", "numeric" } };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.S, Children = { new TextBlock { Text = name, TextWrapping = TextWrapping.NoWrap }, count } };
    }
}
