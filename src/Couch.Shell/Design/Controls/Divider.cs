using Avalonia;
using Avalonia.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A hairline between groups of rows, in the glass edge's colour (Size.Hairline): what ends
/// something sits under one in the quick menu, and the pages sit under one in Settings.
/// Never focusable, never a target.
/// </summary>
public sealed class CouchDivider : Border
{
    public CouchDivider(double inset)
    {
        Height = T.Size.Hairline;
        Margin = new Thickness(inset, 0);
        IsHitTestVisible = false;
        this.Bind(BackgroundProperty, this.GetResourceObservable("GlassEdge"));
    }
}
