using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Couch.Core.Audio;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>One sound device on the "Sound to a receiver" page.</summary>
public sealed record PassthroughDeviceRow(string Id, string Name, string Value, bool IsTv, bool Connected, bool InUse);

/// <summary>
/// "Sound to a receiver" without Avalonia: Windows' sound
/// devices, read only (setup's probe), each with the formats sent to it as they are; devices set
/// before but not connected now stay listed so they can be switched off. Every change goes
/// through the settings view model, so it is validated and saved at once like any setting.
/// </summary>
public sealed class PassthroughDevicesModel(SettingsViewModel vm, IReadOnlyList<AudioDevice> devices, string? inUseId)
{
    public const string Setting = nameof(CouchSettings.AudioPassthroughDevices);

    /// <summary>The words on a device's row when nothing goes to it as it is.</summary>
    public const string OffText = "Off";

    /// <summary>The name for a device set before that Windows does not list now.</summary>
    public const string NotConnectedName = "A device not connected now";

    /// <summary>A device's own page: what it is for.</summary>
    public const string FormatsHelp = "Turn on each format your receiver decodes. The others are decoded by this PC. TrueHD and DTS-HD hold the sound device while a film plays.";

    /// <summary>Said under the TV's own device: its speakers decode nothing themselves.</summary>
    public const string TvNote = "The TV's own sound. Leave it off unless a receiver or soundbar is connected to the TV.";

    private string[] Entries => (string[])vm.Item(Setting).Value!;

    public string TvDeviceName => vm.Settings.CouchAudioDevice;

    public IReadOnlyList<PassthroughDeviceRow> Rows()
    {
        var entries = Entries;
        var rows = devices
            .Select(d => Row(d.Id, Couch.Core.Setup.SwitchPreview.DeviceName(d.Name), d.Name, entries, connected: true))
            .ToList();
        foreach (var set in PassthroughDevices.Parse(entries).Where(e => !devices.Any(d => string.Equals(d.Id, e.EndpointId, StringComparison.OrdinalIgnoreCase))))
            rows.Add(Row(set.EndpointId, NotConnectedName, "", entries, connected: false));
        return rows;
    }

    private PassthroughDeviceRow Row(string id, string shown, string windowsName, string[] entries, bool connected)
    {
        var codecs = PassthroughDevices.For(entries, id).Codecs;
        bool tv = connected && PassthroughRules.IsTvSpeakers(new SoundOutput(id, windowsName), TvDeviceName);
        return new PassthroughDeviceRow(id, shown, Summary(codecs), tv, connected, string.Equals(id, inUseId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"Off", the one format's name, or "3 formats".</summary>
    public static string Summary(IReadOnlyList<PassthroughCodec> codecs) => codecs.Count switch
    {
        0 => OffText,
        1 => PassthroughCodecs.Label(codecs[0]),
        _ => Couch.Core.Support.PlainWords.Count(codecs.Count, "format", "formats"),
    };

    public bool IsOn(string id, PassthroughCodec codec) => PassthroughDevices.For(Entries, id).Codecs.Contains(codec);

    /// <summary>One format of one device on or off; saved at once. Returns why it was not saved, or null.</summary>
    public string? Toggle(string id, PassthroughCodec codec)
    {
        // The format goes the way this screen shows, whatever else the file has now.
        bool on = !IsOn(id, codec);
        return vm.EditList(Setting, list => PassthroughDevices.For(list, id).Codecs.Contains(codec) == on ? list : PassthroughDevices.Toggle(list, id, codec));
    }
}

/// <summary>"Sound to a receiver": one row per sound device; A opens the device's formats.</summary>
public sealed class PassthroughDevicesPage : UserControl, Couch.Shell.Host.IInkFoot
{
    private readonly SettingsContext _ctx;
    private readonly PassthroughDevicesModel _model;
    private readonly StackPanel _rows = new() { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };

    public PassthroughDevicesPage(SettingsContext ctx, SettingsViewModel vm, PassthroughDevicesModel model)
    {
        _ctx = ctx;
        _model = model;
        var item = vm.Item(PassthroughDevicesModel.Setting);
        vm.Changed += n => { if (n == PassthroughDevicesModel.Setting) Refresh(); };
        Content = EditorLayout.Wrap(item.Label, item.Help, Ui.Scroller(_rows, horizontal: false));
        Ui.KeepFocusInView(this);
        Build();
    }

    public PassthroughDevicesModel Model => _model;

    /// <summary>The rows by device ID (tests and screenshots).</summary>
    public IReadOnlyDictionary<string, CouchListRow> RowsById => _byId;

    private readonly Dictionary<string, CouchListRow> _byId = new(StringComparer.OrdinalIgnoreCase);

    private void Build()
    {
        _rows.Children.Clear();
        _byId.Clear();
        var rows = _model.Rows();
        foreach (var r in rows)
        {
            var row = new CouchListRow { Title = r.Name, Value = r.Value, Icon = Ui.Icon("IconSound"), ShowChevron = true, Tag = r.Id };
            row.Click += (_, _) => _ctx.Push(new PassthroughFormatsPage(_ctx, _model, r));
            _byId[r.Id] = row;
            _rows.Children.Add(row);
        }
        if (rows.Count == 0) _rows.Children.Add(Ui.Text("Windows lists no sound devices now.", "body tertiary"));
    }

    private void Refresh()
    {
        foreach (var r in _model.Rows())
            if (_byId.TryGetValue(r.Id, out var row)) row.Value = r.Value;
    }
}

/// <summary>One sound device's formats: a switch each, saved as it is pressed.</summary>
public sealed class PassthroughFormatsPage : UserControl, Couch.Shell.Host.IInkFoot
{
    public PassthroughFormatsPage(SettingsContext ctx, PassthroughDevicesModel model, PassthroughDeviceRow device)
    {
        var rows = new StackPanel { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
        foreach (var codec in PassthroughCodecs.All)
        {
            var toggle = new CouchToggleRow { Title = PassthroughCodecs.Label(codec), IsOn = model.IsOn(device.Id, codec), Tag = codec };
            toggle.Click += (_, _) =>
            {
                string? problem = model.Toggle(device.Id, codec);
                if (problem is not null) ctx.Log.Warning("{Line:l}", $"settings: sound to a receiver not saved: {problem}");
                toggle.IsOn = model.IsOn(device.Id, codec);
                ctx.Log.Information("{Line:l}", $"settings: sound to a receiver: {device.Name} ({device.Id}) {PassthroughCodecs.MpvName(codec)} {(toggle.IsOn ? "on" : "off")}");
            };
            Toggles.Add(toggle);
            rows.Children.Add(toggle);
        }
        string help = device.IsTv ? PassthroughDevicesModel.TvNote + " " + PassthroughDevicesModel.FormatsHelp : PassthroughDevicesModel.FormatsHelp;
        Content = EditorLayout.Wrap(device.Name, help, Ui.Scroller(rows, horizontal: false));
        Ui.KeepFocusInView(this);
    }

    /// <summary>The five format switches, in PassthroughCodecs.All's order.</summary>
    public List<CouchToggleRow> Toggles { get; } = [];
}
