using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Couch.Core.Install;
using Couch.Core.Logging;
using Couch.Shell.Pages.Settings;
using Serilog;
using T = Couch.Core.Design.DesignTokens;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>What the desk's settings window needs from outside it, so it can also be drawn offscreen
/// (screenshots) and tested.</summary>
public sealed class DeskContext
{
    public required ISettingsStore Store { get; init; }

    /// <summary>The screens' names by short ID, so a screen setting says which screen it is.</summary>
    public IReadOnlyDictionary<string, string>? ScreenNames { get; init; }

    /// <summary>The running version (About, Updates).</summary>
    public string Version { get; init; } = "";

    /// <summary>Whether a lookup's key is set on this PC (About's Privacy part), never the key
    /// itself.</summary>
    public Func<string, bool> HasKey { get; init; } = _ => false;

    /// <summary>Runs an update step through maru-agent (AgentUpdates.Run). The default answers
    /// "off".</summary>
    public Func<UpdateStep, Task<UpdateReport>> Updates { get; init; } =
        _ => Task.FromResult(new UpdateReport(UpdateState.Off, "", null, "Updates are off: no update source is set."));

    /// <summary>Closes the window once an update is being applied (the updater opens it again on the
    /// new version).</summary>
    public Action CloseForUpdate { get; init; } = () => { };

    /// <summary>Opens the folder with Maru's logs (About).</summary>
    public Action OpenLogs { get; init; } = () => { };

    /// <summary>Opens a new report on Maru's GitHub page in the browser (About; ProblemReport).</summary>
    public Action ReportProblem { get; init; } = () => { };

    /// <summary>Whether this PC is set up (Couch.Core.Setup.FirstRun). Null: set up (screenshots,
    /// tests).</summary>
    public Couch.Core.Setup.FirstRunCheck? Setup { get; init; }

    /// <summary>Start with Windows for the installed Maru; null leaves the switch out.</summary>
    public Couch.Core.Install.Autostart? Autostart { get; init; }

    /// <summary>Opens setup in its own window on the desk (Maru.exe --setup).</summary>
    public Action OpenSetup { get; init; } = () => { };

    public ILogger Log { get; init; } = Serilog.Core.Logger.None;

    /// <summary>The library for the Your games section (P4); null leaves the section out.</summary>
    public DeskGamesModel? Games { get; init; }

    /// <summary>The web apps for the Web apps section; null leaves the section out.</summary>
    public DeskWebAppsModel? WebApps { get; init; }

    /// <summary>
    /// Windows' Credential Manager and its network side, for the Network shares section;
    /// null leaves the section out.
    /// </summary>
    public (Couch.Core.Shares.ICredentialVault Vault, Couch.Core.Shares.INetworkShares Network)? Shares { get; init; }

    /// <summary>The key store, for the Steam library section's Web API key; null leaves the section
    /// out.</summary>
    public Couch.Core.Secrets.IApiKeys? Keys { get; init; }

    /// <summary>profiles.json and the PIN, for the Profiles section; null leaves the section out.</summary>
    public DeskProfilesModel? Profiles { get; init; }
}

/// <summary>
/// The desk's settings window's content: the sections on the left (every settings group, then
/// Updates and About), the chosen section's settings on the right, one row each with a desktop
/// control (switch, number box, dropdown, text box with Browse…, list with Add and Remove), its
/// help, "Restart needed" where it applies, and the reason when a value was not saved. Built
/// from DeskSettingsModel, so every setting of the catalog is here. Sized with the desk scale
/// of the tokens (Design/DeskResources).
/// </summary>
public sealed partial class DeskSettingsView : UserControl
{
    private readonly DeskContext _ctx;
    private readonly DeskSettingsModel _model;
    private readonly ListBox _sections = new();
    private readonly TextBlock _heading = Text("", "subtitle");
    private readonly TextBlock _help = Wrapped("", "body secondary");
    private readonly StackPanel _rows = new() { Spacing = D.Gap.M };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status = Text("", "caption secondary");
    private readonly Dictionary<string, Action> _refresh = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _summaries = new();
    private DeskSection? _shown;

