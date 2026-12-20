using Couch.Core.Input;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Shell.Input;

/// <summary>
/// Find my controller (Core PadFind): Settings › Connected controllers has "Find" beside each pad
/// that can rumble; pressed, that pad alone gives three short buzzes. Asked for on purpose, so it
/// does not wait for the ControllerRumble setting. Logged before and after, as every hardware action.
/// </summary>
public static class PadFinder
{
    /// <summary>The pads' rumble (the host's XInput pads, Design.ControllerFeel.Pads); null in tests and screenshots unless given.</summary>
    public static IGamepadRumble? Pads { get; set; }

    /// <summary>Buzzes the pad; true when it was asked to. <paramref name="name"/> is how the screen names it ("Controller 2").</summary>
    public static bool Find(PadInfo pad, string name, ILogger log)
    {
        var pads = Pads ?? Design.ControllerFeel.Pads;
        if (!PadFind.CanFind(pad) || pads is null)
        {
            log.Line($"controller: find {name} ({pad.Id}): this pad cannot rumble here; nothing done");
            return false;
        }
        log.Line($"controller: find {name} ({pad.Describe()}): three buzzes on slot {pad.XInputSlot}, the other pads still");
        bool ok = pads.Buzz(pad.XInputSlot!.Value, PadFind.Pattern);
        log.Line(ok ? $"controller: find {name}: buzzing ({PadFind.Length(PadFind.Pattern).TotalMilliseconds:0} ms)" : $"controller: find {name}: the pad did not answer (gone from slot {pad.XInputSlot})");
        return ok;
    }
}
