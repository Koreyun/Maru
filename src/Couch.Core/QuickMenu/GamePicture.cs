namespace Couch.Core.QuickMenu;

/// <summary>
/// What a game was showing as the quick menu opened, 4 bytes a pixel (blue, green, red, unused), rows top
/// down. Kept in memory while the menu is open, never written anywhere.
/// </summary>
public sealed record GamePicture(int Width, int Height, byte[] Pixels)
{
    /// <summary>How it was taken, for the log.</summary>
    public string How { get; init; } = "";

    /// <summary>
    /// Nothing but black: Windows would not give the picture (a game drawing straight to the screen).
    /// Looks at about 4,000 pixels spread over it; one that is clearly not black is enough.
    /// </summary>
    public bool Blank
    {
        get
        {
            int count = Width * Height, step = Math.Max(1, count / 4001);
            for (int i = 0; i < count; i += step)
                if (Pixels[i * 4] > 12 || Pixels[i * 4 + 1] > 12 || Pixels[i * 4 + 2] > 12) return false;
            return true;
        }
    }
}

/// <summary>The game's window under the quick menu. Implemented with DXGI (HDR) and GDI; tests fake it.</summary>
public interface IGameWindow
{
    /// <summary>What the screen shows where this window is, when it covers the whole main screen; null otherwise.</summary>
    GamePicture? Take(nint window);

    bool Minimised(nint window);
}
