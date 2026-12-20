using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Input;

namespace Couch.Agent;

/// <summary>
/// The tray's hidden message window: RegisterHotKey binds the shortcut to it and Windows posts
/// WM_HOTKEY here. Created and used on the tray's thread only (a hotkey belongs to the thread
/// that registered it). The rules (what to register, logging) are in Core's GlobalHotkey.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class HotkeyWindow : NativeWindow, IHotkeyRegistrar, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private static readonly nint MessageOnly = -3; // HWND_MESSAGE

    private readonly Action<int> _pressed;

    public HotkeyWindow(Action<int> pressed)
    {
        _pressed = pressed;
        CreateHandle(new CreateParams { Caption = "Maru hotkey", Parent = MessageOnly });
    }

    public bool Register(int id, Hotkey hotkey, out int error)
    {
        // MOD_NOREPEAT: holding the keys down switches once, not again and again.
        bool ok = RegisterHotKey(Handle, id, (uint)hotkey.Modifiers | ModNoRepeat, (uint)hotkey.Key);
        error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok;
    }

    public void Unregister(int id) => UnregisterHotKey(Handle, id);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey) _pressed((int)m.WParam);
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
