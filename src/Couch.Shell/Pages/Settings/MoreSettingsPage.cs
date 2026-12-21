using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// A list of settings on a page of its own: a section ("Subtitles"), a settings page's "More
/// options", the Tester page, and the Updates page. Each row is the same as on the settings
/// screen (SettingRows); a switch that brings rows in or takes them away (a mouse mode's tuning
/// under its shortcut) redraws the list, the cursor kept where it was. Back returns to the row it
/// was opened from (NavigationFrame).
/// </summary>
public class MoreSettingsPage : UserControl, Couch.Shell.Input.INavActionHandler, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    private readonly SettingsViewModel _vm;
    private readonly Func<IReadOnlyList<SettingPageRow>> _read;
    private readonly Func<IReadOnlyList<Control>>? _after;
    private readonly string? _start;
    private readonly StackPanel _rows = new() { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
    private readonly TextBlock _help = Ui.Text("", "body secondary");
    private readonly Dictionary<string, Control> _built = new(StringComparer.Ordinal);

    /// <param name="rows">The rows to show, read again whenever a setting changes.</param>
    /// <param name="after">Controls under the rows (Updates' check and install), made again with them.</param>
    /// <param name="start">The setting the cursor starts on (Find a setting); null: the first row.</param>
    public MoreSettingsPage(SettingsContext ctx, SettingsViewModel vm, string title, string help, Func<IReadOnlyList<SettingPageRow>> rows,
        Func<IReadOnlyList<Control>>? after = null, string? start = null)
    {
        Context = ctx;
        _vm = vm;
        _read = rows;
        _after = after;
        _start = start;
        Title = title;
        _help.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _help.MinHeight = T.Type.Body.LineHeight * 2 * Design.ShellAccessibility.Current.TextScale;
        Build();
        Content = new Panel { Children = { EditorLayout.Wrap(title, help, Ui.Scroller(_rows, horizontal: false), _help), Toast.View } };
        Ui.KeepFocusInView(this);
    }

    /// <summary>A section's page, the cursor on <paramref name="start"/> when it is given.</summary>
    public static MoreSettingsPage ForSection(SettingsContext ctx, SettingsViewModel vm, SettingSection section, string? start = null) =>
        section.Key == "PhoneRemote" ? new PhoneRemotePage(ctx, vm, section, start)
            : new MoreSettingsPage(ctx, vm, section.Title, section.Help, () => SectionRows(vm, section), start: start);

    private protected static IReadOnlyList<SettingPageRow> SectionRows(SettingsViewModel vm, SettingSection section) => AsRows(vm.SectionItems(section));

    /// <summary>Settings as rows.</summary>
    public static IReadOnlyList<SettingPageRow> AsRows(IEnumerable<SettingItem> items) => [.. items.Select(i => new SettingPageRow(i.Setting, null))];

    public string Title { get; }

    public InputElement? InitialFocus => _start is null ? null : RowFor(_start);

    /// <summary>The rows' keys, in order: settings' names and "section:…" (tests).</summary>
    public IReadOnlyList<string> Names => [.. _built.Keys];

    /// <summary>The row for a setting, or null when it is not shown now.</summary>
    public Control? RowFor(string name) => _built.GetValueOrDefault(name);

    private protected SettingsContext Context { get; }

    private protected PageToast Toast { get; } = new();

    private protected void SetHelp(string help) => _help.Text = help;

    /// <summary>Controls of the page's own under a setting's row, made again with the rows; null: none.</summary>
    private protected virtual Control? Under(string name) => null;

    private void Build()
    {
        _rows.Children.Clear();
        _built.Clear();
        foreach (var r in _read())
        {
            var row = SettingRows.Build(r, _vm, Context);
            string place = r.Setting is { Tier: SettingTier.Tester } d ? SettingsCatalog.GroupLabel(d.Group) + " · " : "";
            row.GotFocus += (_, _) => _help.Text = place + SettingRows.Help(r, _vm);
            _built[r.Key] = row;
            _rows.Children.Add(row);
            if (Under(r.Key) is { } under) _rows.Children.Add(under);
        }
        if (_after is not null) foreach (var c in _after()) _rows.Children.Add(c);
        if (_built.Count == 0 && _after is null) _rows.Children.Add(Ui.Text("Nothing here applies to this PC now.", "body secondary"));
    }

    /// <summary>The rows made again, the cursor kept on the one it was on.</summary>
    private protected void Rebuild(string? at = null)
    {
        var kept = KeptFocus.Of(this) ?? KeptFocus.At(this, at);
        Build();
        kept?.BackSoon(this);
    }

    private bool RowsChanged => !_read().Select(r => r.Key).SequenceEqual(_built.Keys);

    private void OnChanged(string name)
    {
        if (RowsChanged) Rebuild(name);
        else SettingRows.Refresh(_built, _vm, name);
        // The settings page under this one says it in the shell's toast when there is one.
        if (_vm.LastSaveFailed && Context.Toast is null) Toast.Show(_vm.Status, ToastKind.Error);
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.Changed += OnChanged;
        // Back from an editor (a choice, a list) or a section: what it saved, and any rows it brought in.
        if (RowsChanged) Build();
        else SettingRows.Refresh(_built, _vm);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _vm.Changed -= OnChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>A focused stepper owns Left and Right.</summary>
    public bool HandleAction(Couch.Shell.Input.NavAction action) =>
        FocusController.Focused(this) is Couch.Shell.Input.INavActionHandler control && control.HandleAction(action);
}
