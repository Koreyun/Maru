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
    private Action? _main, _details;

    public HeroButtons()
    {
        Main = Ui.Button(_playContent, () => _main?.Invoke());
        Main.Classes.Add("hero");
        Details = Ui.Button("Details", () => _details?.Invoke());
        HintText.SetActivate(Details, "Details");
        More = Ui.Button(new PathIcon { Data = Ui.Icon("IconPlus"), Width = T.Size.IconSize * 0.75, Height = T.Size.IconSize * 0.75 }, () => MorePressed?.Invoke());
        More.Classes.Add("round");
        Avalonia.Automation.AutomationProperties.SetName(More, "Options");
        HintText.SetActivate(More, "Options");
        Row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.M, HorizontalAlignment = HorizontalAlignment.Left, Children = { Main, Details, More } };
        Row.Classes.Add("hero-buttons");
        View = PageParts.Toolbar(Row);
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
    public void Set(string main, string hint, Action? press, Action? details, bool more = true, bool enabled = true, string second = "Details")
    {
        _main = press;
        _details = details;
        Main.Content = main switch
        {
            Play => _playContent,
            Install => Ui.IconAndText("IconDownload", Install),
            _ => main,
        };
        HintText.SetActivate(Main, hint);
        Main.IsEnabled = enabled;
        Main.IsVisible = press is not null;
        Details.IsVisible = details is not null;
        Details.Content = second;
        HintText.SetActivate(Details, second);
        More.IsVisible = more;
    }
}
