using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>The control for each kind of setting, all from the design system.</summary>
internal static class SettingRows
{
    /// <summary>A page's row: a setting's own control, or a section's row that opens its page.</summary>
    public static Control Build(SettingPageRow row, SettingsViewModel vm, SettingsContext ctx) =>
        row.Setting is { } d ? Build(vm.Item(d.Name), vm, ctx) : Section(row.Section!, vm, ctx);

    private static CouchListRow Section(SettingSection section, SettingsViewModel vm, SettingsContext ctx)
    {
        var row = new CouchListRow { Title = section.Title, Value = Short(section.Value(vm.Settings)), ShowChevron = true, Tag = SettingSections.RowKey(section), MaxWidth = double.PositiveInfinity };
        HintText.SetActivate(row, "Open");
        row.Click += (_, _) => ctx.Push(MoreSettingsPage.ForSection(ctx, vm, section));
        return row;
    }

    /// <summary>What a row's help line says.</summary>
    public static string Help(SettingPageRow row, SettingsViewModel vm) => row.Setting is { } d ? vm.Item(d.Name).FullHelp : row.Section!.Help;

    /// <summary>Shows the rows' saved values again after <paramref name="changed"/> changed (null: all of them).</summary>
    public static void Refresh(IReadOnlyDictionary<string, Control> rows, SettingsViewModel vm, string? changed = null)
    {
        foreach (var (key, control) in rows)
        {
            if (key.StartsWith("section:", StringComparison.Ordinal))
                ((CouchListRow)control).Value = Short(SettingSections.Get(key["section:".Length..]).Value(vm.Settings));
            else if (changed is null || key == changed) Update(control, vm.Item(key));
        }
    }

    /// <summary>A setting Find a setting found that is on a page of its own making: a row that shows its value and goes there.</summary>
    public static Control Link(SettingItem item, Action open)
    {
        var row = new CouchListRow { Title = item.Label, Value = Short(item.ValueText), ShowChevron = true, Tag = item.Name, MaxWidth = double.PositiveInfinity };
        HintText.SetActivate(row, "Open");
        row.Click += (_, _) => open();
        return row;
    }

    public static Control Build(SettingItem item, SettingsViewModel vm, SettingsContext ctx)
    {
        Control row;
        switch (item.Kind)
        {
            // Surround from several speakers: one row that opens its own guided page.
            case SettingKind.Toggle when item.Name == nameof(CouchSettings.SurroundAuto):
            {
                var entry = new CouchListRow { Title = item.Label, Value = (bool)item.Value! ? "On" : "Off", ShowChevron = true };
                entry.Click += (_, _) => ctx.Push(new SurroundSetupPage(ctx, vm));
                row = entry;
                break;
            }
            case SettingKind.Toggle:
            {
                var toggle = new CouchToggleRow { Title = item.Label, IsOn = (bool)item.Value! };
                toggle.Click += (_, _) => vm.Toggle(item.Name);
                row = toggle;
                break;
            }
            case SettingKind.Number:
            {
                var d = item.Setting;
                var stepper = new CouchStepperRow
                {
                    Title = item.Label,
                    Formatter = n => d.Format(n),
                    Minimum = d.Info.Min,
                    Maximum = d.Info.Max,
                    Step = d.Info.Step,
                };
                stepper.Number = (int)item.Value!;
                stepper.NumberChanged += n => vm.SetNumber(item.Name, n);
                row = stepper;
                break;
            }
            default:
            {
                var r = new CouchListRow { Title = item.Label, Value = Short(item.ValueText), ShowChevron = true };
                r.Click += (_, _) =>
                {
                    var now = vm.Item(item.Name);
                    // Surround's delays and volumes: set by ear on the Speaker sync page, never typed.
                    if (now.Setting.Info.IsSurroundSync) ctx.Push(new SurroundSyncPage(ctx, new SurroundSyncModel(vm, ctx.Surround(), ctx.Log)));
                    else if (now.Setting.Info.IsPadCombo) ctx.Push(new PadComboPage(ctx, vm, item.Name));
                    else if (now.Kind == SettingKind.Text) TextEntry.Ask(ctx, now.Label, (string)now.Value!, text => vm.SetText(item.Name, text));
                    else ctx.Push(EditorFor(now, vm, ctx));
                };
                row = r;
                break;
            }
        }
        row.Tag = item.Name;
        // Settings rows fill their column to the safe area's right edge (one right edge for every
        // value on the page), wider than a row's usual RowMaxWidth.
        row.MaxWidth = double.PositiveInfinity;
        return row;
    }

    public static void Update(Control row, SettingItem item)
    {
        switch (row)
        {
            case CouchToggleRow t: t.IsOn = (bool)item.Value!; break;
            case CouchListRow e when item.Name == nameof(CouchSettings.SurroundAuto): e.Value = (bool)item.Value! ? "On" : "Off"; break;
            case CouchStepperRow s: s.Number = (int)item.Value!; break;
            case CouchListRow r: r.Value = Short(item.ValueText); break;
        }
    }

