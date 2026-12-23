using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Couch.Core.Input;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// Chooses controller buttons for a setting (SettingInfo.IsPadCombo): press them together and let
/// go, or pick one of the usual ones. With no press for <see cref="Patience"/> it stops listening,
/// so nobody is ever stuck in it.
/// </summary>
public sealed class PadComboPage : UserControl, Couch.Shell.Host.IInitialFocus, Couch.Shell.Host.IInkFoot
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);

    public const string RecordTitle = "Press your own buttons", ListeningTitle = "Hold the buttons together, then let go";

    private readonly SettingsContext _ctx;
    private readonly SettingsViewModel _vm;
    private readonly string _name;
    private readonly PadComboRecorder _recorder = new();
    private readonly DispatcherTimer _patience = new() { Interval = Patience };
    private readonly CouchListRow _record = new() { Title = RecordTitle, Icon = Ui.Icon("IconBlank") };
    private readonly List<(CouchListRow Row, string Value)> _choices = [];

    public PadComboPage(SettingsContext ctx, SettingsViewModel vm, string name)
    {
        (_ctx, _vm, _name) = (ctx, vm, name);
        var item = vm.Item(name);
        var rows = new QuietRows();
        _record.Click += (_, _) => Listen();
        rows.Children.Add(_record);
        Add(rows, "View and Menu", "View+Menu");
        Add(rows, "The Xbox button (PS, Home)", "Xbox");
        if (item.Setting.Info.EmptyText.Length > 0) Add(rows, item.Setting.Info.EmptyText, "");
        Content = EditorLayout.Wrap(item.Label, item.Help, Ui.Scroller(rows, horizontal: false));
        Ui.KeepFocusInView(this);
        _patience.Tick += (_, _) => { Stop(); Say("No buttons were pressed.", ToastKind.Info); };
        DetachedFromVisualTree += (_, _) => Stop();
        Show();
    }

    public InputElement? InitialFocus => _record;

    private void Add(QuietRows rows, string title, string value)
    {
        var row = new CouchListRow { Title = title, Tag = value };
        row.Click += (_, _) => Save(value);
        _choices.Add((row, value));
        rows.Children.Add(row);
    }

    /// <summary>The tick is on what is set now; buttons of one's own stand on the first row.</summary>
    private void Show()
    {
        var item = _vm.Item(_name);
        var now = PadCombo.ButtonsOf((string)item.Value!);
        bool usual = false;
        foreach (var (row, value) in _choices)
        {
            bool on = PadCombo.ButtonsOf(value) == now;
            usual |= on;
            row.Icon = Ui.Icon(on ? "IconCheck" : "IconBlank");
        }
        _record.Title = RecordTitle;
        _record.Icon = Ui.Icon(usual ? "IconBlank" : "IconCheck");
        _record.Value = usual ? "" : item.ValueText;
    }

    private void Listen()
    {
        _recorder.Again();
        _record.Title = ListeningTitle;
        _record.Value = "";
        _patience.Start();
        PadCapture.Start(this, Heard);
    }

    /// <summary>One reading while it listens (tests call it themselves).</summary>
    public void Heard(GamepadState state)
    {
        var before = _recorder.Held;
        bool done = _recorder.Update(state);
        if (_recorder.Held != before)
        {
            _record.Value = PadCombo.Show(_recorder.Held);
            _patience.Stop();
            _patience.Start();
        }
        if (!done) return;
        Stop();
        if (PadCombo.Check(_recorder.Held) is { } problem) Say(problem, ToastKind.Error);
        else Save(new PadCombo(_recorder.Held).ToString());
    }

    private void Save(string value)
    {
        string? problem = _vm.SetText(_name, value);
        Show();
        if (problem is not null) Say(problem, ToastKind.Error);
    }

    private void Stop()
    {
        _patience.Stop();
        if (ReferenceEquals(PadCapture.Page, this)) PadCapture.End();
        Show();
    }

    private void Say(string text, ToastKind kind) => _ctx.Toast?.Invoke(text, kind);
}