    public DeskSettingsView(DeskContext ctx) : this(ctx, new DeskSettingsModel(ctx.Store, ctx.ScreenNames, ctx.Setup, games: ctx.Games is not null, webApps: ctx.WebApps is not null, shares: ctx.Shares is not null, steam: ctx.Keys is not null, profiles: ctx.Profiles is not null)) { }

    public DeskSettingsView(DeskContext ctx, DeskSettingsModel model)
    {
        _ctx = ctx;
        _model = model;
        Updates = new UpdatesModel(ctx.Updates, ctx.Version);
        Resources.MergedDictionaries.Add(new Design.DeskResources());
        _model.Changed += OnChanged;

        foreach (var s in _model.Sections)
        {
            var summary = Text(_model.Summary(s), "caption tertiary");
            _summaries[s.Key] = summary;
            var item = new ListBoxItem
            {
                Tag = s.Key,
                Padding = new Thickness(D.Gap.L, D.Gap.S),
                Content = new StackPanel { Spacing = D.Gap.Xxs, Children = { Text(s.Title, "body"), summary } },
            };
            _sections.Items.Add(item);
        }
        _sections.Background = Brushes.Transparent;
        _sections.SelectionChanged += (_, _) =>
        {
            if (_sections.SelectedItem is ListBoxItem { Tag: string key }) Show(key);
        };

        var title = Text(DeskSettingsModel.Title, "subtitle");
        var side = new DockPanel { Margin = new Thickness(0, D.Gap.Xl, 0, D.Gap.L) };
        var top = new StackPanel { Spacing = D.Gap.Xxs, Margin = new Thickness(D.Gap.L, 0, D.Gap.L, D.Gap.L), Children = { title, Text(DeskSettingsModel.Subtitle, "caption secondary") } };
        if (_model.Notice.Length > 0)
        {
            // A hand edit with values that are not allowed: said calmly, the details in the log.
            top.Children.Add(Wrapped(_model.Notice, "caption secondary"));
            ctx.Log.Information("{Line:l}", "settings window: " + _model.Notice);
            foreach (var w in _model.NoticeDetails) ctx.Log.Information("{Line:l}", "settings window: " + w);
        }
        DockPanel.SetDock(top, Dock.Top);
        side.Children.Add(top);
        side.Children.Add(new ScrollViewer { Content = _sections, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var sideColumn = new Border { Child = side };
        sideColumn.Bind(Border.BackgroundProperty, sideColumn.GetResourceObservable("BgRaised"));

        _scroll = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, D.Gap.L, 0),
        };
        var header = new StackPanel { Spacing = D.Gap.Xs, Children = { _heading, _help } };
        _help.MaxWidth = D.TextWidth;
        _help.HorizontalAlignment = HorizontalAlignment.Left;
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = D.Gap.L, Margin = new Thickness(D.Gap.Xxl, D.Gap.Xl, D.Gap.L, D.Gap.L) };
        right.Children.Add(header);
        Grid.SetRow(_scroll, 1);
        right.Children.Add(_scroll);
        Grid.SetRow(_status, 2);
        right.Children.Add(_status);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{D.SideColumnWidth},*") };
        body.Children.Add(sideColumn);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        Content = body;
        Bind(BackgroundProperty, this.GetResourceObservable("BgBase"));
        Select(_model.Sections[0].Key);
    }

    public DeskSettingsModel Model => _model;

    /// <summary>The Tag of a list editor's items: a setting's own values (folders, names), shown as
    /// they are stored.</summary>
    public const string ValuesTag = "setting-values";

    /// <summary>What an empty folder list says (Films and shows' Media folders before any is added).</summary>
    public const string NoFoldersText = "No folders yet. Add folder… picks one.";

    /// <summary>What any other empty list says.</summary>
    public const string NothingAddedText = "Nothing added yet.";

    /// <summary>The Updates section's model (shared by every visit to the section).</summary>
    public UpdatesModel Updates { get; }

    /// <summary>The section on the right now.</summary>
    public string ShownSection => _shown?.Key ?? "";

    /// <summary>Shows a section (by its key: a SettingGroup's name, "updates" or "about"), as if it
    /// were clicked.</summary>
    public void Select(string key)
    {
        var item = _sections.Items.OfType<ListBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, key, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        if (ReferenceEquals(_sections.SelectedItem, item)) Show(key);
        else _sections.SelectedItem = item;
    }

    /// <summary>Shows the section a setting is in, with its More options open when it is one of them.</summary>
    public void SelectSetting(string name)
    {
        var key = _model.SectionKeyFor(Couch.Core.Settings.SettingsCatalog.Get(name));
        if (_model.More(_model.Section(key)).Any(s => s.Name == name)) _moreOpen.Add(key);
        _shown = null;
        Select(key);
    }

    /// <summary>The tray's Check for updates: the Updates section, and a check at once.</summary>
    public Task CheckForUpdates()
    {
        Select(DeskSection.UpdatesKey);
        return Updates.Check();
    }

    /// <summary>settings.json changed outside this window (the TV's settings screen): read it again
    /// and redraw.</summary>
    public void Reload()
    {
        _model.Reload();
        if (_shown is { } s) { _shown = null; Show(s.Key); }
        foreach (var sec in _model.Sections) _summaries[sec.Key].Text = _model.Summary(sec);
    }

    private void Show(string key)
    {
        var section = _model.Section(key);
        if (_shown?.Key == section.Key) return;
        _shown = section;
        _heading.Text = section.Title;
        _help.Text = section.Help;
        _rows.Children.Clear();
        _refresh.Clear();
        _status.Text = "";
        if (section.Key == DeskSection.AboutKey) BuildAbout();
        else if (section.Key == DeskSection.SetupKey) BuildSetup();
        else if (section.Key == DeskGamesModel.SectionKey) BuildGames();
        else if (section.Key == DeskWebAppsModel.SectionKey) BuildWebApps();
        else if (section.Key == DeskSharesModel.SectionKey) BuildShares();
        else if (section.Key == DeskSteamModel.SectionKey) BuildSteam();
        else if (section.Key == DeskProfilesModel.SectionKey)
        {
            // Who's watching and what a Kids profile sees: the profiles' own settings, above them.
            foreach (var s in _model.In(section)) _rows.Children.Add(Row(s));
            BuildProfiles();
        }
        else
        {
            if (section.Group == Couch.Core.Settings.SettingGroup.ControllersAndRemote && _ctx.Autostart is { } autostart) _rows.Children.Add(StartupRow(autostart));
            AddParts(_rows, _model.Parts(section, more: false));
            if (section.Key == DeskSection.UpdatesKey) _rows.Children.Add(BuildUpdates());
            MoreRows(section);
        }
        _builtRows = _model.RowNames(section);
        _scroll.Offset = default;
    }

    /// <summary>The rows the shown section was built with, to see when a change brings rows in or takes them away.</summary>
    private IReadOnlyList<string> _builtRows = [];

    /// <summary>Sections whose More options are open, kept while the window is open.</summary>
    private readonly HashSet<string> _moreOpen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The More options of the shown section, while it has one (tests).</summary>
    public Expander? MoreExpander { get; private set; }

    /// <summary>A page's rows, then each group of settings the TV has on a sub page, under its title.</summary>
    private void AddParts(StackPanel to, IReadOnlyList<DeskPart> parts)
    {
        foreach (var part in parts)
        {
            if (part.Title.Length > 0)
            {
                var title = Text(part.Title, "label secondary");
                title.Margin = new Thickness(0, D.Gap.L, 0, 0);
                to.Children.Add(title);
            }
            foreach (var s in part.Settings) to.Children.Add(Row(s));
        }
    }

    /// <summary>A page's More settings, under a closed "More options".</summary>
    private void MoreRows(DeskSection section)
    {
        MoreExpander = null;
        var more = _model.More(section);
        if (more.Count == 0) return;
        var list = new StackPanel { Spacing = D.Gap.M, Margin = new Thickness(0, D.Gap.M, 0, 0) };
        AddParts(list, _model.Parts(section, more: true));
        var expander = MoreExpander = new Expander
        {
            Header = Text(Couch.Core.Settings.SettingsCatalog.MoreTitle, "body"),
            Content = list,
            IsExpanded = _moreOpen.Contains(section.Key),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Tag = "more",
        };
        expander.Expanded += (_, _) => _moreOpen.Add(section.Key);
        expander.Collapsed += (_, _) => _moreOpen.Remove(section.Key);
        _rows.Children.Add(expander);
    }

    private void OnChanged(string name)
    {
        if (Couch.Core.Settings.SettingsCatalog.Get(name).OnUpdatesPage) Updates.Forget();
        if (_shown is { } shown && shown.Group is not null || _shown?.Key is DeskSection.TesterKey or DeskSection.UpdatesKey)
        {
            if (!_model.RowNames(_shown!).SequenceEqual(_builtRows))
            {
                // A switch brought rows in or took them away (TV type, a feature's own settings):
                // the section again, where it was scrolled to.
                var at = _scroll.Offset;
                var key = _shown!.Key;
                _shown = null;
                Show(key);
                _scroll.Offset = at;
                _status.Text = _model.Status;
            }
        }
        if (_refresh.TryGetValue(name, out var refresh)) refresh();
        foreach (var s in _model.Sections) _summaries[s.Key].Text = _model.Summary(s);
        _status.Text = _model.Status;
        if (name is "Theme" or "AccentColor")
        {
            Design.ShellTheme.Apply(T.Themes.Resolve(_model.Settings.Theme, _model.Settings.AccentColor));
            foreach (var d in Resources.MergedDictionaries.OfType<Design.DeskResources>()) d.ApplyPalette(Design.ShellTheme.Current);
        }
    }

    // ---- one setting ----

    private Control Row(DeskSetting s)
    {
        var label = Text(s.Label, "body");
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { label } };
        if (s.RestartNeeded) titleLine.Children.Add(Chip(s.RestartHint));
        var error = Wrapped("", "caption");
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("Error"));
        var shows = Wrapped("", "caption tertiary");
        var reset = new Button { Content = "Use default", VerticalAlignment = VerticalAlignment.Top };
        var editor = Editor(s, out var update);
        void Refresh()
        {
            update();
            error.Text = s.Error ?? "";
            error.IsVisible = s.Error is not null;
            reset.IsVisible = !s.IsDefault;
            // A value the box cannot say in plain words (a screen's ID, a sound device's driver
            // name): the words it stands for, under the box.
            string words = s.Setting.Format(s.Value, _ctx.ScreenNames);
            bool say = s.Editor is DeskEditorKind.Text && words != s.Text && s.Text.Length > 0;
            shows.Text = say ? words : "";
            shows.IsVisible = say;
        }
        _refresh[s.Name] = Refresh;
        Refresh();
        reset.Click += (_, _) => { s.Reset(); Refresh(); };

        var editorColumn = new StackPanel { Spacing = D.Gap.Xxs, Width = D.EditorWidth, Children = { editor, shows, error } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { editorColumn, reset } };
        return RuledRow(titleLine, s.Help + (s.RestartNeeded ? " " + DeskSettingsModel.RestartHelpText : ""), actions, s.Name);
    }

    /// <summary>Start with Windows: not a setting in the file, Windows keeps it.</summary>
    private static Control StartupRow(Couch.Core.Install.Autostart autostart)
    {
        var error = Wrapped("", "caption");
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("Error"));
        error.IsVisible = false;
        var sw = new ToggleSwitch { OnContent = "On", OffContent = "Off", IsChecked = autostart.IsOn, Tag = Couch.Core.Install.Autostart.Title };
        sw.IsCheckedChanged += (_, _) =>
        {
            if (sw.IsChecked is not bool on || on == autostart.IsOn) return;
            string? refused = autostart.Switch(on);
            error.Text = refused ?? "";
            error.IsVisible = refused is not null;
            // Refused: back to how it is, once this change is over.
            if (refused is not null) Dispatcher.UIThread.Post(() => sw.IsChecked = autostart.IsOn);
        };
        return RuledRow(Text(Couch.Core.Install.Autostart.Title, "body"), Couch.Core.Install.Autostart.Help,
            new StackPanel { Spacing = D.Gap.Xxs, Width = D.EditorWidth, Children = { sw, error } }, "autostart");
    }

    private static Border RuledRow(Control title, string help, Control editor, string tag)
    {
        var left = new StackPanel { Spacing = D.Gap.Xxs, Children = { title, Wrapped(help, "caption secondary") } };
        left.MaxWidth = D.TextWidth;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = D.Gap.Xl, Tag = tag };
        grid.Children.Add(left);
        Grid.SetColumn(editor, 1);
        grid.Children.Add(editor);
        var rule = new Border { BorderThickness = new Thickness(0, 0, 0, D.RuleWidth), Padding = new Thickness(0, 0, 0, D.Gap.M), Child = grid };
        rule.Bind(Border.BorderBrushProperty, rule.GetResourceObservable("DeskRule"));
        return rule;
    }

    /// <summary>How long a number box must stand still before its number is saved.</summary>
    public static readonly TimeSpan NumberSettle = TimeSpan.FromMilliseconds(700);

    /// <summary>The control for the setting's kind, and how to bring it up to date after a change.</summary>
    private Control Editor(DeskSetting s, out Action update)
    {
        switch (s.Editor)
        {
            case DeskEditorKind.Toggle:
            {
                var t = new ToggleSwitch { OnContent = "On", OffContent = "Off", IsChecked = s.IsOn };
                t.IsCheckedChanged += (_, _) => { if (t.IsChecked is bool on && on != s.IsOn) s.SetOn(on); };
                update = () => t.IsChecked = s.IsOn;
                return t;
            }
            case DeskEditorKind.Number:
            {
                var n = new NumericUpDown
                {
                    Value = s.Number,
                    Increment = s.Increment,
                    Minimum = s.Minimum,
                    Maximum = s.Maximum,
                    ClipValueToMinMax = false,
                    FormatString = "0",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                if (s.Unit.Length > 0) n.InnerRightContent = Text(s.Unit, "caption secondary");
                // The box changes with every key: saved when it has stood still, is left or Enter is
                // pressed, so the "1" of "120" is never saved, nor refused, on the way.
                var settle = new DispatcherTimer { Interval = NumberSettle };
                void Commit()
                {
                    settle.Stop();
                    if (n.Value is decimal v && (v != s.Number || s.Error is not null)) s.SetNumber((int)Math.Clamp(Math.Round(v), int.MinValue, int.MaxValue));
                    if (s.Error is not null) Refresh(s.Name);
                }
                settle.Tick += (_, _) => Commit();
                n.ValueChanged += (_, _) => { settle.Stop(); if (n.Value != s.Number || s.Error is not null) settle.Start(); };
                n.LostFocus += (_, _) =>
                {
                    // Left empty: the number it still has comes back, not a blank box.
                    if (n.Value is null) { settle.Stop(); s.ClearError(); Refresh(s.Name); }
                    else if (settle.IsEnabled) Commit();
                };
                n.DetachedFromVisualTree += (_, _) => { if (settle.IsEnabled) Commit(); };
                n.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && settle.IsEnabled) Commit(); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                update = () => { if (s.Error is null) n.Value = s.Number; };
                return n;
            }
            case DeskEditorKind.Choice:
            {
                var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var choice in s.Choices) c.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice.Value });
                void Pick() => c.SelectedIndex = s.Choice is { } now ? s.Choices.ToList().IndexOf(now) : -1;
                Pick();
                c.SelectionChanged += (_, _) =>
                {
                    if (c.SelectedItem is ComboBoxItem { Tag: string v } && !string.Equals(v, s.Text, StringComparison.OrdinalIgnoreCase)) s.SetChoice(v);
                };
                update = Pick;
                return c;
            }
            case DeskEditorKind.List:
            case DeskEditorKind.FolderList:
                return ListEditor(s, out update);
            default:
                return TextEditor(s, out update);
        }
    }

    private Control TextEditor(DeskSetting s, out Action update)
    {
        var box = new TextBox { Text = s.Text, PlaceholderText = s.Placeholder.Length > 0 ? s.Placeholder : "Not set" };
        string shown = s.Text; // what the box was given; anything else in it was typed
        void Commit()
        {
            // Nothing typed: left alone, or a change made on the TV meanwhile was put back by a box that only had the focus.
            if (((box.Text ?? "") == shown || box.Text?.Trim() == s.Text) && s.Error is null) return;
            shown = box.Text ?? "";
            s.SetText(shown);
            Refresh(s.Name);
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        update = () => { if (s.Error is null) box.Text = shown = s.Text; };
        if (s.Editor is not (DeskEditorKind.ProgramFile or DeskEditorKind.Folder)) return box;

        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            string? picked = s.Editor == DeskEditorKind.ProgramFile ? await PickProgram(s.Label) : await PickFolder(s.Label);
            if (picked is null) return;
            box.Text = picked;
            Commit();
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = D.Gap.S };
        row.Children.Add(box);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        return row;
    }

    private Control ListEditor(DeskSetting s, out Action update)
    {
        var list = new ListBox { Height = D.ListHeight, SelectionMode = SelectionMode.Single, Tag = ValuesTag };
        // An empty list says so, as Network shares does: a bare grey box read as broken.
        var none = Wrapped(s.Editor == DeskEditorKind.FolderList ? NoFoldersText : NothingAddedText, "caption tertiary");
        none.Margin = new Thickness(D.Gap.S);
        none.IsHitTestVisible = false;
        void Fill()
        {
            list.Items.Clear();
            foreach (var item in s.Items) list.Items.Add(new ListBoxItem { Content = item, Padding = new Thickness(D.Gap.S, D.Gap.Xs) });
            none.IsVisible = list.Items.Count == 0;
        }
        Fill();
        var box = new Panel { Children = { list, none } };
        var remove = new Button { Content = "Remove", IsEnabled = false };
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedIndex >= 0;
        remove.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            s.RemoveAt(list.SelectedIndex);
            Refresh(s.Name);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S };
        if (s.Editor == DeskEditorKind.FolderList)
        {
            var add = new Button { Content = "Add folder…" };
            add.Click += async (_, _) =>
            {
                if (await PickFolder(s.Label) is { } folder) { s.Add(folder); Refresh(s.Name); }
            };
            buttons.Children.Add(add);
            buttons.Children.Add(remove);
            update = Fill;
            return new StackPanel { Spacing = D.Gap.Xs, Children = { box, buttons } };
        }
        var entry = new TextBox { PlaceholderText = "Type one to add" };
        var addOne = new Button { Content = "Add" };
        void Add()
        {
            if (s.Add(entry.Text ?? "")) entry.Text = "";
            Refresh(s.Name);
        }
        addOne.Click += (_, _) => Add();
        entry.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = D.Gap.S };
        addRow.Children.Add(entry);
        Grid.SetColumn(addOne, 1);
        addRow.Children.Add(addOne);
        Grid.SetColumn(remove, 2);
        addRow.Children.Add(remove);
        update = Fill;
        return new StackPanel { Spacing = D.Gap.Xs, Children = { box, addRow } };
    }

    private void Refresh(string name)
    {
        if (_refresh.TryGetValue(name, out var refresh)) refresh();
        _status.Text = _model.Get(name).Error ?? _model.Status;
    }

    private async Task<string?> PickFolder(string title)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return null;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickProgram(string title)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return null;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Programs") { Patterns = ["*.exe"] }],
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    // ---- Updates and About ----

    private Control BuildUpdates()
    {
        var version = Text(Updates.CurrentLine, "caption secondary");
        var headline = Text(Updates.Headline, "body");
        var message = Wrapped(Updates.Message, "caption secondary");
        message.MaxWidth = D.TextWidth;
        message.HorizontalAlignment = HorizontalAlignment.Left;
        var check = new Button { Content = UpdatesModel.CheckLabel };
        var apply = new Button { Content = UpdatesModel.ApplyLabel, Classes = { "accent" } };
        void Refresh()
        {
            version.Text = Updates.CurrentLine;
            headline.Text = Updates.Headline;
            message.Text = Updates.Message;
            message.IsVisible = Updates.Message.Length > 0;
            check.IsEnabled = Updates.CanCheck;
            apply.IsVisible = Updates.CanApply;
            if (Updates.Closing)
            {
                _ctx.Log.Line("settings window: the update is being installed; closing");
                _ctx.CloseForUpdate();
            }
        }
        Updates.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        check.Click += async (_, _) => await Updates.Check();
        apply.Click += async (_, _) => await Updates.Apply();
        Refresh();
        return new StackPanel
        {
            Spacing = D.Gap.S,
            Children =
            {
                version,
                headline,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { check, apply } },
                message,
            },
        };
    }

    private void BuildSetup()
    {
        _rows.Children.Add(new StackPanel
        {
            Spacing = D.Gap.Xs,
            MaxWidth = D.TextWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Wrapped(_model.SetupStatus, "body") },
        });
        var start = new Button { Content = _model.SetupAction };
        start.Classes.Set("accent", _model.Setup.IsNeeded); // the main action while setup is still to do
        start.Click += (_, _) =>
        {
            _ctx.Log.Information("{Line:l}", "settings window: setup opened in its own window");
            _ctx.OpenSetup();
            _status.Text = "Setup opens in its own window.";
        };
        _rows.Children.Add(start);
    }

    private void BuildAbout()
    {
        var sections = AboutInfo.Sections(_ctx.Version.Length > 0 ? _ctx.Version : AboutInfo.Version(), AboutInfo.ReadNotice(), _ctx.Store.Load(), _ctx.HasKey);
        foreach (var section in sections)
        {
            var part = new StackPanel { Spacing = D.Gap.Xs, MaxWidth = D.TextWidth, HorizontalAlignment = HorizontalAlignment.Left };
            part.Children.Add(Text(section.Title, "body"));
            foreach (var p in section.Paragraphs) part.Children.Add(Wrapped(p, "caption secondary"));
            _rows.Children.Add(part);
        }
        var logs = new Button { Content = "Open the logs folder" };
        logs.Click += (_, _) => _ctx.OpenLogs();
        var report = new Button { Content = Couch.Core.Support.ProblemReport.Title };
        report.Click += (_, _) => _ctx.ReportProblem();
        _rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { report, logs } });
        foreach (var fact in Couch.Core.Support.ProblemReport.Facts) _rows.Children.Add(Wrapped(fact, "caption secondary"));
    }

    // ---- parts ----

    private static TextBlock Text(string text, string classes)
    {
        var t = new TextBlock { Text = text };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) t.Classes.Add(c);
        return t;
    }

    private static TextBlock Wrapped(string text, string classes)
    {
        var t = Text(text, classes);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>A small pill beside a label ("Restart needed").</summary>
    private static Control Chip(string text)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(D.Corner.Cover),
            Padding = new Thickness(D.Gap.Xs, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Text(text, "caption secondary"),
        };
        chip.Bind(Border.BackgroundProperty, chip.GetResourceObservable("BgControl"));
        return chip;
    }
}