    /// <summary>The page that edits a choice, text or list setting.</summary>
    public static Control EditorFor(SettingItem item, SettingsViewModel vm, SettingsContext ctx) => item.Kind switch
    {
        SettingKind.Choice => new ChoicePage(ctx, item.Label, item.Help,
            item.Setting.Choices.Select(c => (c.Value, c.Label)).ToArray(), (string)item.Value!,
            v => vm.SetChoice(item.Name, v)),
        // Sound to a receiver: Windows' sound devices (read only) with a switch per format, never their IDs.
        SettingKind.List when item.Setting.Info.IsPassthroughDevices => PassthroughPage(ctx, vm),
        SettingKind.List => new ListEditPage(ctx, vm, item.Name),
        _ => throw new ArgumentException("no editor page for " + item.Kind),
    };

    private static PassthroughDevicesPage PassthroughPage(SettingsContext ctx, SettingsViewModel vm)
    {
        var probe = ctx.Probe();
        return new PassthroughDevicesPage(ctx, vm, new PassthroughDevicesModel(vm, probe.PlaybackDevices(), probe.DefaultPlaybackId()));
    }

    /// <summary>Long values (paths, commands) are shortened on the row; the editor shows them whole.</summary>
    public static string Short(string text)
    {
        const int max = 34;
        return text.Length <= max ? text : "…" + text[^(max - 1)..];
    }
}

/// <summary>The frame of an editor page: what is being edited, a line of help, then the controls.</summary>
internal static class EditorLayout
{
    public static Control Wrap(string title, string help, Control body, Control? extra = null) =>
        ScreenCanvas.Wrap(Layout(title, help, body, extra, floor: body is ScrollViewer { Content: QuietRows }));

    /// <summary>
    /// The same layout before it is put on the screen canvas (to lay a toast over it). The header
    /// sits on the safe area's corner like every page's; the body (a scroller whose rows have
    /// <see cref="RowsMargin"/> for the lift) fills the height left and scrolls, its negative
    /// margin keeping the rows in line with the title.
    /// </summary>
    /// <param name="floor">The settings screen's floor under the rows, <paramref name="extra"/> (the focused row's help) on it.</param>
    public static Control Layout(string title, string help, Control body, Control? extra = null, bool floor = false)
    {
        var column = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            RowSpacing = T.Space.Xl,
            Width = T.Size.RowMaxWidth,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        };
        var header = Ui.PageHeader(title, help);
        // The name may run past the rows' column: Larger text cut "Surround from several speakers" there.
        header.Children[0].Margin = new Thickness(0, 0, T.Size.RowMaxWidth + 2 * T.SafeArea.Horizontal - T.ReferenceWidth, 0);
        column.Children.Add(header);
        // Rows without boxes stand with their words under the title, and their focus fill past them.
        body.Margin = body is ScrollViewer { Content: QuietRows } ? new Thickness(-T.Space.Xxl, -T.Space.L) : new Thickness(-T.Space.L);
        if (body is ScrollViewer list)
        {
            Design.ScrollEdgeFade.Attach(list);
            Host.FocusScroller.FollowResize(list);
        }
        else PageParts.FadeTopEdge(body);
        Grid.SetRow(body, 1);
        column.Children.Add(body);
        if (floor)
        {
            column.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, 0, T.ReferenceHeight - FloorY);
            var lamp = new FloorLight(T.Floor.SettingsLampWidth, T.Floor.SettingsLampHeight) { Opacity = T.Floor.SettingsLamp };
            lamp.Margin = new Thickness(T.SafeArea.Horizontal - T.Floor.LampReach / 2, FloorY - lamp.Wall, 0, 0);
            var page = new Panel { Children = { lamp, new FloorLine { Margin = new Thickness(0, FloorY, 0, 0) }, column } };
            if (extra is null) return page;
            extra.Margin = new Thickness(T.SafeArea.Horizontal, FloorY + T.Floor.SettingsHelpGap, T.SafeArea.Horizontal, 0);
            extra.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            extra.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            extra.MaxWidth = T.ReferenceWidth - T.Floor.SettingsColumnX - T.SafeArea.Horizontal;
            page.Children.Add(extra);
            return page;
        }
        if (extra is not null)
        {
            Grid.SetRow(extra, 2);
            column.Children.Add(extra);
        }
        return new Border { Padding = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints"), Child = column };
    }

    /// <summary>The floor: bigger words raise it, so two lines of help still end above the button hints.</summary>
    public static double FloorY => T.Floor.SettingsLineY - 2 * T.Type.Body.LineHeight * (Design.ShellAccessibility.Current.TextScale - 1);

    /// <summary>Room around an editor's rows, inside its scroller, for the focus lift and its shadow.</summary>
    public static Thickness RowsMargin => new(T.Space.L);
}
