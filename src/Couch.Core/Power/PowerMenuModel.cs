using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Power;

/// <summary>A row of the Power menu.</summary>
public enum PowerChoice
{
    SleepTimer,
    TvOff,
    Sleep,
    Restart,
    ShutDown,
}

/// <summary>The question asked before a power action: Cancel is always the focused, safe answer.</summary>
public sealed record PowerQuestion(string Title, string Body, string Confirm)
{
    public const string Cancel = "Cancel";
}

/// <summary>One choice of the sleep timer's list.</summary>
/// <param name="Minutes">30, 60, 90 or 120; 0 for the end of the film; -1 to turn the timer off.</param>
public sealed record SleepTimerChoice(string Title, int Minutes, bool Current)
{
    public const int EndOfFilm = 0;
    public const int Off = -1;
}

/// <summary>What the Power menu needs from the shell: the agent, the timer and what is playing.</summary>
public interface IPowerHost
{
    /// <summary>TV control is on (Turn off the TV is listed).</summary>
    bool TvControl { get; }

    /// <summary>Sends the action to the agent. False when no agent is running.</summary>
    Task<bool> Request(PowerAction action, string why);

    SleepTimer Timer { get; }

    /// <summary>The film or episode the player has open, or null.</summary>
    PlayingNow? Playing { get; }

    /// <summary>Shut down is left out.</summary>
    bool ShutDownHidden => false;

    DateTime UtcNow { get; }
}

/// <summary>
/// The Power menu's rules, shared by the main menu's sheet and the quick menu (one wording, one
/// order, one set of questions): Sleep timer, Turn off the TV, Sleep, Restart, Shut down. Every
/// action asks first, with Cancel focused. The agent does the work (PowerControl); without one,
/// the answer says so.
/// </summary>
public sealed class PowerMenuModel(IPowerHost host, ILogger log)
{
    public const string Title = "Power";

    public IReadOnlyList<PowerChoice> Choices
    {
        get
        {
            IReadOnlyList<PowerChoice> all = host.TvControl
                ? [PowerChoice.SleepTimer, PowerChoice.TvOff, PowerChoice.Sleep, PowerChoice.Restart, PowerChoice.ShutDown]
                : [PowerChoice.SleepTimer, PowerChoice.Sleep, PowerChoice.Restart, PowerChoice.ShutDown];
            return host.ShutDownHidden ? [.. all.Where(c => c != PowerChoice.ShutDown)] : all;
        }
    }

    public static string Words(PowerChoice c) => c switch
    {
        PowerChoice.SleepTimer => "Sleep timer",
        PowerChoice.TvOff => "Turn off the TV",
        PowerChoice.Sleep => "Sleep",
        PowerChoice.Restart => "Restart",
        _ => "Shut down",
    };

    /// <summary>The design system's icon resource for the row.</summary>
    public static string Icon(PowerChoice c) => c switch
    {
        PowerChoice.SleepTimer => "IconClock",
        PowerChoice.TvOff => "IconTv",
        PowerChoice.Sleep => "IconMoon",
        PowerChoice.Restart => "IconRestart",
        _ => "IconPower",
    };

    /// <summary>The value at the right of the row (the timer's state), or null.</summary>
    public string? Value(PowerChoice c) => c == PowerChoice.SleepTimer ? host.Timer.Describe(host.UtcNow) : null;

    public static PowerQuestion Question(PowerChoice c) => c switch
    {
        PowerChoice.TvOff => new("Turn off the TV?", "The TV goes to standby and the PC stays on. Press any button on the controller, or switch it on, to turn the TV on again.", "Turn off"),
        PowerChoice.Sleep => new("Put the PC to sleep?", "Your desk comes back first, so it is just as you left it when the PC wakes.", "Sleep"),
        PowerChoice.Restart => new("Restart the PC?", "Your desk comes back first. Anything a game has not saved is lost.", "Restart"),
        PowerChoice.ShutDown => new("Shut down the PC?", "Your desk comes back first. Anything a game has not saved is lost.", "Shut down"),
        _ => throw new ArgumentException("the sleep timer asks with its own list", nameof(c)),
    };

    public static PowerAction ActionOf(PowerChoice c) => c switch
    {
        PowerChoice.TvOff => PowerAction.TvOff,
        PowerChoice.Sleep => PowerAction.Sleep,
        PowerChoice.Restart => PowerAction.Restart,
        PowerChoice.ShutDown => PowerAction.ShutDown,
        _ => throw new ArgumentException("the sleep timer is not an action", nameof(c)),
    };

    /// <summary>The answer was yes: the agent is asked. Returns what to tell the person (a calm note).</summary>
    public async Task<string> Confirm(PowerChoice c, string where)
    {
        var action = ActionOf(c);
        log.Line($"power menu: {Words(c)} confirmed ({where})");
        bool sent = await host.Request(action, $"{Words(c)} chosen in {where}");
        if (!sent) return AgentMissing;
        return c switch
        {
            PowerChoice.TvOff => "Turning off the TV",
            PowerChoice.Sleep => "Going to sleep. Your desk comes back first.",
            PowerChoice.Restart => "Restarting. Your desk comes back first.",
            _ => "Shutting down. Your desk comes back first.",
        };
    }

    public static string AgentMissing => $"The {Brand.AppName} agent is not running, so the PC's power cannot be changed from here.";

    /// <summary>The sleep timer's list: the minutes, the film, and Turn off when one runs. The one in use is ticked.</summary>
    public IReadOnlyList<SleepTimerChoice> TimerChoices()
    {
        var t = host.Timer;
        var list = new List<SleepTimerChoice>();
        foreach (int m in SleepTimer.MinuteChoices)
            list.Add(new(MinutesTitle(m), m, t.Running && !t.AtEndOfPlaying && t.Minutes == m));
        list.Add(new(host.Playing is null ? "After the next film or episode" : "At the end of this film or episode", SleepTimerChoice.EndOfFilm, t.AtEndOfPlaying));
        if (t.Running) list.Add(new("Turn off the timer", SleepTimerChoice.Off, false));
        return list;
    }

    /// <summary>"In 30 minutes", "In 1 hour", "In 90 minutes", "In 2 hours".</summary>
    public static string MinutesTitle(int m) => m % 60 != 0 ? $"In {m} minutes" : m == 60 ? "In 1 hour" : $"In {m / 60} hours";

    /// <summary>A sleep timer choice: starts, restarts or turns off the timer. Returns the note to show.</summary>
    public string ChooseTimer(SleepTimerChoice choice)
    {
        var t = host.Timer;
        switch (choice.Minutes)
        {
            case SleepTimerChoice.Off:
                t.Cancel("turned off in the Power menu");
                return "Sleep timer off";
            case SleepTimerChoice.EndOfFilm:
                var playing = host.Playing;
                t.StartAtEnd(playing);
                return playing is null
                    ? "Everything turns off after the next film or episode"
                    : $"Everything turns off when {playing.Title} ends";
            default:
                t.StartMinutes(choice.Minutes, host.UtcNow);
                return $"Everything turns off in {choice.Title[3..]}";
        }
    }
}
