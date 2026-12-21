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
/// The settings screen: the groups on the left, the selected group's settings on the right,
/// one row per setting, built from SettingsCatalog so every setting is here. Moving onto a
/// group shows it; Right goes into its rows; Back from a row returns to the groups. Changes
/// are saved as they are made.
/// </summary>
public sealed class SettingsPage : UserControl, INavActionHandler, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    private readonly SettingsContext _ctx;
    private readonly SettingsViewModel _vm;
    private readonly StackPanel _rows = new() { Spacing = T.Space.S, Margin = new Thickness(T.Space.L) };
    private readonly TextBlock _groupHelp = Ui.Text("", "body secondary");
    private readonly TextBlock _help = Ui.Text("", "caption secondary");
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

        var groups = new StackPanel { Spacing = T.Space.S };
        // Find a setting: the keyboard, then every setting that matches, in place of a group's rows.
        _findRow = new CouchListRow { Title = FindTitle, Icon = Ui.Icon("IconSearch"), ShowChevron = true };
        _findRow.GotFocus += (_, _) => { if (_found is null) ShowFindHint(); };
        _findRow.Click += (_, _) => AskFind();
        groups.Children.Add(_findRow);
        foreach (var g in _vm.Groups)
        {
            var row = new CouchListRow { Title = SettingsCatalog.GroupLabel(g), Icon = Ui.Icon(GroupIcon(g)), ShowChevron = true };
            ShowSummary(row, _vm.GroupSummary(g));
            row.GotFocus += (_, _) => ShowGroup(g);
            row.Click += (_, _) => FocusFirstRow();
            _groupRows[g] = row;
            groups.Children.Add(row);
        }
        // Tester builds only: engine tuning, timing and workarounds.
        if (_vm.HasTesterPage)
        {
            var tester = TesterRow = new CouchListRow { Title = SettingsCatalog.TesterTitle, Icon = Ui.Icon("IconSettings"), ShowChevron = true, Tag = "tester" };
            Couch.Shell.Host.HintText.SetActivate(tester, "Open");
            tester.Click += (_, _) => _ctx.Push(TesterPage());
            groups.Children.Add(tester);
        }
        // Pages of their own (Play stats, Plex, Online artwork, About, Set up again, Send logs) are
        // rows at the end of the same list, under a hairline, rather than a row of buttons in the
        // header. A says what it
        // does ("Open", "Send"), as on tiles, rather than "Select".
        var pages = new List<(string Title, string Icon, string Word, bool Chevron, System.Action<CouchListRow> Run)>();
        // Play stats: a page of its own, first among them.
        if (_ctx.OpenStats is { } openStats) pages.Add((Stats.StatsPage.Title, "IconStar", "Open", true, _ => openStats()));
        // Plex (Pages/Plex): the sign-in by code and the servers.
        if (_ctx.OpenPlex is { } openPlex) pages.Add((Plex.PlexRoute.Name, "IconFilm", "Open", true, _ => openPlex()));
        // Spotify (Pages/Music): the sign-in the Music tab plays with.
        if (_ctx.OpenSpotify is { } openSpotify) pages.Add((Music.MusicRoute.SignInName, "IconMusic", "Open", true, _ => openSpotify()));
        pages.Add(("Online artwork", "IconDownload", "Open", true, _ => _ctx.OpenApiKeys())); // opens "Online artwork and details"
        // Updates: where they come from, checking and installing. Only with an update source.
        if (SettingDescriptor.HasRealValue(_vm.Settings.UpdateSource)) pages.Add((UpdatesTitle, "IconDownload", "Open", true, _ => OpenUpdates()));
        pages.Add(("About", "IconInfo", "Open", true, _ => _ctx.OpenAbout()));
        pages.Add(("Set up again", "IconRestart", "Open", true, _ => _ctx.OpenSetup()));
        pages.Add(("Send logs", "IconSaves", "Send", false, async _ =>
        {
            // Never switched off while it works: a press then threw the cursor to the top of the page.
            if (_sendingLogs) return;
            _sendingLogs = true;
            _toast.Show("Gathering the logs…");
            var (ok, message) = await _ctx.SendLogs();
            _toast.Show(message, ok ? ToastKind.Success : ToastKind.Error);
            _sendingLogs = false;
        }));
        pages.Add((Couch.Core.Support.ProblemReport.Title, "IconAlert", "Open", true, row => ReportProblemSheet.Open(row, _ctx.SendLogs)));
        groups.Children.Add(new CouchDivider(T.Space.M) { Margin = new Thickness(T.Space.M, T.Space.S) });
        foreach (var page in pages)
        {
            var pageRow = new CouchListRow { Title = page.Title, Icon = Ui.Icon(page.Icon), ShowChevron = page.Chevron };
            Couch.Shell.Host.HintText.SetActivate(pageRow, page.Word);
            var run = page.Run;
            pageRow.Click += (_, _) => run(pageRow);
            groups.Children.Add(pageRow);
            PageRows.Add(pageRow);
        }
        // The groups scroll like the rows: nine groups are taller than the space under the header.
        // Room inside the scroller for the lift; the negative margin keeps the rows on the safe edge.
        groups.Margin = new Thickness(T.Space.L);
        var side = _side = Ui.Scroller(groups, horizontal: false);
        Design.ScrollEdgeFade.Attach(side);
        side.Margin = new Thickness(-T.Space.L, 0);
        // The open group is always in view, however it was opened (release candidate check, 3).
        side.LayoutUpdated += (_, _) => RevealGroup();

        // The group's description, its rows and the setting's help are stacked, never laid over
        // each other: the rows scroll in their own viewport between the two, and fade at an end
        // with more rows past it, so no row is ever sliced mid-text. The column runs to the safe
        // area's right edge, so the values end where the header's buttons and the hint bar do.
        // The negative right margin lets the room kept for the lift sit outside the safe edge.
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = T.Space.M, Margin = new Thickness(0, T.Space.L, -T.Space.L, 0) };
        _groupHelp.Margin = new Thickness(T.Space.L, 0);
        // Under the group's description: what the group shows of this PC now (the connected
        // controllers), outside the scrolling rows so it is always in view and never cut.
        _groupStatus.Margin = new Thickness(T.Space.L, 0);
        right.Children.Add(new StackPanel { Spacing = T.Space.M, Children = { _groupHelp, _groupStatus } });
        var scroll = _rowsScroll = Ui.Scroller(_rows, horizontal: false);
        Design.ScrollEdgeFade.Attach(scroll);
        Couch.Shell.Host.FocusScroller.FollowResize(scroll);
        Grid.SetRow(scroll, 1);
        right.Children.Add(scroll);
        _help.Margin = new Thickness(T.Space.L, T.Space.Xs, T.Space.L, T.Space.Xs);
        _help.MinHeight = T.Type.Caption.LineHeight * 2 * Design.ShellAccessibility.Current.TextScale;
        Grid.SetRow(_help, 2);
        right.Children.Add(_help);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{T.Size.SideColumnWidth},{T.Space.Xxxl},*") };
        body.Children.Add(side);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        // The title shares its line with the buttons; the subtitle has the whole width under both,
        // so it never runs into a button, however long it is.
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = T.Space.Xxl, RowSpacing = T.Space.Xs };
        // The top tabs stand where the title was, Settings marked in them: LB and RB stay in
        // sight on every tab, as on Home, and the marked tab names the page.
        Tabs = PageParts.TopTabs(ShellRoutes.Settings);
        Tabs.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        header.Children.Add(Tabs);
        var subtitle = PageParts.Subtitle(Subtitle);
        // Clear of the sill under the marked tab, which hangs below the tabs' own line.
        subtitle.Margin = new Thickness(0, T.Space.M, 0, 0);
        Grid.SetRow(subtitle, 1);
        Grid.SetColumnSpan(subtitle, 2);
        header.Children.Add(subtitle);
        if (_vm.Notice.Length > 0)
        {
            // A hand edit with values that are not allowed: said calmly, the details in the log.
            header.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var notice = PageParts.Subtitle(_vm.Notice);
            Grid.SetRow(notice, 2);
            Grid.SetColumnSpan(notice, 2);
            header.Children.Add(notice);
            _ctx.Log.Information("{Line:l}", "settings: " + _vm.Notice);
            foreach (var w in _vm.NoticeDetails) _ctx.Log.Information("{Line:l}", "settings: " + w);
        }
        // The help line under the rows ends above the hint bar's band (Size.HintBarReserve).
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = T.Space.L, Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints") };
        layout.Children.Add(header);
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        Content = ScreenCanvas.Wrap(new Panel { Children = { layout, _toast.View } });
        Ui.KeepFocusInView(this);
        ShowGroup(_vm.SelectedGroup);
    }

    /// <summary>
    /// A group's "1 changed". At Larger text, and beside a long name at any size, it goes
    /// under the group's name (the row's ValueBelow), as a caption: beside it in the side
    /// column, "Controllers and remote" was cut to "Controllers…".
    /// </summary>
    public static void ShowSummary(CouchListRow row, string summary)
    {
        row.Value = summary;
        row.ValueBelow = summary.Length > 0
            && (Design.ShellAccessibility.Current.TextSize == Couch.Core.Design.TextSize.Larger || (row.Title?.Length ?? 0) > LongestNameBesideSummary);
    }

    /// <summary>The longest group name that still fits beside "12 changed" in the side column ("Picture and TV").</summary>
    private const int LongestNameBesideSummary = 16;

    /// <summary>The Tester row (tester builds only), else null.</summary>
    public CouchListRow? TesterRow { get; private set; }

    public const string UpdatesTitle = "Updates";

    /// <summary>Opens the Updates page.</summary>
    public void OpenUpdates() => _ctx.Push(UpdatesPage());

    /// <summary>The Updates page: the update source, then checking and installing.</summary>
    public MoreSettingsPage UpdatesPage(string? start = null)
    {
        return new MoreSettingsPage(_ctx, _vm, UpdatesTitle, $"Which version of {Couch.Core.Brand.AppName} this is, and where newer ones come from.",
            () => MoreSettingsPage.AsRows([_vm.Item(nameof(CouchSettings.UpdateSource))]),
            () => [UpdatesView = UpdatesSection.Build(Updates = new UpdatesModel(_ctx.Updates, AboutInfo.Version()), _ctx.CloseForUpdate)], start);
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
        if (d.Info.IsUpdateSource) return UpdatesPage(d.Name);
        if (d.OnSurroundPage) return SurroundSetupPage.PageOf(_ctx, _vm, d.Name);
        if (SettingSections.Of(d) is { } section) return MoreSettingsPage.ForSection(_ctx, _vm, section, d.Name);
        return MorePage(d.Group, d.Name);
    }

    /// <summary>A row of the settings screen itself, not on a page that opens from it.</summary>
    private static bool IsOwnRow(SettingDescriptor d) =>
        d.Tier == SettingTier.Everyday && !d.Info.IsUpdateSource && !d.OnSurroundPage && SettingSections.Of(d) is null;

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
        _groupHelp.Text = "Type a word, such as HDR, subtitles or volume, to see every setting with it.";
        _help.Text = "";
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
        _groupHelp.Text = count == 0 ? $"No setting has “{_found}”. Try another word."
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

    /// <summary>Under the title: most settings apply at once; the few that need a restart say so in their help.</summary>
    public const string Subtitle = "Changes are saved as you make them.";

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
        // Back from a page on top (Set up again, a picker), or the desk window saved meanwhile: what the file has now.
        if (_shownBefore && !_ctx.Capture) ShowSavedValues();
        _shownBefore = true;
        base.OnAttachedToVisualTree(e);
        ShellPads.Changed += RefreshPads;
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        ShellPads.Changed -= RefreshPads;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>A pad came, went or changed battery step while the controller group is open.</summary>
    private void RefreshPads()
    {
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
            _groupHelp.Text = SettingsCatalog.GroupHelp(group); // Find a setting's hint may stand there
            return;
        }
        _shown = group;
        _found = null;
        _findRow.Classes.Set("selected", false);
        _findRow.Value = null;
        foreach (var (g, r) in _groupRows) r.Classes.Set("selected", g == group);
        _groupHelp.Text = SettingsCatalog.GroupHelp(group);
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
        _help.Text = "";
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
        foreach (var (g, r) in _groupRows) ShowSummary(r, _vm.GroupSummary(g));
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
        foreach (var (g, r) in _groupRows) ShowSummary(r, _vm.GroupSummary(g));
        if (!_vm.LastSaveFailed) return;
        // Under a page it opened (a list, surround) its own toast is not on screen.
        if (_ctx.Toast is { } shell && TopLevel.GetTopLevel(this) is null) shell(_vm.Status, ToastKind.Error);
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
