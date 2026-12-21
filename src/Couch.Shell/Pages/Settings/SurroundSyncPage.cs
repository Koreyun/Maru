using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Core.Audio.Surround;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// The Speaker sync page without Avalonia: a voice or a metronome looping on every speaker,
/// and each speaker's delay (SurroundDelays), volume (SurroundLevels) and on/off. Delays and
/// volumes are saved as they change, through the settings view model like any setting; off is
/// only for now, to line up two speakers before the third.
/// </summary>
public sealed class SurroundSyncModel(SettingsViewModel vm, ISurroundSessions? sessions, ILogger log) : IDisposable
{
    public static readonly IReadOnlyList<SurroundOutput> Speakers = [SurroundOutput.Front, SurroundOutput.Left, SurroundOutput.Right];

    public const string Title = "Speaker sync";

    public const string Help = "Play the metronome and change each speaker's delay until you hear one tick, not two. " +
        "Then play the voice and set each speaker's volume. Turn a speaker off to line up the other two first.";

    public const string NoFront = "Choose the front speaker first, in Surround from several speakers.";
    public const string NotHere = "Speaker sync can't play here.";
    public const string CouldNotStart = "The sound didn't start. Check that the TV is on, then try again.";

    public const int DelayStepMs = 5;

    private readonly bool[] _off = new bool[3];
    private ISurroundSync? _sync;

    private CouchSettings S => vm.Settings;

    public bool HasFront => SurroundAuto.Setup(S) is not null;

    /// <summary>Whether a device is named for this speaker (an empty left or right plays from the front).</summary>
    public bool IsNamed(SurroundOutput o) => Device(o).Length > 0;

    public string Device(SurroundOutput o) => (o switch { SurroundOutput.Left => S.SurroundLeft, SurroundOutput.Right => S.SurroundRight, _ => S.SurroundFront }).Trim();

    public int Delay(SurroundOutput o) => SurroundAuto.ParseDelays(S.SurroundDelays)[(int)o];
    public int Level(SurroundOutput o) => SurroundAuto.ParseLevels(S.SurroundLevels)[(int)o];
    public bool IsOff(SurroundOutput o) => _off[(int)o];
    public bool Playing => _sync is not null;

    /// <summary>What plays now; null when nothing does.</summary>
    public SurroundSyncSound? Sound { get; private set; }

    public static string Label(SurroundOutput o) => o switch { SurroundOutput.Left => "Left surround", SurroundOutput.Right => "Right surround", _ => "Front" };

    /// <summary>"+3 dB", "0 dB", "-6 dB".</summary>
    public static string LevelText(int db) => db > 0 ? $"+{db} dB" : $"{db} dB";

    /// <summary>What the map shows under a speaker's name.</summary>
    public string Detail(SurroundOutput o) =>
        !IsNamed(o) ? (o == SurroundOutput.Front ? "Not set" : "Plays from the front")
        : IsOff(o) ? "Off"
        // No-break spaces keep "320 ms" and "-3 dB" whole when the map's narrow tile wraps the line.
        : $"{Delay(o)}\u00A0ms · {LevelText(Level(o)).Replace(' ', '\u00A0')}";

    /// <summary>Starts the voice or the metronome, or changes to it while the other plays; null when it plays, else what to tell the person.</summary>
    public string? Play(SurroundSyncSound sound = SurroundSyncSound.Voice)
    {
        if (_sync is not null)
        {
            if (Sound == sound) return null;
            if (!_sync.SetSound(sound)) return NotHere;
            Sound = sound;
            return null;
        }
        if (SurroundAuto.Setup(S) is not { } setup) return NoFront;
        if (sessions is null) return NotHere;
        SurroundNow.Claim(); // the interface sounds let go of the TV's device first
        _sync = sessions.StartSync(setup, sound, out string why);
        if (_sync is null)
        {
            SurroundNow.Release();
            log.Information("{Line:l}", $"settings: speaker sync: {sound} did not start: {why}");
            return CouldNotStart;
        }
        foreach (var o in Speakers)
            if (_off[(int)o]) _sync.SetMuted(o, true);
        Sound = sound;
        SurroundNow.LiningUp(_sync); // the TV remote moves the surrounds here as it does over a film
        log.Information("{Line:l}", $"settings: speaker sync: {sound} plays");
        return null;
    }

