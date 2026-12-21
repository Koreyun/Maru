using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// "Online artwork and details": a row per key showing it masked and where it comes from;
/// pressing the row types a new key with the on-screen keyboard; Clear and Test sit beside it.
/// Steam's store needs no key; these are optional extras.
/// </summary>
public sealed class ApiKeysPage : UserControl, Couch.Shell.Host.IInkFoot
{
    /// <summary>
    /// The page's title, the one name for it wherever words send people here (Settings'
    /// "Online artwork" button opens it; the subtitle search and Identify point to it).
    /// </summary>
    public const string Title = "Online artwork and details";

    public const string Help =
        "Optional keys for more artwork and details, and for Find subtitles. Steam's store needs none. Kept encrypted for your Windows account, never in the settings file or the logs.";

    private readonly SettingsContext _ctx;
    private readonly ApiKeysViewModel _vm;
    // One key's row and its Clear and Test sit S apart; keys sit M apart. Every key fits under the
    // header at standard text with one key set.
    private readonly StackPanel _rows = new() { Spacing = T.Space.M, Margin = EditorLayout.RowsMargin };
    private readonly Dictionary<string, CouchListRow> _keyRows = new();
    private readonly Dictionary<string, Control> _keyButtons = new();
    private readonly PageToast _toast = new();

    public ApiKeysPage(SettingsContext ctx, ApiKeysViewModel vm)
    {
        _ctx = ctx;
        _vm = vm;
        foreach (var row in vm.Rows) _rows.Children.Add(Build(row));
        Content = Couch.Shell.Host.ScreenCanvas.Wrap(new Panel { Children = { EditorLayout.Layout(Title, Help, Ui.Scroller(_rows, horizontal: false)), _toast.View } });
        Ui.KeepFocusInView(this);
    }

    public ApiKeysViewModel ViewModel => _vm;

    /// <summary>The row of a key, by its configuration name (for tests).</summary>
    public CouchListRow KeyRow(string name) => _keyRows[name];

    private Control Build(ApiKeyRow row)
    {
        // The masked key and where it is kept say two things: under the title, never cut at half the row.
        var list = new CouchListRow { Title = row.Label, Value = Value(row), Icon = Ui.Icon("IconSettings"), ShowChevron = true, ValueBelow = true, Tag = row.Name };
        list.Click += (_, _) => TextEntry.Ask(_ctx, row.Label, "", text =>
        {
            string? problem = _vm.Enter(row.Name, text);
            if (problem is null) Refresh(row.Name, "Saved.");
            return problem;
        }, placeholder: "Paste or type the key");
        _keyRows[row.Name] = list;
        var clear = new CouchButton { Content = "Clear" };
        clear.Click += (_, _) =>
        {
            if (_vm.Clear(row.Name)) Refresh(row.Name, "Removed from this PC.");
            else Refresh(row.Name, "It could not be removed. Try again in a moment.", ToastKind.Error);
            // The buttons go with the key; the cursor stays on its row.
            list.Focus(Avalonia.Input.NavigationMethod.Directional);
        };
        var test = new CouchButton { Content = "Test" };
        bool testing = false;
        test.Click += async (_, _) =>
        {
            if (testing) return; // never switched off: the cursor is on it
            testing = true;
            _toast.Show("Asking " + row.Label.Split(' ')[0] + "…");
            var (ok, message) = await _vm.TestAsync(row.Name);
            _toast.Show(message, ok ? ToastKind.Success : ToastKind.Error);
            testing = false;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { clear, test } };
        // Clear and Test only mean something once there is a key.
        buttons.IsVisible = IsSet(row);
        _keyButtons[row.Name] = buttons;
        return new StackPanel { Spacing = T.Space.S, Children = { list, buttons } };
    }

    private static bool IsSet(ApiKeyRow row) => row.Origin != "not set";

    private static string Value(ApiKeyRow row) => IsSet(row) ? row.Masked + " · " + row.Origin : row.Masked;

    private void Refresh(string name, string message, ToastKind kind = ToastKind.Success)
    {
        if (_keyRows.TryGetValue(name, out var list)) list.Value = Value(_vm.Row(name));
        if (_keyButtons.TryGetValue(name, out var buttons)) buttons.IsVisible = IsSet(_vm.Row(name));
        _toast.Show(message, kind);
    }
}
