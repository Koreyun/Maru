using Couch.Core.Input;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Input;

public class HotkeyTests
{
    [Theory]
    [InlineData("Win+Alt+C", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x43, "Win+Alt+C")]
    [InlineData("alt + win + c", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x43, "Win+Alt+C")]
    [InlineData("Ctrl+Shift+F12", HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, 0x7B, "Ctrl+Shift+F12")]
    [InlineData("Control+Alt+Home", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 0x24, "Ctrl+Alt+Home")]
    [InlineData("Win+Windows+1", HotkeyModifiers.None, 0, "")] // Win twice
    [InlineData("Ctrl+Alt+PgDn", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 0x22, "Ctrl+Alt+PageDown")]
    [InlineData("Win+F1", HotkeyModifiers.Win, 0x70, "Win+F1")]
    [InlineData("Alt+7", HotkeyModifiers.Alt, 0x37, "Alt+7")]
    public void Shortcuts_are_read_and_written_one_way(string text, HotkeyModifiers mods, int vk, string canonical)
    {
        var (ok, hotkey, problem) = Hotkey.Parse(text);
        if (canonical.Length == 0)
        {
            Assert.False(ok);
            Assert.Contains("twice", problem);
            return;
        }
        Assert.True(ok, problem);
        Assert.Equal(mods, hotkey!.Modifiers);
        Assert.Equal(vk, hotkey.Key);
        Assert.Equal(canonical, hotkey.ToString());
    }

    [Theory]
    [InlineData("C", "needs Win, Ctrl or Alt")]
    [InlineData("Shift+C", "needs Win, Ctrl or Alt")]
    [InlineData("Win+Alt", "has no key")]
    [InlineData("Win+Alt+C+D", "more than one key")]
    [InlineData("Win++C", "empty part")]
    [InlineData("Win+Alt+Ä", "not a key Maru knows")]
    [InlineData("Win+F25", "not a key Maru knows")]
    [InlineData("Hyper+C", "not a key Maru knows")]
    public void Unusable_shortcuts_say_why(string text, string why)
    {
        var (ok, hotkey, problem) = Hotkey.Parse(text);
        Assert.False(ok);
        Assert.Null(hotkey);
        Assert.Contains(why, problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_means_off(string? text)
    {
        var (ok, hotkey, _) = Hotkey.Parse(text);
        Assert.True(ok);
        Assert.Null(hotkey);
    }

    [Fact]
    public void The_default_shortcut_is_win_alt_c_and_valid()
    {
        Assert.Equal("Win+Alt+C", TestPc.Settings.Hotkey);
        Assert.True(Hotkey.Parse(TestPc.Settings.Hotkey).Ok);
        Assert.False(SettingsCatalog.Get(nameof(CouchSettings.Hotkey)).Info.RequiresRestart); // registered again live
    }

    // ---- registering ----

    private sealed class FakeRegistrar : IHotkeyRegistrar
    {
        public Dictionary<int, Hotkey> Held { get; } = [];
        public HashSet<string> Taken { get; } = [];
        public List<string> Calls { get; } = [];

        public bool Register(int id, Hotkey hotkey, out int error)
        {
            Calls.Add("register " + hotkey);
            if (Taken.Contains(hotkey.ToString())) { error = GlobalHotkey.ErrorAlreadyRegistered; return false; }
            Held[id] = hotkey;
            error = 0;
            return true;
        }

        public void Unregister(int id)
        {
            Calls.Add("unregister");
            Held.Remove(id);
        }
    }

    private readonly FakeWorld _w = new();
    private readonly FakeRegistrar _r = new();

    [Fact]
    public void Registering_logs_before_and_after_and_pressing_toggles()
    {
        var g = new GlobalHotkey(_r, _w.Log);
        int toggles = 0;
        g.Toggle += () => toggles++;
        Assert.True(g.Apply("Win+Alt+C"));
        Assert.Equal("Win+Alt+C", g.Current!.ToString());
        Assert.Contains("hotkey: before none; registered Win+Alt+C; now Win+Alt+C switches between the TV and the desk", _w.LogLines());

        g.Pressed(GlobalHotkey.Id);
        g.Pressed(GlobalHotkey.Id + 1); // someone else's
        Assert.Equal(1, toggles);
        Assert.Contains("hotkey: Win+Alt+C pressed", _w.LogLines());
    }

    [Fact]
    public void A_shortcut_another_program_holds_is_logged_and_left_off()
    {
        _r.Taken.Add("Win+Alt+C");
        var g = new GlobalHotkey(_r, _w.Log);
        Assert.False(g.Apply("Win+Alt+C"));
        Assert.Null(g.Current);
        Assert.Contains(_w.LogLines(), l => l.Contains("Win+Alt+C is already taken by another program or by Windows"));
    }

    [Fact]
    public void A_changed_setting_registers_the_new_shortcut_and_frees_the_old()
    {
        var g = new GlobalHotkey(_r, _w.Log);
        g.Apply("Win+Alt+C");
        g.Apply("Win+Alt+C"); // the same again: nothing to do
        g.Apply("Ctrl+Alt+F9");
        Assert.Equal(["register Win+Alt+C", "unregister", "register Ctrl+Alt+F9"], _r.Calls);
        Assert.Equal("Ctrl+Alt+F9", _r.Held[GlobalHotkey.Id].ToString());

        g.Apply("");
        Assert.Empty(_r.Held);
        Assert.Contains("hotkey: off (Hotkey setting is empty)", _w.LogLines());

        g.Apply("Win+Alt+C");
        g.Apply("nonsense+");
        Assert.Empty(_r.Held); // an unusable setting frees the old one rather than keep a stale key
        Assert.Contains(_w.LogLines(), l => l.StartsWith("hotkey: the Hotkey setting 'nonsense+' cannot be used"));
    }

    [Fact]
    public void Release_on_quit()
    {
        var g = new GlobalHotkey(_r, _w.Log);
        g.Apply("Win+Alt+C");
        g.Release();
        Assert.Empty(_r.Held);
        Assert.Contains("hotkey: before Win+Alt+C; unregistered; now none", _w.LogLines());
    }
}
