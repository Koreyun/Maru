using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Home's three buttons over the floor, for a game, a film or an app alike: the main one (paper:
/// Play, Install, Open), Details (a game's own page has Achievements there), and a round "+" with the item's options (the same as X). One set,
/// pointed at whatever the page shows. They stay on one line and remember the one that last had
/// focus, as every row does, so Up from the covers comes back to Play.
/// </summary>
public sealed class HeroButtons
{
    public const string Play = "Play", Install = SteamTiles.InstallAction, Open = "Open";

    private readonly object _playContent = Ui.IconAndText("IconPlay", Play);
    private readonly CouchButtonGlyph _a = new() { Button = HintButton.A, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _words = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    private string? _shown;
    private Action? _main, _details;

    public HeroButtons()
    {
        _words.Content = _playContent;
        Main = Ui.Button(new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.M, Children = { _words, _a } }, () => _main?.Invoke());
        Details = Ui.Button("Details", () => _details?.Invoke());
        HintText.SetActivate(Details, "Details");
        More = Plus(() => MorePressed?.Invoke());
        Row = RowOf(Main, Details, More);
        View = PageParts.Toolbar(Row);
    }

    /// <summary>The round "+": the item's options, the same as X.</summary>
    public static CouchButton Plus(Action press)
    {
        var more = Ui.Button(new PathIcon { Data = Ui.Icon("IconPlus"), Width = T.Size.IconSize * 0.75, Height = T.Size.IconSize * 0.75 }, press);
        more.Classes.Add("round");
        more.Tag = "Options";
        Avalonia.Automation.AutomationProperties.SetName(more, "Options");
        HintText.SetActivate(more, "Options");
        return more;
    }

    /// <summary>These buttons on the page's one line of them (a film's own page has its own set).</summary>
    public static StackPanel RowOf(params CouchButton[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.M, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.AddRange(buttons);
        row.Classes.Add("hero-buttons");
        return row;
    }

    public CouchButton Main { get; }
    public CouchButton Details { get; }
    public CouchButton More { get; }

    /// <summary>The buttons side by side (tests).</summary>
    public StackPanel Row { get; }

    /// <summary>What goes on the shelf.</summary>
    public Control View { get; }

    /// <summary>"+" was pressed: the page opens the shown item's options.</summary>
    public event Action? MorePressed;

    /// <summary>Points the buttons at another item; a null action leaves its button out.</summary>
    /// <param name="icon">The main button's icon, for words of the page's own ("Resume from 1:39").</param>
    public void Set(string main, string hint, Action? press, Action? details, bool more = true, bool enabled = true, string second = "Details", string? icon = null)
    {
        _main = press;
        _details = details;
        if (_shown != main + icon)
        {
            _shown = main + icon;
            _words.Content = main switch
            {
                _ when icon is not null => Ui.IconAndText(icon, main),
                Play => _playContent,
                Install => Ui.IconAndText("IconDownload", Install),
                _ => main,
            };
            Avalonia.Automation.AutomationProperties.SetName(Main, main);
        }
        HintText.SetActivate(Main, hint);
        Main.IsEnabled = enabled;
        Main.IsVisible = press is not null;
        Details.IsVisible = details is not null;
        Details.Content = second;
        HintText.SetActivate(Details, second);
        More.IsVisible = more;
        MarkA();
    }

    private Control? _focused;

    /// <summary>Whether A on this cover does what the main button does, where the hints' words cannot tell (every episode says Play).</summary>
    public Func<Control, bool>? SameAs { get; init; }

    /// <summary>
    /// While a cover has focus and A on it does what the main button does, the button carries the A:
    /// white is only ever what has focus, and this says which of the buttons A is. Not without a pad.
    /// </summary>
    public void Follow(Control page) => page.AddHandler(Avalonia.Input.InputElement.GotFocusEvent, (_, e) =>
    {
        _focused = e.Source as Control;
        MarkA();
    }, Avalonia.Interactivity.RoutingStrategies.Bubble);

    /// <summary>The A on the main button is showing (tests).</summary>
    public bool MarksA => _a.IsVisible;

    private void MarkA() => _a.IsVisible = CouchHintBar.HintsShown && Main.IsVisible && Main.IsEnabled && _focused is CouchTile tile
        && HintText.GetActivate(tile) is { Length: > 0 } does && does == HintText.GetActivate(Main) && SameAs?.Invoke(tile) != false;
}
