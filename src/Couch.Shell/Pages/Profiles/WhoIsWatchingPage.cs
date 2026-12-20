using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Profiles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// "Who's watching?": when couch mode starts and there is more
/// than one profile, and from Power's "Switch profile". The profiles' pictures, centred (more than fit go on to a next row),
/// the one in use focused. A chooses; leaving a Kids profile asks for the PIN first (PinPage),
/// and the others say "PIN" under their names then. B keeps the profile in use.
/// </summary>
public sealed class WhoIsWatchingPage : UserControl, IButtonHints
{
    public const string Title = "Who's watching?";

    private readonly ProfilesShell _profiles;
    private readonly Action<UserProfile> _chosen;
    private readonly Action<UserProfile> _askPin;

    /// <param name="chosen">A profile was chosen (and the PIN given when it was needed): the caller makes it the one in use and leaves.</param>
    /// <param name="askPin">Leaving a Kids profile for this one: the caller opens the PIN pad.</param>
    public WhoIsWatchingPage(ProfilesShell profiles, Action<UserProfile> chosen, Action<UserProfile> askPin, bool capture = false)
    {
        _profiles = profiles;
        _chosen = chosen;
        _askPin = askPin;
        var heading = Ui.Text(Title, "title");
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        var row = new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = T.Profiles.AvatarGap, LineSpacing = T.Space.Xl,
            ItemsAlignment = WrapPanelItemsAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = T.ReferenceWidth - 2 * T.SafeArea.Horizontal,
        };
        CouchAvatar? focus = null;
        foreach (var p in profiles.All)
        {
            string? note = profiles.NeedsPin(p) ? "PIN" : p.Kids ? "Kids" : null;
            var avatar = new CouchAvatar(p.Name, p.Picture, note) { Tag = p.Id };
            avatar.Click += (_, _) => Choose(p);
            row.Children.Add(avatar);
            Avatars.Add(avatar);
            if (string.Equals(p.Id, profiles.Current.Id, StringComparison.OrdinalIgnoreCase)) focus = avatar;
        }
        var column = new StackPanel
        {
            Spacing = T.Space.Xxxl,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { heading, row },
        };
        Content = ScreenCanvas.Wrap(new Panel { Children = { column } });
        if (!capture && (focus ?? Avatars.FirstOrDefault()) is { } f)
            AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => f.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    /// <summary>The profiles' pictures, in order (tests and screenshots).</summary>
    public List<CouchAvatar> Avatars { get; } = [];

    private void Choose(UserProfile p)
    {
        if (_profiles.NeedsPin(p)) _askPin(p);
        else _chosen(p);
    }

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) =>
    [
        new(HintButton.A, focused is CouchAvatar { Tag: string id } && _profiles.All.FirstOrDefault(x => x.Id == id) is { } p && _profiles.NeedsPin(p) ? "Enter the PIN" : "Choose"),
        new(HintButton.B, "Keep " + _profiles.Current.Name),
    ];
}
