using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Input;

/// <summary>Modifier keys of a hotkey, with the values Windows' RegisterHotKey uses (MOD_*).</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Ctrl = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>
/// A keyboard shortcut such as Win+Alt+C (the Hotkey setting). Parse checks the text the
/// settings hold; Key is the Windows virtual-key code. Written back in one order
/// (Win, Ctrl, Alt, Shift, then the key) so the same shortcut always reads the same.
/// </summary>
public sealed record Hotkey(HotkeyModifiers Modifiers, int Key, string KeyName)
{
    private static readonly Dictionary<string, HotkeyModifiers> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Win"] = HotkeyModifiers.Win, ["Windows"] = HotkeyModifiers.Win,
        ["Ctrl"] = HotkeyModifiers.Ctrl, ["Control"] = HotkeyModifiers.Ctrl,
        ["Alt"] = HotkeyModifiers.Alt,
        ["Shift"] = HotkeyModifiers.Shift,
    };

    private static readonly Dictionary<string, (int Vk, string Name)> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = (0x20, "Space"),
        ["PageUp"] = (0x21, "PageUp"), ["PgUp"] = (0x21, "PageUp"),
        ["PageDown"] = (0x22, "PageDown"), ["PgDn"] = (0x22, "PageDown"),
        ["End"] = (0x23, "End"),
        ["Home"] = (0x24, "Home"),
        ["Left"] = (0x25, "Left"),
        ["Up"] = (0x26, "Up"),
        ["Right"] = (0x27, "Right"),
        ["Down"] = (0x28, "Down"),
        ["Insert"] = (0x2D, "Insert"), ["Ins"] = (0x2D, "Insert"),
        ["Delete"] = (0x2E, "Delete"), ["Del"] = (0x2E, "Delete"),
        ["Pause"] = (0x13, "Pause"),
    };

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        parts.Add(KeyName);
        return string.Join('+', parts);
    }

    /// <summary>
    /// Reads a shortcut like "Win+Alt+C". Empty text means off: Ok with no Hotkey. Otherwise it
    /// needs one key (A-Z, 0-9, F1-F24, Space, Home, End, Insert, Delete, PageUp, PageDown,
    /// Pause or an arrow) and at least one of Win, Ctrl or Alt, so typing is never taken over.
    /// </summary>
    public static (bool Ok, Hotkey? Hotkey, string Problem) Parse(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return (true, null, "");
        var parts = t.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.Length == 0)) return (false, null, $"'{t}' has an empty part; write it like Win+Alt+C.");

        var mods = HotkeyModifiers.None;
        (int Vk, string Name)? key = null;
        foreach (var p in parts)
        {
            if (ModifierNames.TryGetValue(p, out var m))
            {
                if (mods.HasFlag(m)) return (false, null, $"'{t}' names {m} twice.");
                mods |= m;
                continue;
            }
            if (FindKey(p) is not { } k) return (false, null, $"'{p}' is not a key {Couch.Core.Brand.AppName} knows. Use a letter, a digit, F1-F24, Space, Home, End, Insert, Delete, PageUp, PageDown, Pause or an arrow.");
            if (key is not null) return (false, null, $"'{t}' has more than one key; use one key with Win, Ctrl or Alt.");
            key = k;
        }
        if (key is null) return (false, null, $"'{t}' has no key; add one, like Win+Alt+C.");
        if ((mods & (HotkeyModifiers.Win | HotkeyModifiers.Ctrl | HotkeyModifiers.Alt)) == 0)
            return (false, null, $"'{t}' needs Win, Ctrl or Alt, or it would take over normal typing.");
        // With Ctrl held, the Pause key is another key to Windows: Break (VK_CANCEL).
        int vk = key.Value.Vk == 0x13 && mods.HasFlag(HotkeyModifiers.Ctrl) ? 0x03 : key.Value.Vk;
        return (true, new Hotkey(mods, vk, key.Value.Name), "");
    }

    private static (int Vk, string Name)? FindKey(string p)
    {
        if (p.Length == 1)
        {
            char c = char.ToUpperInvariant(p[0]);
            if (c is >= 'A' and <= 'Z' || c is >= '0' and <= '9') return (c, c.ToString());
            return null;
        }
        if (NamedKeys.TryGetValue(p, out var named)) return named;
        if (p[0] is 'F' or 'f' && int.TryParse(p[1..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 24)
            return (0x70 + n - 1, "F" + n);
        return null;
    }
}

/// <summary>Registers a system-wide hotkey (RegisterHotKey on a window of the tray). Faked in tests.</summary>
public interface IHotkeyRegistrar
{
    /// <summary>True when registered; otherwise false and the Windows error code (1409 = taken by another program).</summary>
    bool Register(int id, Hotkey hotkey, out int error);

    void Unregister(int id);
}

/// <summary>
/// The one TV/desk shortcut: registers the Hotkey setting, registers it again when the setting
/// changes (live settings), and logs every step, including a shortcut another program already
/// holds. Pressing it is reported by the platform side through Pressed().
/// </summary>
public sealed class GlobalHotkey(IHotkeyRegistrar registrar, ILogger log)
{
    public const int Id = 0xC0C;
    public const int ErrorAlreadyRegistered = 1409;

    /// <summary>The shortcut registered now, or null.</summary>
    public Hotkey? Current { get; private set; }

    /// <summary>Raised when the registered shortcut is pressed.</summary>
    public event Action? Toggle;

    /// <summary>Registers <paramref name="setting"/> (the Hotkey setting) instead of the current one. Returns true if it is registered (or off on purpose).</summary>
    public bool Apply(string setting)
    {
        var (ok, hotkey, problem) = Hotkey.Parse(setting);
        if (!ok)
        {
            Release($"hotkey: the Hotkey setting '{setting}' cannot be used ({problem})");
            return false;
        }
        if (hotkey is not null && hotkey == Current)
        {
            log.Line($"hotkey: {hotkey} already registered; nothing to change");
            return true;
        }
        Release(null);
        if (hotkey is null)
        {
            log.Line("hotkey: off (Hotkey setting is empty)");
            return true;
        }
        if (registrar.Register(Id, hotkey, out int error))
        {
            Current = hotkey;
            log.Line($"hotkey: before none; registered {hotkey}; now {hotkey} switches between the TV and the desk");
            return true;
        }
        log.Warn(error == ErrorAlreadyRegistered
            ? $"hotkey: {hotkey} is already taken by another program or by Windows; no shortcut. Choose another in Settings (Hotkey)"
            : $"hotkey: could not register {hotkey} (Windows error {error}); no shortcut");
        return false;
    }

    /// <summary>The platform side saw WM_HOTKEY for our id.</summary>
    public void Pressed(int id)
    {
        if (id != Id || Current is null) return;
        log.Line($"hotkey: {Current} pressed");
        Toggle?.Invoke();
    }

    /// <summary>Unregisters the shortcut (on quit).</summary>
    public void Release() => Release(null);

    private void Release(string? why)
    {
        if (why is not null) log.Warn(why);
        if (Current is null) return;
        var was = Current;
        registrar.Unregister(Id);
        Current = null;
        log.Line($"hotkey: before {was}; unregistered; now none");
    }
}
