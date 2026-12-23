using Couch.Core.Input;
using Couch.Core.Session;
using Windows.Win32;

namespace Couch.Platform.Windows.Input;

/// <summary>The answer to "Can you see this?": A (Cross) on any controller, or Enter, whichever program is in front. Only reads.</summary>
public sealed class WindowsPictureAnswer(Func<IGamepad> pads) : IPictureAnswer
{
    private const int Enter = 0x0D;
    private readonly Lazy<IGamepad> _pads = new(pads);

    public bool Pressed() => _pads.Value.Read().Has(GamepadButtons.A) || PInvoke.GetAsyncKeyState(Enter) < 0;
}
