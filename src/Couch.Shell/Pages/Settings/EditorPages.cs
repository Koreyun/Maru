using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>Pick one value from a list: the current one is ticked; pressing one picks it and goes
/// back.</summary>
public sealed class ChoicePage : UserControl, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    public ChoicePage(SettingsContext ctx, string title, string help, IReadOnlyList<(string Value, string Label)> options, string selected, Action<string> pick)
    {
        var rows = new StackPanel { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
        foreach (var (value, label) in options)
        {
            bool on = string.Equals(value, selected, StringComparison.OrdinalIgnoreCase);
            var row = new CouchListRow { Title = label, Icon = Ui.Icon(on ? "IconCheck" : "IconBlank"), Tag = value };
            row.Click += (_, _) => { pick(value); ctx.Pop(); };
            rows.Children.Add(row);
            if (on) Selected = row;
        }
        Content = EditorLayout.Wrap(title, help, Ui.Scroller(rows, horizontal: false));
        Ui.KeepFocusInView(this);
    }

    /// <summary>The ticked row (screenshots put the focus look on it).</summary>
    public CouchListRow? Selected { get; }

    /// <summary>Focus starts on the choice in use, so a press of A by itself changes nothing.</summary>
    public InputElement? InitialFocus => Selected;
}

/// <summary>
/// Edit one line of text with the on-screen keyboard (Controls/Keyboard). Done hands the text
/// to <c>apply</c>, which returns a reason it cannot be used, or null; with a reason the
/// keyboard opens again with the reason above it. B leaves the value as it was.
/// </summary>
public static class TextEntry
{
    /// <summary>Room for the longest a setting may be (SettingValidation.MaxLength, a command) and for any key; each setting's own limit is checked on Done.</summary>
    public const int MaxLength = 500;

    public static async void Ask(SettingsContext ctx, string title, string value, Func<string, string?> apply, string? placeholder = null)
    {
        string heading = title;
        string current = value;
        while (true)
        {
            var page = new KeyboardPage(heading, current, placeholder, autoCapitalize: false, maxLength: MaxLength, goBack: ctx.Pop);
            ctx.Push(page);
            Dispatcher.UIThread.Post(() => page.Keyboard.FocusKey(), DispatcherPriority.Loaded);
            string? text = await page.Result;
            if (text is null) return;
            string? problem = apply(text);
            if (problem is null) return;
            CouchSounds.Player.Play(Couch.Core.Design.UiSound.Error);
            heading = problem;
            current = text;
        }
    }
}

/// <summary>
/// A list setting: Add opens a text entry; A on an item (or X, Remove) asks "Remove …?" with
/// Cancel focused, then removes it. Nothing is removed by a press alone.
/// </summary>
public sealed class ListEditPage : UserControl, Couch.Shell.Host.IOptionsSource, Couch.Shell.Host.IInkFoot
{
    private readonly SettingsContext _ctx;
    private readonly SettingsViewModel _vm;
    private readonly string _name;
    private readonly StackPanel _rows = new() { Spacing = T.Space.S, Margin = EditorLayout.RowsMargin };
    private string[] _built = [];

    public ListEditPage(SettingsContext ctx, SettingsViewModel vm, string name)
    {
        _ctx = ctx;
        _vm = vm;
        _name = name;
        var item = vm.Item(name);
        // Only while on screen: a handler added for good kept every list page ever opened alive
        // (and rebuilding) for as long as the settings page lived.
        AttachedToVisualTree += (_, _) =>
        {
            _vm.Changed -= OnChanged;
            _vm.Changed += OnChanged;
            // Changed while off screen (another page edited the same list): shown as it is now.
            if (!((string[])_vm.Item(_name).Value!).SequenceEqual(_built)) Build();
        };
        DetachedFromVisualTree += (_, _) => _vm.Changed -= OnChanged;
        Content = EditorLayout.Wrap(item.Label, item.Help, Ui.Scroller(_rows, horizontal: false));
        Ui.KeepFocusInView(this);
        Build();
    }

    private void OnChanged(string name)
    {
        if (name == _name) Build();
    }

    private void Build()
    {
        var item = _vm.Item(_name);
        _rows.Children.Clear();
        var add = new CouchListRow { Title = "Add", Icon = Ui.Icon("IconPlus"), ShowChevron = true };
        add.Click += (_, _) => TextEntry.Ask(_ctx, "Add to " + item.Label.ToLowerInvariant(), "", text => _vm.AddToList(_name, text));
        _rows.Children.Add(add);
        var list = (string[])item.Value!;
        _built = [.. list];
        for (int i = 0; i < list.Length; i++)
        {
            int index = i;
            // Screens by name, folders and files by name and drive: the stored text stays in settings.json.
            string shown = item.Setting.Info.IsScreen ? Couch.Core.Displays.ScreenNames.For(list[i], _vm.ScreenNames) : item.Setting.Item(list[i]);
            var row = new CouchListRow { Title = shown, Icon = Ui.Icon("IconMinus"), Tag = index };
            Couch.Shell.Host.HintText.SetActivate(row, "Remove");
            row.Click += (_, _) => AskRemove(index, shown);
            _rows.Children.Add(row);
        }
        if (list.Length == 0) _rows.Children.Add(Ui.Text("Nothing in the list yet.", "body tertiary"));
    }

    /// <summary>X on an item: Remove (asked first, like A).</summary>
    public (string Title, System.Collections.Generic.IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) =>
        focused is CouchListRow { Tag: int index } row && row.Title is { } shown
            ? (shown, [new MenuChoice("Remove", "IconMinus", () => AskRemove(index, shown))])
            : null;

    private void AskRemove(int index, string shown)
    {
        // A folder by its name and drive, never its path: "Remove the Films folder on drive D?"
        var item = _vm.Item(_name);
        var list = (string[])item.Value!;
        string what = item.Setting.Info.IsPath && index < list.Length ? Couch.Core.Support.PlainWords.FolderPhrase(list[index]) : shown;
        _ctx.Confirm($"Remove {what}?", "It stays where it is; Maru only stops using it.", "Remove", () =>
        {
            _vm.RemoveFromList(_name, index);
            if (_rows.Children.Count > 0) ((Control)_rows.Children[Math.Min(index + 1, _rows.Children.Count - 1)]).Focus(NavigationMethod.Directional);
        });
    }
}
