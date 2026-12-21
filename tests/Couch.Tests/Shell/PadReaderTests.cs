using Couch.Core.Input;
using Couch.Shell.Input;

namespace Couch.Tests.Shell;

/// <summary>The controller read on its own thread (setting FastControllerReading).</summary>
public class PadReaderTests
{
    private sealed class Pad : IGamepad
    {
        public GamepadState State = new(true, GamepadButtons.None, 0, 0);
        public GamepadState Read() => State;
    }

    private readonly Pad _pad = new();
    private int _wakes;
    private PadReader Reader(bool inFront = true) => new(_pad, () => _wakes++, ex => throw ex) { InFront = inFront };

    [Fact]
    public void A_press_wakes_the_interface_at_the_reading_that_sees_it()
    {
        var reader = Reader();
        reader.ReadOnce(0); // the first reading: the pad is there
        _wakes = 0;
        for (int i = 1; i < 10; i++) reader.ReadOnce(i * 4);
        Assert.Equal(0, _wakes); // at rest: never woken
        _pad.State = _pad.State with { Buttons = GamepadButtons.A };
        reader.ReadOnce(40);
        Assert.Equal(1, _wakes);
    }

    [Fact]
    public void A_tap_made_while_the_interface_is_busy_is_not_lost()
    {
        var reader = Reader();
        reader.ReadOnce(0);
        var nav = new GamepadNavigator();
        foreach (var s in reader.Take()) nav.Update(s, TimeSpan.Zero);

        // Down, up, down, up, with nobody taking them in between.
        for (int i = 0; i < 2; i++)
        {
            _pad.State = _pad.State with { Buttons = GamepadButtons.DPadRight };
            reader.ReadOnce(10 + i * 100);
            _pad.State = _pad.State with { Buttons = GamepadButtons.None };
            reader.ReadOnce(60 + i * 100);
        }
        var actions = reader.Take().SelectMany(s => nav.Update(s, TimeSpan.FromMilliseconds(300))).ToList();
        Assert.Equal([NavAction.Right, NavAction.Right], actions);
    }

    [Fact]
    public void Take_ends_with_the_newest_reading()
    {
        var reader = Reader();
        reader.ReadOnce(0);
        reader.Take();
        _pad.State = _pad.State with { LeftX = 9000 }; // leaning, not yet a direction: no change kept
        reader.ReadOnce(4);
        Assert.Equal([_pad.State], reader.Take());
        Assert.Equal([_pad.State], reader.Take()); // nothing new: where the pad is now
    }

    [Fact]
    public void A_held_stick_keeps_the_interface_going_and_then_lets_it_rest()
    {
        var reader = Reader();
        _pad.State = _pad.State with { LeftX = 32000 };
        long now = 0;
        for (; now < 400; now += 4) reader.ReadOnce(now);
        Assert.InRange(_wakes, 45, 55); // every other reading
        _pad.State = _pad.State with { LeftX = 0 };
        for (; now < 1200; now += 4) reader.ReadOnce(now);
        _wakes = 0;
        for (; now < 1600; now += 4) reader.ReadOnce(now);
        Assert.Equal(0, _wakes);
    }

    [Fact]
    public void Away_from_the_front_nothing_is_kept()
    {
        var reader = Reader();
        _pad.State = _pad.State with { Buttons = GamepadButtons.A };
        reader.ReadOnce(0);
        reader.InFront = false;
        Assert.Empty(reader.Take());
        _wakes = 0;
        reader.ReadOnce(4);
        Assert.Equal(0, _wakes);
        Assert.Empty(reader.Take());
    }

    [Fact]
    public void A_long_stall_keeps_the_newest_changes()
    {
        var reader = Reader();
        for (int i = 0; i < 200; i++)
        {
            _pad.State = _pad.State with { Buttons = i % 2 == 0 ? GamepadButtons.A : GamepadButtons.None };
            reader.ReadOnce(i * 4);
        }
        var kept = reader.Take();
        Assert.Equal(PadReader.MostKept, kept.Count);
        Assert.Equal(_pad.State, kept[^1]);
    }
}