    public void Stop()
    {
        if (_sync is null) return;
        SurroundNow.LiningUp(null);
        _sync.Dispose();
        _sync = null;
        Sound = null;
        SurroundNow.Release();
        log.Information("{Line:l}", "settings: speaker sync: the sound stopped");
    }

    /// <summary>One speaker's delay, saved at once and heard at once. Returns why it was not saved, or null.</summary>
    public string? SetDelay(SurroundOutput o, int ms)
    {
        var d = SurroundAuto.ParseDelays(S.SurroundDelays);
        d[(int)o] = Math.Clamp(ms, 0, OutputTiming.MaxDelayMs);
        _sync?.SetDelay(o, d[(int)o]);
        return vm.SetText(nameof(CouchSettings.SurroundDelays), SurroundAuto.Join(d));
    }

    /// <summary>One speaker's volume, saved at once and heard at once. Returns why it was not saved, or null.</summary>
    public string? SetLevel(SurroundOutput o, int db)
    {
        var l = SurroundAuto.ParseLevels(S.SurroundLevels);
        l[(int)o] = Math.Clamp(db, SurroundAuto.MinLevelDb, SurroundAuto.MaxLevelDb);
        _sync?.SetLevel(o, l[(int)o]);
        return vm.SetText(nameof(CouchSettings.SurroundLevels), SurroundAuto.Join(l));
    }

