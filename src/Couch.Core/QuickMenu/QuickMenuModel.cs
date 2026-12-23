using Couch.Core.Logging;
using Couch.Core.Power;
using Serilog;

namespace Couch.Core.QuickMenu;

public enum QuickMenuItem
{
    VolumeUp,
    VolumeDown,
    Mute,
    BackToDesk,
    QuitGame,
    /// <summary>The Power menu (PowerMenuModel).</summary>
    Power,
    /// <summary>Mouse mode on or off, when the agent has it.</summary>
    MouseMode,
    /// <summary>The FPS counter in the corner on or off, when the agent has it.</summary>
    FpsCounter,
    /// <summary>Where the sound plays (the TV, headphones, ...): opens the list of playback
    /// devices.</summary>
    Sound,
    Close,
    /// <summary>One speaker's volume while surround plays (in place of Volume up, down and Mute): a
    /// slider each.
    /// The soundbar is one slider for its three channels, front left, centre and front right.</summary>
    ChannelSoundbar,
    ChannelSurroundLeft,
    ChannelSurroundRight,
    ChannelSubwoofer,
    /// <summary>In Maru: the list of its spaces (QuickMenuModel.Places).</summary>
    GoTo,
    /// <summary>Over a web app: Maru comes back and the app closes or is minimised (WebAppReturn).</summary>
    BackToMaru,
}

public enum QuickMenuView
{
    Closed,
    Menu,
    /// <summary>"Quit the game?" with Quit and Cancel.</summary>
    ConfirmQuit,
    /// <summary>The Power menu's rows (PowerMenuModel.Choices).</summary>
    Power,
    /// <summary>A power action's question (PendingPower) with Cancel and the action.</summary>
    ConfirmPower,
    /// <summary>The sleep timer's choices.</summary>
    SleepTimer,
    /// <summary>The playback devices (SoundDevices), the one in use ticked.</summary>
    Sound,
    /// <summary>
    /// "Exit to desktop?" with Stay and Exit to desktop, as B on Home asks it.
    /// </summary>
    ConfirmDesk,
    /// <summary>A slider per speaker, while surround plays (ShowsChannels).</summary>
    Speakers,
    /// <summary>"Go to": Maru's spaces (Places), the one you are in ticked.</summary>
    Places,
}

