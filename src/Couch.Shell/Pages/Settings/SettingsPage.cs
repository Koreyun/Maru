using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// The settings screen: the groups on the left as plain words, the selected group's settings on the
/// right without boxes, and the floor under them with the focused row's help on it. One row per setting, built from SettingsCatalog so every setting is here. Moving onto a
/// group shows it; Right goes into its rows; Back from a row returns to the groups. Changes
/// are saved as they are made.
/// </summary>
public sealed class SettingsPage : KeptPage, INavActionHandler, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    private readonly SettingsContext _ctx;
    private readonly SettingsViewModel _vm;
    private readonly QuietRows _rows = new();
    private readonly TextBlock _title = Ui.Text("", "headline");
    private readonly TextBlock _foundLine = Ui.Text("", "body secondary");
    private readonly TextBlock _help = Ui.Text("", "body secondary");
    private readonly FloorLight _lamp = new(T.Floor.SettingsLampWidth, T.Floor.SettingsLampHeight) { Opacity = T.Floor.SettingsLamp };
    private readonly ContentControl _groupStatus = new() { Focusable = false, IsVisible = false };
    private readonly Dictionary<SettingGroup, CouchListRow> _groupRows = new();
    private readonly Dictionary<string, Control> _settingRows = new();
    private readonly PageToast _toast = new();
    private SettingGroup _shown = (SettingGroup)(-1);
    private readonly ScrollViewer _side;
    private readonly ScrollViewer _rowsScroll;
    private bool _revealGroup;

    public SettingsPage(SettingsContext ctx) : this(ctx, new SettingsViewModel(ctx.Store, Setup.ProbeScreens.Names(ctx.Probe()))) { }

    public SettingsPage(SettingsContext ctx, SettingsViewModel vm)
    {
        _ctx = ctx;
        _vm = vm;
        _remotePort = vm.Settings.PhoneRemotePort;
        _vm.Changed += OnChanged;
        // Theme, accent, sound levels and tilt take effect at once.
        _vm.Changed += name =>
        {
            if (!_ctx.Capture && System.Array.IndexOf(Design.ShellAppearance.LiveSettings, name) >= 0)
                Design.ShellAppearance.Apply(_vm.Settings, _ctx.Log);
        };

        var groups = new QuietRows { Side = true };
        // Find a setting: the keyboard, then every setting that matches, in place of a group's rows.
        _findRow = new CouchListRow { Title = FindTitle, Icon = Ui.Icon("IconSearch") };
        _findRow.GotFocus += (_, _) => { if (_found is null) ShowFindHint(); };
        _findRow.Click += (_, _) => AskFind();
        groups.Children.Add(_findRow);
        foreach (var g in _vm.Groups)
        {
            var row = new CouchListRow { Title = SettingsCatalog.GroupLabel(g), Icon = Ui.Icon(GroupIcon(g)) };
            row.GotFocus += (_, _) => ShowGroup(g);
            row.Click += (_, _) => FocusFirstRow();
            _groupRows[g] = row;
            groups.Children.Add(row);
        }
        // Tester builds only: engine tuning, timing and workarounds.
        if (_vm.HasTesterPage)
        {
            var tester = TesterRow = new CouchListRow { Title = SettingsCatalog.TesterTitle, Icon = Ui.Icon("IconSettings"), Tag = "tester" };
            Couch.Shell.Host.HintText.SetActivate(tester, "Open");
            tester.Click += (_, _) => _ctx.Push(TesterPage());
            groups.Children.Add(tester);
        }
        // Pages of their own (Play stats, Plex, Online artwork, About, Set up again, Send logs) are
        // rows at the end of the same list, under a hairline, rather than a row of buttons in the
        // header. A says what it
        // does ("Open", "Send"), as on tiles, rather than "Select".
        var pages = new List<(string Title, string Icon, string Word, System.Action<CouchListRow> Run)>();
        // Play stats: a page of its own, first among them.
        if (_ctx.OpenStats is { } openStats) pages.Add((Stats.StatsPage.Title, "IconStar", "Open", _ => openStats()));
        // Plex (Pages/Plex): the sign-in by code and the servers.
        if (_ctx.OpenPlex is { } openPlex) pages.Add((Plex.PlexRoute.Name, "IconFilm", "Open", _ => openPlex()));
        // Spotify (Pages/Music): the sign-in the Music tab plays with, there while the tab is.
        if (_ctx.OpenSpotify is { } openSpotify) pages.Add((Music.MusicRoute.SignInName, "IconMusic", "Open", _ => openSpotify()));
        pages.Add(("Online artwork", "IconDownload", "Open", _ => _ctx.OpenApiKeys())); // opens "Online artwork and details"
        // Updates: where they come from, checking and installing. Only with an update source.
        if (SettingDescriptor.HasRealValue(_vm.Settings.UpdateSource)) pages.Add((UpdatesTitle, "IconDownload", "Open", _ => OpenUpdates()));
        pages.Add(("About", "IconInfo", "Open", _ => _ctx.OpenAbout()));
        pages.Add(("Set up again", "IconRestart", "Open", _ => _ctx.OpenSetup()));
        pages.Add(("Send logs", "IconSaves", "Send", async _ =>
        {
            // Never switched off while it works: a press then threw the cursor to the top of the page.
            if (_sendingLogs) return;
            _sendingLogs = true;
            _toast.Show("Gathering the logs…");
            var (ok, message) = await _ctx.SendLogs();
            _toast.Show(message, ok ? ToastKind.Success : ToastKind.Error);
            _sendingLogs = false;
        }));
        pages.Add((Couch.Core.Support.ProblemReport.Title, "IconAlert", "Open", row => ReportProblemSheet.Open(row, _ctx.SendLogs)));
        groups.Children.Add(new CouchDivider(T.Space.L) { Margin = new Thickness(T.Space.L, T.Space.S) });
        foreach (var page in pages)
        {
            var pageRow = new CouchListRow { Title = page.Title, Icon = Ui.Icon(page.Icon) };
            Couch.Shell.Host.HintText.SetActivate(pageRow, page.Word);
            var run = page.Run;
            pageRow.Click += (_, _) => run(pageRow);
            groups.Children.Add(pageRow);
            PageRows.Add(pageRow);
            if (page.Title != Music.MusicRoute.SignInName) continue;
            pageRow.IsVisible = _vm.Settings.MusicTab;
            _vm.Changed += name => { if (name == nameof(CouchSettings.MusicTab)) pageRow.IsVisible = _vm.Settings.MusicTab; };
        }
        // The groups scroll like the rows: nine groups are taller than the space under the header.
        // The rows keep room inside the scroller for the lift, and their words stand on the safe edge.
        const double room = 2 * T.Space.L;
        var side = _side = Ui.Scroller(groups, horizontal: false);
        Design.ScrollEdgeFade.Attach(side);
        side.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        side.Width = T.Floor.SettingsSideWidth + 2 * room;
        side.Margin = new Thickness(T.SafeArea.Horizontal - room, T.Floor.SettingsSideY - T.Space.L, 0, T.ReferenceHeight - EditorLayout.FloorY);
        // The open group is always in view, however it was opened (release candidate check, 3).
        side.LayoutUpdated += (_, _) => RevealGroup();

        // The group's name, what it shows of this PC now (the connected controllers: outside the
        // scrolling rows, so always in view and never cut), then its rows down to the floor, fading at
        // an end with more rows past it. The values end on the safe edge; the focus fill goes past it.
        var right = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Margin = new Thickness(T.Floor.SettingsColumnX, T.Floor.SettingsTitleY, T.SafeArea.Horizontal, T.ReferenceHeight - EditorLayout.FloorY),
        };
        _title.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        right.Children.Add(new StackPanel
        {
            Spacing = T.Space.M,
            Margin = new Thickness(0, 0, 0, T.Floor.SettingsRowsY - T.Space.L - T.Floor.SettingsTitleY - T.Type.Headline.LineHeight),
            Children = { _title, _foundLine, _groupStatus },
        });
        var scroll = _rowsScroll = Ui.Scroller(_rows, horizontal: false);
        scroll.Margin = new Thickness(-room, 0);
        Design.ScrollEdgeFade.Attach(scroll);
        Couch.Shell.Host.FocusScroller.FollowResize(scroll);
        Grid.SetRow(scroll, 1);
        right.Children.Add(scroll);

        // The floor, its lamp under the column that has focus, and on it what the focused row does.
        _lamp.Margin = new Thickness(-T.Floor.LampReach / 2, EditorLayout.FloorY - _lamp.Wall, 0, 0);
        var line = new FloorLine { Margin = new Thickness(0, EditorLayout.FloorY, 0, 0) };
        _help.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        _help.Margin = new Thickness(T.Floor.SettingsColumnX, EditorLayout.FloorY + T.Floor.SettingsHelpGap, T.SafeArea.Horizontal, 0);
        GotFocus += (_, e) => { if (e.Source is Visual v) LightColumn(_side.IsVisualAncestorOf(v)); };

        // The top tabs, Settings marked in them, with the pads and the time across from them, as on every tab.
        Tabs = PageParts.TopTabs(ShellRoutes.Settings);
        var top = new TabBarRow(Tabs, new StatusCorner(_ctx.Capture, _ctx.Log)) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0) };
        var layout = new Panel { Children = { _lamp, line, side, right, _help, top } };
        if (_vm.Notice.Length > 0)
        {
            // A hand edit with values that are not allowed: said calmly, the details in the log.
            var notice = Ui.Text(_vm.Notice, "caption secondary");
            notice.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            notice.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.GamesTitleY, T.SafeArea.Horizontal, 0);
            layout.Children.Add(notice);
            _ctx.Log.Information("{Line:l}", "settings: " + _vm.Notice);
            foreach (var w in _vm.NoticeDetails) _ctx.Log.Information("{Line:l}", "settings: " + w);
        }

        Content = ScreenCanvas.Wrap(new Panel { Children = { layout, _toast.View } });
        Ui.KeepFocusInView(this);
        ShowGroup(_vm.SelectedGroup);
    }

    private bool? _litSide;

    /// <summary>The lamp under the groups or under the rows, wherever focus is; it slides from one to the other.</summary>
    private void LightColumn(bool side)
    {
        if (_litSide == side) return;
        Design.CouchMotion.TakeOver(_lamp, _litSide is null || Design.CouchMotion.Reduced || !IsLoaded ? null : FloorShelf.Slide());
        _litSide = side;
        _lamp.RenderTransform = Design.FloorMotion.Slide(side ? T.SafeArea.Horizontal : T.Floor.SettingsColumnX);
    }

    /// <summary>The Tester row (tester builds only), else null.</summary>
    public CouchListRow? TesterRow { get; private set; }

    public const string UpdatesTitle = SettingsCatalog.UpdatesTitle;

    /// <summary>Opens the Updates page.</summary>
    public void OpenUpdates() => _ctx.Push(UpdatesPage());

    /// <summary>The Updates page: the update source and test versions, then checking and installing.</summary>
    public MoreSettingsPage UpdatesPage(string? start = null)
    {
        return new MoreSettingsPage(_ctx, _vm, UpdatesTitle, $"Which version of {Couch.Core.Brand.AppName} this is, and where newer ones come from.",
            () => MoreSettingsPage.AsRows(_vm.UpdateItems()),
            () => [UpdatesView = UpdatesSection.Build(Updates = new UpdatesModel(_ctx.Updates, AboutInfo.Version()), _ctx.CloseForUpdate)], start,
            changed: name => { if (SettingsCatalog.Get(name).OnUpdatesPage) Updates?.Forget(); });
    }

    private MoreSettingsPage TesterPage(string? start = null) =>
        new(_ctx, _vm, SettingsCatalog.TesterTitle, SettingsCatalog.TesterHelp, () => MoreSettingsPage.AsRows(_vm.TesterItems()), start: start);

    /// <summary>A page's "More options" row, while that page shows one (tests).</summary>
    public CouchListRow? MoreRow { get; private set; }

    /// <summary>A page's More options, as a page of its own.</summary>
    public MoreSettingsPage MorePage(SettingGroup group, string? start = null)
    {
        return new MoreSettingsPage(_ctx, _vm, $"{SettingsCatalog.GroupLabel(group)}: {SettingsCatalog.MoreTitle.ToLowerInvariant()}",
            "Settings most people never need to change.", () => _vm.MoreRows(group), start: start);
    }

    /// <summary>A section's page (Subtitles, Mouse mode …).</summary>
    public MoreSettingsPage SectionPage(string key) => MoreSettingsPage.ForSection(_ctx, _vm, SettingSections.Get(key));

    /// <summary>
    /// The page a setting is on with the cursor on its row, or null when it is a row of the settings
    /// screen itself.
    /// </summary>
    public Control? PageOf(string name)
    {
        var d = SettingsCatalog.Get(name);
        if (IsOwnRow(d)) return null;
        if (d.Tier == SettingTier.Tester) return TesterPage(d.Name);
        if (d.OnUpdatesPage) return UpdatesPage(d.Name);
        if (d.OnSurroundPage) return SurroundSetupPage.PageOf(_ctx, _vm, d.Name);
        if (SettingSections.Of(d) is { } section) return MoreSettingsPage.ForSection(_ctx, _vm, section, d.Name);
        return MorePage(d.Group, d.Name);
    }

    /// <summary>A row of the settings screen itself, not on a page that opens from it.</summary>
    private static bool IsOwnRow(SettingDescriptor d) =>
        d.Tier == SettingTier.Everyday && !d.OnUpdatesPage && !d.OnSurroundPage && SettingSections.Of(d) is null;

    private readonly CouchListRow _findRow;
    private string? _found;

    /// <summary>The rows at the end of the side list that open pages of their own (Play stats … Send logs).</summary>
    public List<CouchListRow> PageRows { get; } = [];

    /// <summary>The top tabs, in the title's place (tests).</summary>
    public CouchTabBar Tabs { get; private set; } = null!;

    /// <summary>The first row of the side list: Find a setting.</summary>
    public CouchListRow FindRow => _findRow;

    public const string FindTitle = "Find a setting";

    /// <summary>What the last search looked for, while its results are shown; else null (tests and screenshots).</summary>
    public string? Found => _found;

    private void ShowFindHint()
    {
        _help.Text = "Type a word, such as HDR, subtitles or volume, to see every setting with it.";
    }

    private void AskFind() => TextEntry.Ask(_ctx, FindTitle, _found ?? "", query =>
    {
        ShowFound(query);
        return null;
    }, placeholder: "HDR, subtitles, volume…");

    /// <summary>Every setting that matches <paramref name="query"/> (SettingsCatalog.Find), in place of a group's rows; the focus on the first.</summary>
    public void ShowFound(string query)
    {
        _found = query.Trim();
        _shown = (SettingGroup)(-1);
        foreach (var (_, r) in _groupRows) r.Classes.Set("selected", false);
        _findRow.Classes.Set("selected", true);
        _findRow.Value = _found;
        FocusScroller.ToStart(_rowsScroll);
        _rows.Children.Clear();
        _settingRows.Clear();
        UpdatesView = null;
        _groupStatus.Content = PadsView = null;
        _groupStatus.IsVisible = false;
        var found = SettingsCatalog.Find(_found, _vm.Settings);
        StartupRow = null;
        if (SettingsCatalog.Finds(_found, $"{Couch.Core.Install.Autostart.Title} {Couch.Core.Install.Autostart.Help}"))
            AddStartupRow($"{SettingsCatalog.GroupLabel(SettingGroup.ControllersAndRemote)} · {Couch.Core.Install.Autostart.Help}");
        int count = found.Count + _rows.Children.Count;
        _title.Text = FindTitle;
        _foundLine.IsVisible = true;
        _foundLine.Text = count == 0 ? $"No setting has “{_found}”. Try another word."
            : count == 1 ? $"1 setting has “{_found}”."
            : $"{count} settings have “{_found}”.";
        foreach (var d in found)
        {
            var item = _vm.Item(d.Name);
            // On a page of its own making (Subtitles, More options): go there, to that row. A row of
            // the settings screen itself is changed right here.
            var row = IsOwnRow(d) ? SettingRows.Build(item, _vm, _ctx) : SettingRows.Link(item, () => _ctx.Push(PageOf(d.Name)!));
            // Where it lives, before its help: "Sound › More options · ..."
            row.GotFocus += (_, _) => _help.Text = $"{SettingsCatalog.Place(d)} · {item.FullHelp}";
            _settingRows[item.Name] = row;
            _rows.Children.Add(row);
        }
        _help.Text = "";
        _ctx.Log.Information("{Line:l}", $"settings: find \"{_found}\": {count} found");
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_rows.Children.FirstOrDefault() is Control first) first.Focus(Avalonia.Input.NavigationMethod.Directional);
            else _findRow.Focus(Avalonia.Input.NavigationMethod.Directional);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public SettingsViewModel ViewModel => _vm;

    /// <summary>The cursor starts on the group shown, not on the header's buttons.</summary>
    public Avalonia.Input.InputElement? InitialFocus => _groupRows.GetValueOrDefault(_vm.SelectedGroup);

    /// <summary>The row for a setting (for screenshots and focus).</summary>
    public Control? RowFor(string name) => _settingRows.GetValueOrDefault(name);

    public CouchListRow GroupRow(SettingGroup g) => _groupRows[g];

    /// <summary>The Updates section's model while the Updates page is open (for screenshots).</summary>
    public UpdatesModel? Updates { get; private set; }

    /// <summary>The Updates section's controls while the Updates page is open.</summary>
    public Control? UpdatesView { get; private set; }

    /// <summary>The connected controllers under Controllers and remote's description, while that group is shown (tests and screenshots).</summary>
    public Control? PadsView { get; private set; }

    /// <summary>Start with Windows, while Controllers (or a search that finds it) is shown. Not a setting in the file: Windows keeps it.</summary>
    public CouchToggleRow? StartupRow { get; private set; }

    private void AddStartupRow(string help)
    {
        if (_ctx.Autostart is not { } autostart) return;
        var row = StartupRow = new CouchToggleRow { Title = Couch.Core.Install.Autostart.Title, IsOn = autostart.IsOn, Tag = "autostart", MaxWidth = double.PositiveInfinity };
        row.GotFocus += (_, _) => _help.Text = help;
        row.Click += (_, _) =>
        {
            if (autostart.Switch(row.IsOn) is { } refused) _toast.Show(refused, ToastKind.Error);
            row.IsOn = autostart.IsOn;
        };
        _rows.Children.Add(row);
    }

    private bool _sendingLogs;

    /// <summary>The heading over the connected controllers in Settings › Controllers and remote.</summary>
    public const string PadsHeading = "Connected controllers";

    private static StackPanel PadsSection() => new()
    {
        // A line with a Find has room of its own over its words.
        Spacing = ShellPads.Current.Pads.Any(Couch.Core.Input.PadFind.CanFind) ? T.Space.Xxs : T.Space.S,
        // Find beside each pad that can rumble: that pad alone buzzes.
        Children = { PageParts.FieldLabel(PadsHeading), PadStatusView.Lines(ShellPads.Current, find: pad =>
            Couch.Shell.Input.PadFinder.Find(pad, PadStatusView.Title(pad, ShellPads.Current.ShowPlayers), ShellHost.Current?.Log ?? Serilog.Core.Logger.None)) },
    };

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shownBefore = true;
    }

    protected override void Wake()
    {
        // Back from a page on top (Set up again, a picker), or the desk window saved meanwhile: what the file has now.
        if (_shownBefore && !_ctx.Capture) ShowSavedValues();
        ShellPads.Changed += RefreshPads;
        if (!ReferenceEquals(_padsShown, ShellPads.Current)) RefreshPads(); // pads that came or went meanwhile
    }

    protected override void Sleep() => ShellPads.Changed -= RefreshPads;

    /// <summary>A pad came, went or changed battery step while the controller group is open.</summary>
    private void RefreshPads()
    {
        _padsShown = ShellPads.Current;
        if (PadsView is null) return;
        var kept = KeptFocus.Of(PadsView);
        _groupStatus.Content = PadsView = PadsSection();
        kept?.BackSoon(this);
    }

    public void ShowGroup(SettingGroup group)
    {
        _vm.SelectedGroup = group;
        if (group == _shown)
        {
            _help.Text = SettingsCatalog.GroupHelp(group); // the last row's help may stand there
            return;
        }
        _shown = group;
        _found = null;
        _findRow.Classes.Set("selected", false);
        _findRow.Value = null;
        foreach (var (g, r) in _groupRows) r.Classes.Set("selected", g == group);
        _title.Text = SettingsCatalog.GroupLabel(group);
        _foundLine.IsVisible = false;
        FocusScroller.ToStart(_rowsScroll); // a group opens at its first row, wherever the last one was left
        _rows.Children.Clear();
        _settingRows.Clear();
        // First: without it the controller does nothing after a restart.
        StartupRow = null;
        if (group == SettingGroup.ControllersAndRemote) AddStartupRow(Couch.Core.Install.Autostart.Help);
        foreach (var r in _vm.PageRows(group))
        {
            var row = SettingRows.Build(r, _vm, _ctx);
            row.GotFocus += (_, _) => _help.Text = SettingRows.Help(r, _vm);
            _settingRows[r.Key] = row;
            _rows.Children.Add(row);
        }
        // The rest of the page's settings, behind one closed row at the end.
        MoreRow = null;
        if (_vm.MoreRows(group).Count > 0)
        {
            var more = MoreRow = new CouchListRow { Title = SettingsCatalog.MoreTitle, Icon = Ui.Icon("IconSettings"), ShowChevron = true, Tag = "more", MaxWidth = double.PositiveInfinity };
            Couch.Shell.Host.HintText.SetActivate(more, "Open");
            more.GotFocus += (_, _) => _help.Text = "Settings most people never need to change.";
            more.Click += (_, _) => _ctx.Push(MorePage(group));
            _rows.Children.Add(more);
        }
        // The pads connected now, with their batteries and player numbers, under the controller settings.
        _groupStatus.Content = PadsView = group == SettingGroup.ControllersAndRemote ? PadsSection() : null;
        _groupStatus.IsVisible = PadsView is not null;
        _help.Text = SettingsCatalog.GroupHelp(group);
        _revealGroup = true;
        RevealGroup();
    }

    /// <summary>
    /// Scrolls the groups so the open one shows, as focus on it would (FocusScroller): a group
    /// opened without the cursor on it (the page opening on Advanced, a screenshot) is never left
    /// below the list's end. A group already in clear view (wholly inside, out of the edge fades)
    /// is left where it is. Waits for the first layout when the rows are not laid out yet.
    /// </summary>
    private void RevealGroup()
    {
        if (!_revealGroup || !_groupRows.TryGetValue(_vm.SelectedGroup, out var row) || row.Bounds.Height <= 0 || _side.Viewport.Height <= 0) return;
        _revealGroup = false;
        if (!GroupInView(_vm.SelectedGroup, clearOfFades: true)) FocusScroller.ScrollTo(row);
    }

    /// <summary>
    /// True when a group's row is wholly inside the groups' viewport; with
    /// <paramref name="clearOfFades"/>, also out of each end's fade (an end with more rows past it).
    /// </summary>
    public bool GroupInView(SettingGroup g, bool clearOfFades = false)
    {
        if (_groupRows[g].TranslatePoint(default, _side) is not { } at) return false;
        double top = 0, bottom = _side.Viewport.Height;
        if (clearOfFades)
        {
            if (_side.Offset.Y > 0.5) top += T.Size.ListEdgeFade;
            if (_side.Extent.Height - _side.Viewport.Height - _side.Offset.Y > 0.5) bottom -= T.Size.ListEdgeFade;
        }
        return at.Y >= top - 0.5 && at.Y + _groupRows[g].Bounds.Height <= bottom + 0.5;
    }

    private bool _shownBefore;
    private object? _padsShown = ShellPads.Current;

    private void ShowSavedValues()
    {
        _vm.Reload();
        _remotePort = _vm.Settings.PhoneRemotePort;
        if (StartupRow is { } startup && _ctx.Autostart is { } autostart) startup.IsOn = autostart.IsOn;
        if (_found is null && RowsChanged)
        {
            var group = _shown; // a setting came or went: the group again
            _shown = (SettingGroup)(-1);
            ShowGroup(group);
        }
        else
        {
            SettingRows.Refresh(_settingRows, _vm);
        }
    }

    /// <summary>The shown group has other rows than the ones on screen: a switch brought some in or took them away.</summary>
    private bool RowsChanged => !_vm.PageRows(_shown).Select(r => r.Key).SequenceEqual(_settingRows.Keys) || _vm.MoreRows(_shown).Count > 0 != MoreRow is not null;

    private void FocusFirstRow()
    {
        if (_rows.Children.FirstOrDefault() is Control c) c.Focus(Avalonia.Input.NavigationMethod.Directional);
    }

    private int _remotePort;

    private void OnChanged(string name)
    {
        if (name == nameof(CouchSettings.PhoneRemotePort) && _vm.Settings.PhoneRemotePort != _remotePort)
        {
            // Another port needs its own permission from Windows, or the remote stops answering.
            if (!_ctx.Capture && _vm.Settings.PhoneRemote) _ctx.PhoneRemote.PortChanged(_remotePort, _vm.Settings.PhoneRemotePort);
            _remotePort = _vm.Settings.PhoneRemotePort;
        }
        if (_found is null && (int)_shown >= 0 && RowsChanged)
        {
            // A switch brought rows in or took them away (TV type, a feature's own settings): the
            // page again, the cursor on the row that was pressed.
            var kept = KeptFocus.Of(this) ?? KeptFocus.At(this, name);
            var group = _shown;
            _shown = (SettingGroup)(-1);
            ShowGroup(group);
            kept?.BackSoon(this);
        }
        else SettingRows.Refresh(_settingRows, _vm, name);
        if (name == nameof(CouchSettings.PhoneRemote))
        {
            // The person switched it: Windows is asked once for the port and the firewall rule (or to remove them).
            if (!_ctx.Capture) _ctx.PhoneRemote.Switched(_vm.Settings.PhoneRemote, _vm.Settings.PhoneRemotePort);
        }
        if (!_vm.LastSaveFailed) return;
        // Under a page it opened (a list, surround) its own toast is not on screen.
        if (_ctx.Toast is { } shell && !Awake) shell(_vm.Status, ToastKind.Error);
        else _toast.Show(_vm.Status, ToastKind.Error);
    }

    /// <summary>Back from a setting goes to its group first; Back from the groups leaves.</summary>
    public bool HandleAction(NavAction action)
    {
        // A focused stepper owns Left and Right.
        if (FocusController.Focused(this) is INavActionHandler control && control.HandleAction(action)) return true;
        // Left out of the rows goes back to the group they belong to, wherever the rows have scrolled.
        if (action == NavAction.Left && FocusController.Focused(this) is { } from && _rows.IsVisualAncestorOf(from)
            && FocusController.Target(this, from, action) is { } to && !_rows.IsVisualAncestorOf(to))
            return OwnerRow().Focus(Avalonia.Input.NavigationMethod.Directional);
        // Right from the side list always starts at the top of the rows, wherever its row sits
        // (a long list put the group level with a row half way down).
        if (action == NavAction.Right && FocusController.Focused(this) is { } side && side == OwnerRow()
            && _rows.Children.FirstOrDefault() is Control first && first.Focusable && first.IsEffectivelyEnabled)
            return first.Focus(Avalonia.Input.NavigationMethod.Directional);
        if (action != NavAction.Back) return false;
        // A controller's Find stands over the rows, not in them.
        if (FocusController.Focused(this) is Visual v && (_rows.IsVisualAncestorOf(v) || PadsView?.IsVisualAncestorOf(v) == true))
        {
            OwnerRow().Focus(Avalonia.Input.NavigationMethod.Directional);
            CouchSounds.Player.Play(Couch.Core.Design.UiSound.Back);
            return true;
        }
        return false;
    }

    /// <summary>The side row the shown rows belong to: Find a setting while its results show, else the group.</summary>
    private CouchListRow OwnerRow() => _found is not null ? _findRow : _groupRows[_vm.SelectedGroup];

    private static string GroupIcon(SettingGroup g) => g switch
    {
        SettingGroup.PictureAndTv => "IconTv",
        SettingGroup.Sound => "IconSound",
        SettingGroup.Watching => "IconFilm",
        SettingGroup.GamesAndApps => "IconLibrary",
        SettingGroup.ControllersAndRemote => "IconController",
        SettingGroup.Look => "IconAppearance",
        SettingGroup.Profiles => "IconPerson",
        _ => "IconSettings",
    };
}
