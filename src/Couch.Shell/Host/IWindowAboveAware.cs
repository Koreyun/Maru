namespace Couch.Shell.Host;

/// <summary>
/// A page that must know when a window of the shell's own opens over it (the quick menu, View):
/// the player, whose full-screen video Windows may show straight on the screen, so that another
/// window over it is never seen. The page makes room before the window shows
/// and takes it back after it hides.
/// </summary>
public interface IWindowAboveAware
{
    void WindowAbove(bool open, string why);
}

public static class WindowAbove
{
    /// <summary>Tells the page on top (when it cares) that a window of the shell's opens or closes over it; true when it was told.</summary>
    public static bool Tell(Avalonia.Controls.Control? page, bool open, string why)
    {
        if (page is not IWindowAboveAware aware) return false;
        aware.WindowAbove(open, why);
        return true;
    }
}