/// <summary>
/// The quick menu's rules, without a window: what it lists, what each item does, and the
/// confirmation before quitting a game. The shell's QuickMenuWindow shows it and feeds it input.
/// It is Maru's one menu: over its own pages it has Go to, over a web app Back to Maru, over a
/// game Quit game, and the rest is the same everywhere.
///
/// Opening reads the running game and the volume once, so the menu describes the moment it was
/// opened. Quit game is listed only while a game is running and always asks first. Back to the
/// desk asks the agent (UserChoseDesk over the pipe) and closes the menu once the agent has it.
/// </summary>
public sealed class QuickMenuModel(VolumeControl volume, IRunningGame game, Func<Task<bool>> toDesk, ILogger log, PowerMenuModel? power = null,
    MouseModeChoice? mouseMode = null, TvVolumeChoice? tvVolume = null, MusicChoice? music = null, SoundOutputChoice? sound = null, FpsCounterChoice? fps = null,
    SurroundChannelsChoice? surround = null)
{
    /// <summary>The speaker sliders in the order they are listed.</summary>
    public static readonly IReadOnlyList<QuickMenuItem> ChannelItems =
    [
        QuickMenuItem.ChannelSoundbar, QuickMenuItem.ChannelSurroundLeft, QuickMenuItem.ChannelSurroundRight, QuickMenuItem.ChannelSubwoofer,
    ];

    /// <summary>The soundbar's three channels, moved together by its one slider.</summary>
    public static readonly IReadOnlyList<Audio.Surround.SurroundBus> SoundbarChannels =
        [Audio.Surround.SurroundBus.FrontLeft, Audio.Surround.SurroundBus.Centre, Audio.Surround.SurroundBus.FrontRight];

    public const string SoundbarTitle = "Soundbar";

    /// <summary>The channels a slider moves: three for the soundbar, one for each other speaker, none
    /// for other rows.</summary>
    public static IReadOnlyList<Audio.Surround.SurroundBus> ChannelsOf(QuickMenuItem item) => item switch
    {
        QuickMenuItem.ChannelSoundbar => SoundbarChannels,
        QuickMenuItem.ChannelSurroundLeft => [Audio.Surround.SurroundBus.SurroundLeft],
        QuickMenuItem.ChannelSurroundRight => [Audio.Surround.SurroundBus.SurroundRight],
        QuickMenuItem.ChannelSubwoofer => [Audio.Surround.SurroundBus.Lfe],
        _ => [],
    };

    /// <summary>A speaker slider's name for people.</summary>
    public static string ChannelTitle(QuickMenuItem item) =>
        item == QuickMenuItem.ChannelSoundbar ? SoundbarTitle : ChannelsOf(item) is [var b] ? Audio.Surround.SurroundAuto.ChannelName(b) : "";

    /// <summary>Surround plays now (read as the menu opens): the menu shows a slider per channel in
    /// place of the volume rows.</summary>
    public bool ShowsChannels { get; private set; }

    /// <summary>A speaker's volume in dB, as saved. The soundbar's three channels are one number; if
    /// they were
    /// saved apart (set one by one before), it shows their average, rounded, and its first move sets
    /// all three.</summary>
    public int ChannelLevel(QuickMenuItem item)
    {
        var buses = ChannelsOf(item);
        if (surround is null || buses.Count == 0) return 0;
        var levels = surround.Levels();
        return (int)Math.Round(buses.Average(b => levels[(int)b]), MidpointRounding.AwayFromZero);
    }

    /// <summary>A speaker slider moved: heard at once and saved (each of the soundbar's channels to
    /// the same level).
    /// Does not rebuild the menu (the slider shows its own number).</summary>
    public void SetChannel(QuickMenuItem item, int db)
    {
        var buses = ChannelsOf(item);
        if (surround is null || buses.Count == 0) return;
        db = Math.Clamp(db, Audio.Surround.SurroundAuto.MinLevelDb, Audio.Surround.SurroundAuto.MaxLevelDb);
        foreach (var b in buses) surround.Set(b, db);
        log.Line($"quick menu: {ChannelTitle(item)} {db} dB");
    }

    /// <summary>What plays on the PC (the agent's answer), shown under the title; null: nothing
    /// plays, no section.</summary>
    public Audio.NowPlaying? Music { get; private set; }

    /// <summary>Raised when <see cref="Music"/> changed (the panel updates that section in place, so
    /// the focus stays where it is).</summary>
    public event Action? MusicChanged;

    /// <summary>The agent said what plays now (or that nothing does). Ignored while closed; told only
    /// on a change.</summary>
    public void ShowMusic(Audio.NowPlaying? now)
    {
        if (!IsOpen || music is null || Equals(now, Music)) return;
        bool appeared = Music is null && now is not null, gone = Music is not null && now is null;
        Music = now;
        if (appeared || gone) log.Line(now is null ? "quick menu: nothing plays now; Now playing goes" : $"quick menu: now playing in {now.App}{(now.Playing ? "" : " (paused)")}");
        MusicChanged?.Invoke();
    }

    /// <summary>A music button (Audio.MediaActions): asked of the agent for the session shown. False
    /// when there is none, or it was not asked.</summary>
    public async Task<bool> PressMusic(string action)
    {
        if (music is null || Music is not { } now || !Audio.MediaActions.Known(action)) return false;
        log.Line($"quick menu: music {action} in {now.App}");
        return await music.Control(now.SessionId, action).ConfigureAwait(false);
    }

    /// <summary>
    /// The volume rows press the TV's own volume keys instead of Windows' volume. The TV does not
    /// say its level, so the rows show none.
    /// </summary>
    public bool VolumeOnTv => tvVolume is not null && (tvVolume.Applies?.Invoke() ?? true);

    /// <summary>The menu's line when the TV's volume could not be pressed.</summary>
    public const string TvVolumeMissing = $"{Couch.Core.Brand.AppName} is not running in the background, so the TV's volume cannot be changed.";

    /// <summary>Mouse mode's row, when the agent has it: on or off as the agent last said (null: not
    /// known yet).</summary>
    public bool? MouseModeOn => mouseMode?.IsOn();

    /// <summary>The FPS counter's row, when the agent has it: on or off as the agent last said (null:
    /// not known yet).</summary>
    public bool? FpsCounterOn => fps?.IsOn();

    /// <summary>The Power menu, when the shell has one.</summary>
    public PowerMenuModel? PowerMenu => power;

    /// <summary>Where Go to leads; none (no Go to) while something else than Maru's pages is in front.</summary>
    public IReadOnlyList<QuickMenuPlace> Places { get; init; } = [];

    /// <summary>The web app in front, with the way back from it; null when there is none.</summary>
    public WebAppChoice? App { get; init; }

    /// <summary>"Switch profile" at the top of Power, on Maru's pages with more than one profile.</summary>
    public ProfileChoice? Profile { get; init; }

    /// <summary>Says what was asked for once the menu has closed ("Going to sleep"), where Maru's pages show it.</summary>
    public Action<string>? Said { get; init; }

    /// <summary>What the menu stands over: the game's name or the web app's, or null on Maru's own pages.</summary>
    public string? Over => Game?.Name ?? App?.Name;

    /// <summary>The power action being asked about (View ConfirmPower).</summary>
    public PowerChoice? PendingPower { get; private set; }

    public QuickMenuView View { get; private set; } = QuickMenuView.Closed;

    // A confirmed question is on its way to the agent: a second press does not send it twice.
    private bool _asking;

    public bool IsOpen => View != QuickMenuView.Closed;

    /// <summary>The game running when the menu was opened, or null.</summary>
    public RunningGameInfo? Game { get; private set; }

    /// <summary>The QuickMenuShowsTime setting: the time (and how long the game has run) under the
    /// title.</summary>
    public bool ShowsTime { get; init; }

    /// <summary>The clock the time line reads (tests set it).</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>
    /// "9:42 PM · Playing for 1 h 12 min" (or just the time with no game, or no start known), read
    /// again each time it is drawn; null when the setting is off.
    /// </summary>
    public string? TimeLine(System.Globalization.CultureInfo? culture = null)
    {
        if (!ShowsTime) return null;
        var utc = UtcNow();
        return Support.ClockWords.QuickMenuLine(utc.ToLocalTime(), utc, Game?.StartedUtc, culture);
    }

    public VolumeLevel? Volume { get; private set; }

    /// <summary>A line to show under the items (an error, or what just happened), or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Raised after anything shown changes.</summary>
    public event Action? Changed;

    /// <summary>Raised when the menu closes, with why (for the log and to give focus back).</summary>
    public event Action<string>? Closed;

    public IReadOnlyList<QuickMenuItem> Items
    {
        get
        {
            // While surround plays the sound goes around Windows' volume (the TV's device is held for
            // Dolby Digital), so each channel gets its own slider instead.
            var items = ShowsChannels ? [.. ChannelItems] : new List<QuickMenuItem> { QuickMenuItem.VolumeUp, QuickMenuItem.VolumeDown, QuickMenuItem.Mute };
            // The way on or back comes first, so it has the focus as the menu opens.
            if (App is not null) items.Insert(0, QuickMenuItem.BackToMaru);
            else if (Places.Count > 0) items.Insert(0, QuickMenuItem.GoTo);
            if (Game is not null) items.Add(QuickMenuItem.QuitGame);
            if (mouseMode is not null) items.Add(QuickMenuItem.MouseMode);
            if (sound is not null) items.Add(QuickMenuItem.Sound);
            if (fps is not null) items.Add(QuickMenuItem.FpsCounter);
            if (power is not null) items.Add(QuickMenuItem.Power);
            items.Add(QuickMenuItem.BackToDesk);
            items.Add(QuickMenuItem.Close);
            return items;
        }
    }

    public void Open(string why)
    {
        if (IsOpen) return;
        ShowsChannels = surround?.Playing() ?? false;
        Game = game.Current;
        Volume = VolumeOnTv ? null : volume.Read();
        Message = null;
        View = QuickMenuView.Menu;
        log.Line($"quick menu: opened ({why}); game: {(Game is { } g ? $"{g.Name} ({g.Id})" : "none")}{(App is { } a ? $"; web app: {a.Name}" : "")}; volume: {(VolumeOnTv ? "the TV's own" : Volume is { } v ? v.ToString() : "unknown")}");
        Changed?.Invoke();
    }

    public void Close(string why)
    {
        if (!IsOpen) return;
        View = QuickMenuView.Closed;
        Music = null; // asked again at the next open
        log.Line($"quick menu: closed ({why})");
        Changed?.Invoke();
        Closed?.Invoke(why);
    }

    /// <summary>The chord or Guide again: open when closed, close when open.</summary>
    public void Toggle(string why)
    {
        if (IsOpen) Close(why);
        else Open(why);
    }

    /// <summary>B: from a question or the timer's list back one step; from the Power rows to the
    /// menu; from the menu, closed.</summary>
    public void Back()
    {
        switch (View)
        {
            case QuickMenuView.ConfirmQuit: CancelQuit(); break;
            case QuickMenuView.ConfirmDesk: CancelDesk(); break;
            case QuickMenuView.ConfirmPower or QuickMenuView.SleepTimer: ShowPower(PendingPower is null ? "back" : "cancelled"); break;
            case QuickMenuView.Power: Show(QuickMenuView.Menu, "quick menu: back from Power"); break;
            case QuickMenuView.Speakers: Show(QuickMenuView.Menu, "quick menu: back from the speakers"); break;
            case QuickMenuView.Sound: Show(QuickMenuView.Menu, "quick menu: back from Sound"); break;
            case QuickMenuView.Places: Show(QuickMenuView.Menu, "quick menu: back from Go to"); break;
            default: Close("back"); break;
        }
    }

    /// <summary>The speakers' sliders (while surround plays); B comes back to the menu.</summary>
    public void ShowSpeakers()
    {
        if (View != QuickMenuView.Menu || !ShowsChannels) return;
        Message = null;
        Show(QuickMenuView.Speakers, "quick menu: speakers");
    }

    // ---- Go to ----

    /// <summary>A place in the Go to list: the menu closes, then Maru goes there.</summary>
    public void ChoosePlace(QuickMenuPlace place)
    {
        if (View != QuickMenuView.Places || !Places.Contains(place)) return;
        Close($"going to {place.Title}");
        place.Go();
    }

    /// <summary>"Switch profile" in Power: the menu closes and "Who's watching?" opens.</summary>
    public void SwitchProfile()
    {
        if (View != QuickMenuView.Power || Profile is null) return;
        Close("switching profile");
        Profile.Open();
    }

    // ---- Sound ----

    /// <summary>The playback devices listed in the Sound view (read when it opens).</summary>
    public IReadOnlyList<Session.AudioDevice> SoundDevices { get; private set; } = [];

    /// <summary>The rows' names, one per device in <see cref="SoundDevices"/>
    /// (Audio.SoundDeviceNames).</summary>
    public IReadOnlyList<string> SoundDeviceNames { get; private set; } = [];

    /// <summary>The device the sound plays on now (Windows' default), or "" when not known.</summary>
    public string SoundCurrentId { get; private set; } = "";

    /// <summary>The Sound row's value: the name of the device in use, or null.</summary>
    public string? SoundName => sound is null ? null : Name(sound.CurrentId());

    private string? Name(string? id)
    {
        if (string.IsNullOrEmpty(id) || sound is null) return null;
        var list = SoundDevices.Count > 0 ? SoundDevices : sound.Devices();
        var d = list.FirstOrDefault(d => d.Id == id);
        return d is null ? null : Audio.SoundDeviceNames.Short(d.Name);
    }

    private void ShowSound()
    {
        SoundDevices = sound!.Devices();
        SoundDeviceNames = Audio.SoundDeviceNames.ForList(SoundDevices);
        SoundCurrentId = sound.CurrentId() ?? "";
        Show(QuickMenuView.Sound, $"quick menu: sound ({SoundDevices.Count} device(s); now {Name(SoundCurrentId) ?? "unknown"})");
    }

    /// <summary>
    /// A device in the Sound view: the sound (and calls) play there until couch mode ends, when the
    /// desk's devices come back as always. Back to the menu with what happened.
    /// </summary>
    public void ChooseSound(Session.AudioDevice device)
    {
        if (View != QuickMenuView.Sound || sound is null) return;
        string shown = Audio.SoundDeviceNames.Short(device.Name);
        if (device.Id == SoundCurrentId)
        {
            Message = $"The sound already plays on {shown}.";
            Show(QuickMenuView.Menu, $"quick menu: sound stays on {device.Name}");
            return;
        }
        string before = Name(SoundCurrentId) ?? "unknown";
        bool ok = sound.Choose(device.Id);
        log.Line($"quick menu: sound: before {before}; chose {device.Name}; {(ok ? "done" : "failed")}; now {Name(sound.CurrentId()) ?? "unknown"}");
        Message = ok ? $"The sound now plays on {shown}." : $"The sound could not be moved to {shown}.";
        if (ok) SoundCurrentId = device.Id;
        Volume = VolumeOnTv ? null : volume.Read();
        Show(QuickMenuView.Menu, "quick menu: back from Sound");
    }

    // ---- Power ----

    /// <summary>A row of the Power view: the timer opens its list; an action asks first (Cancel
    /// focused).</summary>
    public void ChoosePower(PowerChoice choice)
    {
        if (View != QuickMenuView.Power || power is null || !power.Choices.Contains(choice)) return;
        Message = null;
        if (choice == PowerChoice.SleepTimer)
        {
            Show(QuickMenuView.SleepTimer, "quick menu: sleep timer");
            return;
        }
        PendingPower = choice;
        Show(QuickMenuView.ConfirmPower, $"quick menu: asking before {PowerMenuModel.Words(choice)}");
    }

    /// <summary>The action on the question: the agent is asked; the menu closes when it has it.</summary>
    public async Task ConfirmPower()
    {
        if (_asking || View != QuickMenuView.ConfirmPower || power is null || PendingPower is not { } choice) return;
        string said;
        _asking = true;
        try { said = await power.Confirm(choice, "the quick menu"); }
        finally { _asking = false; }
        PendingPower = null;
        if (!IsOpen) return; // closed meanwhile: the answer never opens it again
        if (said == PowerMenuModel.AgentMissing)
        {
            Message = said;
            ShowPower("the agent is not running");
            return;
        }
        Message = said;
        Close($"power: {PowerMenuModel.Words(choice)} confirmed");
        Said?.Invoke(said);
    }

    /// <summary>A sleep timer choice: started, changed or turned off; back to the Power rows with
    /// what happened.</summary>
    public void ChooseTimer(SleepTimerChoice choice)
    {
        if (View != QuickMenuView.SleepTimer || power is null) return;
        Message = power.ChooseTimer(choice);
        ShowPower("sleep timer chosen");
    }

    private void ShowPower(string why)
    {
        PendingPower = null;
        Show(QuickMenuView.Power, "quick menu: power (" + why + ")");
    }

    private void Show(QuickMenuView view, string line)
    {
        View = view;
        log.Line(line);
        Changed?.Invoke();
    }

    public async Task Choose(QuickMenuItem item)
    {
        if (View != QuickMenuView.Menu || !Items.Contains(item)) return;
        Message = null;
        switch (item)
        {
            case QuickMenuItem.VolumeUp or QuickMenuItem.VolumeDown or QuickMenuItem.Mute when tvVolume is not null && VolumeOnTv:
                var key = item switch { QuickMenuItem.VolumeUp => Audio.TvVolumeKey.Up, QuickMenuItem.VolumeDown => Audio.TvVolumeKey.Down, _ => Audio.TvVolumeKey.Mute };
                Message = await tvVolume.Press(key) ? Audio.TvVolumeKeys.Toast(key) : TvVolumeMissing;
                break;
            case QuickMenuItem.VolumeUp: Volume = volume.Up() ?? Volume; break;
            case QuickMenuItem.VolumeDown: Volume = volume.Down() ?? Volume; break;
            case QuickMenuItem.Mute: Volume = volume.ToggleMute() ?? Volume; break;
            case QuickMenuItem.QuitGame:
                View = QuickMenuView.ConfirmQuit;
                log.Line($"quick menu: asking before quitting {Game?.Name}");
                break;
            case QuickMenuItem.GoTo:
                Show(QuickMenuView.Places, "quick menu: go to");
                return;
            case QuickMenuItem.BackToMaru when App is not null:
                // Maru takes the screen under the menu first, so the app never shows in between.
                Close(App.Return() ? $"back to {Couch.Core.Brand.AppName} from {App.Name}" : $"{App.Name} had already ended");
                return;
            case QuickMenuItem.Power:
                ShowPower("opened");
                return;
            case QuickMenuItem.Sound when sound is not null:
                ShowSound();
                return;
            case QuickMenuItem.FpsCounter when fps is not null:
                log.Line($"quick menu: FPS counter chosen (it was {(fps.IsOn() is { } was ? (was ? "on" : "off") : "unknown")})");
                if (await fps.Toggle())
                {
                    Close("FPS counter switched");
                    return;
                }
                Message = $"The {Couch.Core.Brand.AppName} agent is not running, so the FPS counter cannot be switched.";
                break;
            case QuickMenuItem.MouseMode when mouseMode is not null:
                log.Line($"quick menu: mouse mode chosen (it was {(mouseMode.IsOn() is { } on ? (on ? "on" : "off") : "unknown")})");
                if (await mouseMode.Toggle())
                {
                    Close("mouse mode switched");
                    return;
                }
                Message = $"The {Couch.Core.Brand.AppName} agent is not running, so mouse mode cannot be switched.";
                break;
            case QuickMenuItem.BackToDesk:
                View = QuickMenuView.ConfirmDesk;
                log.Line("quick menu: asking before going back to the desk");
                break;
            case QuickMenuItem.Close:
                Close("closed from the menu");
                return;
        }
        Changed?.Invoke();
    }

    /// <summary>Quit on the confirmation: ends the game. The menu closes when it worked.</summary>
    public QuitResult ConfirmQuit()
    {
        if (View != QuickMenuView.ConfirmQuit) return new(false, "nothing to confirm");
        var result = game.Quit();
        log.Line($"quick menu: quit {Game?.Name}: {(result.Ok ? "done" : "failed")}: {result.Detail}");
        if (result.Ok)
        {
            Game = null;
            Close("game quit");
        }
        else
        {
            View = QuickMenuView.Menu;
            Message = "The game could not be closed: " + result.Detail;
            Changed?.Invoke();
        }
        return result;
    }

    /// <summary>Exit to desktop on the question: the agent puts the desk back and the menu closes;
    /// without the agent, the menu says so.</summary>
    public async Task<bool> ConfirmDesk()
    {
        if (_asking || View != QuickMenuView.ConfirmDesk) return false;
        log.Line("quick menu: back to the desk confirmed");
        bool sent;
        _asking = true;
        try { sent = await toDesk(); }
        finally { _asking = false; }
        if (sent)
        {
            Close("going back to the desk");
            Said?.Invoke("Exiting to desktop");
            return true;
        }
        if (!IsOpen) return false; // closed meanwhile: the answer never opens it again
        View = QuickMenuView.Menu;
        Message = $"The {Couch.Core.Brand.AppName} agent is not running, so there is no desk to go back to.";
        Changed?.Invoke();
        return false;
    }

    /// <summary>Stay (or B) on the question: back to the menu, nothing done.</summary>
    public void CancelDesk()
    {
        if (View != QuickMenuView.ConfirmDesk) return;
        View = QuickMenuView.Menu;
        log.Line("quick menu: going back to the desk cancelled");
        Changed?.Invoke();
    }

    public void CancelQuit()
    {
        if (View != QuickMenuView.ConfirmQuit) return;
        View = QuickMenuView.Menu;
        log.Line("quick menu: quit cancelled");
        Changed?.Invoke();
    }
}

/// <summary>One of Maru's spaces in Go to. Icon: the design system's name for it; Here: the space you are in.</summary>
public sealed record QuickMenuPlace(string Title, string Icon, bool Here, Action Go);

/// <summary>The web app under the menu, and bringing Maru back from it (false: it is no longer running).</summary>
public sealed record WebAppChoice(string Name, Func<bool> Return);

/// <summary>The profile in use, and what opens "Who's watching?".</summary>
public sealed record ProfileChoice(string Current, Action Open);

/// <summary>The quick menu's volume rows on the TV's own volume: a key pressed (false: the agent is
/// not there).</summary>
/// <remarks>Applies: whether presses still go to the TV (null: always); the sound may have moved to
/// headphones since the menu opened.</remarks>
public sealed record TvVolumeChoice(Func<Audio.TvVolumeKey, Task<bool>> Press, Func<bool>? Applies = null);

/// <summary>The quick menu's Sound row: the playback devices, the one in use, and moving the sound to
/// one (false: it failed).</summary>
public sealed record SoundOutputChoice(Func<IReadOnlyList<Session.AudioDevice>> Devices, Func<string?> CurrentId, Func<string, bool> Choose);

/// <summary>The quick menu's Mouse mode row: whether it is on (as the agent last said), and switching
/// it (false: the agent is not there).</summary>
public sealed record MouseModeChoice(Func<bool?> IsOn, Func<Task<bool>> Toggle);

/// <summary>The quick menu's FPS counter row, when the agent is there: whether it is on (as the agent
/// last said), and switching it (false: the agent is not there).</summary>
/// <summary>Surround's channel volumes for the quick menu: whether it plays now, the saved levels
/// (six, by SurroundBus), and setting one.</summary>
public sealed record SurroundChannelsChoice(Func<bool> Playing, Func<IReadOnlyList<int>> Levels, Action<Audio.Surround.SurroundBus, int> Set);

public sealed record FpsCounterChoice(Func<bool?> IsOn, Func<Task<bool>> Toggle);

/// <summary>The quick menu's music buttons, when the agent is there: Control(session, action) asks it
/// (MediaControl).</summary>
public sealed record MusicChoice(Func<string, string, Task<bool>> Control);
