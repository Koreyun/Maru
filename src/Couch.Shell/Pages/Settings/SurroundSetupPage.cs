using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Couch.Core.Audio;
using Couch.Core.Audio.Surround;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// Surround from several speakers, set up step by step on any PC: the virtual
/// 5.1 device, the front, the two surrounds, lining them up by ear, then on. Off by default; its
/// other settings sit under "More surround settings" rather than in Sound's list. What
/// is missing is said under the rows (SurroundGuide), and surround cannot be turned on before it.
/// </summary>
public sealed class SurroundSetupPage : UserControl, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    public const string Title = "Surround from several speakers";
    public const string Help = "Experimental. Films and shows with 5.1 or 7.1 sound play from the TV or soundbar in front of you and from speakers beside you. Stereo plays as before.";
    public const string MoreTitle = "More surround settings";

    private readonly SettingsContext _ctx;
    private readonly SettingsViewModel _vm;
    private readonly IReadOnlyList<AudioDevice> _devices;
    private readonly TextBlock _note = Ui.Text("", "body secondary");
    private readonly Dictionary<SurroundRole, CouchListRow> _roles = [];
    private string? _focusHelp;

    public SurroundSetupPage(SettingsContext ctx, SettingsViewModel vm)
    {
        _ctx = ctx;
        _vm = vm;
        try { _devices = ctx.Probe().PlaybackDevices(); }
        catch (Exception e)
        {
            ctx.Log.Warning("{Line:l}", $"surround setup: the sound devices could not be read: {e.Message}");
            _devices = [];
        }
        _note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;

        var rows = new StackPanel { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
        // On and off first, as a console's own settings put it; the steps under it.
        OnRow = new CouchToggleRow { Title = "Surround", IsOn = _vm.Settings.SurroundAuto };
        Watch(OnRow, null);
        OnRow.Click += (_, _) =>
        {
            if (!_vm.Settings.SurroundAuto && Refuse()) { OnRow.IsOn = false; return; }
            _vm.Toggle(nameof(CouchSettings.SurroundAuto));
            _ctx.Log.Information("{Line:l}", $"surround setup: surround {(_vm.Settings.SurroundAuto ? "on" : "off")}");
        };
        rows.Children.Add(OnRow);
        VirtualRow = Row("Virtual 5.1 device", "IconSound", chevron: false,
            SurroundGuide.Virtual(_vm.Settings, _devices) is null ? SurroundGuide.VirtualMissing
                : $"Films play into this device and {Couch.Core.Brand.AppName} sends each channel on to a speaker. Keep it set to 5.1 in Windows' Sound settings.");
        rows.Children.Add(VirtualRow);
        foreach (var (role, title, help) in new[]
        {
            (SurroundRole.Front, "Front", "The TV or soundbar in front of you. A soundbar gets real 5.1 as Dolby Digital."),
            (SurroundRole.Left, "Left surround", "A speaker on your left. One pair can play both sides: choose it for left and right. None: it plays from the front."),
            (SurroundRole.Right, "Right surround", "A speaker on your right. One pair can play both sides: choose it for left and right. None: it plays from the front."),
        })
        {
            var row = Row(title, role == SurroundRole.Front ? "IconTv" : "IconSound", chevron: true, help);
            row.Click += (_, _) => Choose(role, title, help);
            _roles[role] = row;
            rows.Children.Add(row);
        }
        SyncRow = Row("Line them up", "IconHeadphones", chevron: true, "A metronome or a voice plays from every speaker; move each one until it sounds as one. Set how loud each one is too.");
        SyncRow.Click += (_, _) =>
        {
            if (Refuse()) return;
            _ctx.Push(new SurroundSyncPage(_ctx, new SurroundSyncModel(_vm, _ctx.Surround(), _ctx.Log)));
        };
        rows.Children.Add(SyncRow);
        rows.Children.Add(new CouchDivider(T.Space.M) { Margin = new Avalonia.Thickness(T.Space.M, T.Space.S) });
        var more = Row(MoreTitle, "IconSettings", chevron: true, "Lip sync, swapping a pair's sides, Dolby Digital, following the TV's volume, and the rest.");
        more.Click += (_, _) => _ctx.Push(MorePage(_ctx, _vm));
        rows.Children.Add(more);

        _vm.Changed += _ => Refresh();
        Content = EditorLayout.Wrap(Title, Help, Ui.Scroller(rows, horizontal: false), _note);
        Ui.KeepFocusInView(this);
        Refresh();
        _ctx.Log.Information("{Line:l}", $"surround setup: {_devices.Count} sound device(s); virtual {(SurroundGuide.Virtual(_vm.Settings, _devices)?.Name ?? "not found")}; "
            + $"missing: {SurroundGuide.Missing(_vm.Settings, _devices) ?? "nothing"}");
    }

    public CouchListRow VirtualRow { get; }
    public CouchListRow SyncRow { get; }
    public CouchToggleRow OnRow { get; }
    public CouchListRow RoleRow(SurroundRole role) => _roles[role];

    /// <summary>The words under the rows: the focused row's help, else what to do next.</summary>
    public string Note => _note.Text ?? "";

    private CouchListRow Row(string title, string icon, bool chevron, string help)
    {
        var row = new CouchListRow { Title = title, Icon = Ui.Icon(icon), ShowChevron = chevron };
        Watch(row, help);
        return row;
    }

    private void Watch(Control row, string? help)
    {
        row.GotFocus += (_, _) => { _focusHelp = help; ShowNote(); };
        row.LostFocus += (_, _) => { _focusHelp = null; ShowNote(); };
    }

    private void ShowNote()
    {
        string next = SurroundGuide.Next(_vm.Settings, _devices);
        _note.Text = _focusHelp is null ? next : _focusHelp;
    }

    // Says what is missing, with the error sound, when surround cannot go on yet.
    private bool Refuse()
    {
        string? missing = SurroundGuide.Missing(_vm.Settings, _devices);
        if (missing is null) return false;
        CouchSounds.Player.Play(Couch.Core.Design.UiSound.Error);
        _focusHelp = missing;
        ShowNote();
        _ctx.Log.Information("{Line:l}", $"surround setup: not yet: {missing}");
        return true;
    }

    private void Choose(SurroundRole role, string title, string help)
    {
        var choices = SurroundGuide.Choices(_vm.Settings, _devices, role);
        var names = SoundDeviceNames.ForList(choices);
        var options = new List<(string Value, string Label)>();
        if (role != SurroundRole.Front) options.Add(("", "None"));
        for (int i = 0; i < choices.Count; i++) options.Add((choices[i].Name, names[i]));
        if (options.Count == 0)
        {
            _focusHelp = "Windows lists no other sound devices now.";
            ShowNote();
            return;
        }
        string current = SurroundGuide.Chosen(_vm.Settings, _devices, role)?.Name ?? SurroundGuide.Set(_vm.Settings, role);
        _ctx.Push(new ChoicePage(_ctx, title, help, options, current, value =>
        {
            string? problem = _vm.SetText(SurroundGuide.SettingFor(role), value);
            _ctx.Log.Information("{Line:l}", problem is null
                ? $"surround setup: {role} = \"{value}\""
                : $"surround setup: {role} not saved: {problem}");
        }));
    }

    private void Refresh()
    {
        var s = _vm.Settings;
        VirtualRow.Value = SurroundGuide.Virtual(s, _devices) is null ? "Not installed" : s.SurroundVirtualDevice;
        foreach (var (role, row) in _roles)
            row.Value = role == SurroundRole.Front || SurroundGuide.Set(s, role).Length > 0 ? SurroundGuide.Describe(s, _devices, role) : "None";
        SyncRow.Value = string.Join(", ", SurroundAuto.ParseDelays(s.SurroundDelays)) + " ms";
        OnRow.IsOn = s.SurroundAuto;
        ShowNote();
    }

    /// <summary>The settings the guided page sets itself; the rest are under its "More surround settings".</summary>
    private static readonly string[] OnGuide =
    [
        nameof(CouchSettings.SurroundFront), nameof(CouchSettings.SurroundLeft), nameof(CouchSettings.SurroundRight),
        nameof(CouchSettings.SurroundDelays), nameof(CouchSettings.SurroundLevels),
    ];

    /// <summary>Where a surround setting is set, the cursor on its row (Find a setting).</summary>
    public static Control PageOf(SettingsContext ctx, SettingsViewModel vm, string name)
    {
        if (!OnGuide.Contains(name)) return MorePage(ctx, vm, name);
        var page = new SurroundSetupPage(ctx, vm);
        page.InitialFocus = name switch
        {
            nameof(CouchSettings.SurroundFront) => page._roles[SurroundRole.Front],
            nameof(CouchSettings.SurroundLeft) => page._roles[SurroundRole.Left],
            nameof(CouchSettings.SurroundRight) => page._roles[SurroundRole.Right],
            _ => page.SyncRow,
        };
        return page;
    }

    public Avalonia.Input.InputElement? InitialFocus { get; private set; }

    /// <summary>The rest of surround's settings, each as Settings shows it (without the "Surround:" in front).</summary>
    public static Control MorePage(SettingsContext ctx, SettingsViewModel vm, string? start = null)
    {
        var rows = new StackPanel { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
        var help = Ui.Text("", "body secondary");
        help.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var built = new Dictionary<string, Control>();
        foreach (var item in vm.SurroundItems().Where(i => !OnGuide.Contains(i.Name)))
        {
            var row = SettingRows.Build(item, vm, ctx);
            if (row is CouchListRow list) list.Title = Plain(item.Label);
            row.GotFocus += (_, _) => help.Text = item.Help;
            built[item.Name] = row;
            rows.Children.Add(row);
        }
        vm.Changed += name => { if (built.TryGetValue(name, out var row)) SettingRows.Update(row, vm.Item(name)); };
        var page = new StepperPage { InitialFocus = start is null ? null : built.GetValueOrDefault(start), Content = EditorLayout.Wrap(MoreTitle, "Most people never need to change these.", Ui.Scroller(rows, horizontal: false), help) };
        Ui.KeepFocusInView(page);
        return page;
    }

    /// <summary>A focused stepper owns Left and Right; a plain control never hands them on.</summary>
    private sealed class StepperPage : UserControl, Couch.Shell.Input.INavActionHandler, IInitialFocus
    {
        public Avalonia.Input.InputElement? InitialFocus { get; init; }

        public bool HandleAction(Couch.Shell.Input.NavAction action) => Couch.Shell.Host.FocusController.Focused(this) is Couch.Shell.Input.INavActionHandler control && control.HandleAction(action);
    }

    /// <summary>"Surround: lip sync" reads "Lip sync" on surround's own page.</summary>
    public static string Plain(string label)
    {
        const string prefix = "Surround: ";
        if (!label.StartsWith(prefix, StringComparison.Ordinal)) return label;
        string rest = label[prefix.Length..];
        return rest.Length == 0 ? label : char.ToUpperInvariant(rest[0]) + rest[1..];
    }
}
