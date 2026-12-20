using Avalonia.Controls;
using Avalonia.Styling;

namespace Couch.Shell.Host;

/// <summary>
/// The host's part of the focus look: none. The shell uses a "lifted" focus (the focused
/// control grows a little and casts a shadow, as on tvOS), which the design system draws by
/// styling :focus-visible. What the host does is switch off Avalonia's default focus rings
/// (FocusAdorner) so they never show on top of that.
/// </summary>
public static class FocusVisual
{
    public static Style NoFocusRings() => new(x => x.Is<Control>())
    {
        Setters = { new Setter(Control.FocusAdornerProperty, null) },
    };
}