    /// <summary>A speaker off or on again, for now only (not saved).</summary>
    public void SetOff(SurroundOutput o, bool off)
    {
        _off[(int)o] = off;
        _sync?.SetMuted(o, off);
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Speaker sync: the rows on the left (Play a voice, Metronome, then each speaker's delay, volume and on/off),
/// the room on the right (<see cref="CouchSpeakerMap"/>), the speaker being changed outlined. The
/// sound stops when the page closes.
/// </summary>
public sealed class SurroundSyncPage : UserControl, INavActionHandler, Couch.Shell.Host.IInkFoot
{
    private readonly SurroundSyncModel _model;
    private readonly TextBlock _status = Ui.Text("", "body tertiary");

    public SurroundSyncPage(SettingsContext ctx, SurroundSyncModel model)
    {
        _model = model;
        var rows = new StackPanel { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };

        PlayRow = new CouchToggleRow { Title = "Play a voice", IsOn = false };
        MetronomeRow = new CouchToggleRow { Title = "Metronome", IsOn = false };
        foreach (var (row, sound) in new[] { (PlayRow, SurroundSyncSound.Voice), (MetronomeRow, SurroundSyncSound.Metronome) })
        {
            row.Click += (_, _) =>
            {
                // One at a time: the other one's row takes over, its own turns it off.
                if (_model.Sound == sound) { _model.Stop(); Say(null); }
                else Say(_model.Play(sound));
                PlayRow.IsOn = _model.Sound == SurroundSyncSound.Voice;
                MetronomeRow.IsOn = _model.Sound == SurroundSyncSound.Metronome;
            };
            row.GotFocus += (_, _) => Map.Select(null);
            rows.Children.Add(row);
        }
        _status.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _status.IsVisible = false;
        rows.Children.Add(_status);

        if (!_model.HasFront)
        {
            PlayRow.IsEnabled = MetronomeRow.IsEnabled = false;
            Say(SurroundSyncModel.NoFront);
        }
        else
        {
            foreach (var o in SurroundSyncModel.Speakers)
                if (_model.IsNamed(o)) AddSpeaker(rows, o, ctx);
        }

        foreach (var o in SurroundSyncModel.Speakers) ShowOnMap(o);

        var left = EditorLayout.Layout(SurroundSyncModel.Title, SurroundSyncModel.Help, Ui.Scroller(rows, horizontal: false));
        Map.VerticalAlignment = VerticalAlignment.Center;
        Map.HorizontalAlignment = HorizontalAlignment.Center;
        Map.Margin = new Thickness(0, T.SafeArea.Vertical, T.SafeArea.Horizontal, T.Size.HintBarReserve);
        var page = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        page.Children.Add(left);
        Grid.SetColumn(Map, 1);
        page.Children.Add(Map);
        Content = ScreenCanvas.Wrap(page);
        Ui.KeepFocusInView(this);
        DetachedFromVisualTree += (_, _) => _model.Stop();
    }

    public SurroundSyncModel Model => _model;

    /// <summary>A focused stepper owns Left and Right (the delay and volume rows).</summary>
    public bool HandleAction(NavAction action) => FocusController.Focused(this) is INavActionHandler control && control.HandleAction(action);
    public CouchToggleRow PlayRow { get; }
    public CouchToggleRow MetronomeRow { get; }
    public CouchSpeakerMap Map { get; } = new();

    /// <summary>Each speaker's rows (tests and screenshots).</summary>
    public Dictionary<SurroundOutput, (CouchStepperRow Delay, CouchStepperRow Volume, CouchToggleRow On)> Rows { get; } = [];

    public string Status => _status.IsVisible ? _status.Text ?? "" : "";

    private void Say(string? words)
    {
        _status.Text = words ?? "";
        _status.IsVisible = !string.IsNullOrEmpty(words);
    }

    private void AddSpeaker(StackPanel rows, SurroundOutput o, SettingsContext ctx)
    {
        var heading = Ui.Text($"{SurroundSyncModel.Label(o)} · {Couch.Core.Setup.SwitchPreview.DeviceName(_model.Device(o))}", "caption secondary");
        heading.Margin = new Thickness(T.Space.M, T.Space.L, 0, 0);
        rows.Children.Add(heading);

        var delay = new CouchStepperRow
        {
            Title = "Delay", Minimum = 0, Maximum = OutputTiming.MaxDelayMs, Step = SurroundSyncModel.DelayStepMs,
            Formatter = n => $"{n} ms", Number = _model.Delay(o),
        };
        delay.NumberChanged += n => { Saved(ctx, _model.SetDelay(o, n)); ShowOnMap(o); };
        var volume = new CouchStepperRow
        {
            Title = "Volume", Minimum = SurroundAuto.MinLevelDb, Maximum = SurroundAuto.MaxLevelDb, Step = 1,
            Formatter = SurroundSyncModel.LevelText, Number = _model.Level(o),
        };
        volume.NumberChanged += n => { Saved(ctx, _model.SetLevel(o, n)); ShowOnMap(o); };
        var on = new CouchToggleRow { Title = "Play this speaker", IsOn = !_model.IsOff(o) };
        on.Click += (_, _) => { _model.SetOff(o, !_model.IsOff(o)); on.IsOn = !_model.IsOff(o); ShowOnMap(o); };

        foreach (var row in new CouchListRow[] { delay, volume, on })
        {
            row.MaxWidth = double.PositiveInfinity;
            row.GotFocus += (_, _) => Map.Select(Place(o));
            rows.Children.Add(row);
        }
        Rows[o] = (delay, volume, on);
    }

    private static void Saved(SettingsContext ctx, string? problem)
    {
        if (problem is not null) ctx.Log.Warning("{Line:l}", $"settings: speaker sync not saved: {problem}");
    }

    private void ShowOnMap(SurroundOutput o)
    {
        var tile = Map[Place(o)];
        tile.Title = o switch { SurroundOutput.Left => "Left", SurroundOutput.Right => "Right", _ => "Front" };
        tile.Detail = _model.Detail(o);
        tile.IsOff = !_model.IsNamed(o) || _model.IsOff(o);
    }

    public static SpeakerPlace Place(SurroundOutput o) => o switch { SurroundOutput.Left => SpeakerPlace.Left, SurroundOutput.Right => SpeakerPlace.Right, _ => SpeakerPlace.Front };
}
