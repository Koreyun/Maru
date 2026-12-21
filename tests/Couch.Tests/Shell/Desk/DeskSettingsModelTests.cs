using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Desk;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Desk;

/// <summary>
/// The tray's Settings… window, driven from the catalog: every setting gets one editor of the
/// right kind, values go into settings.json and come back, refused values are not saved and say
/// why, and "Restart needed" follows RequiresRestart.
/// </summary>
public class DeskSettingsModelTests
{
    private readonly MemorySettingsStore _store = new();

    private DeskSettingsModel Model(bool tester = true) => new(_store, env: new SettingsEnvironment(tester));

    /// <summary>The settings the window shows for these settings: as on the TV, and the update source before it has a value.</summary>
    private static IEnumerable<string> ShownNames(CouchSettings s, SettingsEnvironment env) =>
        SettingsCatalog.All.Where(d => d.Shown(s, env) || d.Info is { IsUpdateSource: true, NoLongerShown: false }).Select(d => d.Name);

    [Fact]
    public void Every_setting_has_one_editor_in_one_section()
    {
        var m = Model();
        Assert.Equal(SettingsCatalog.All.Select(d => d.Name), m.All.Select(s => s.Name));
        var placed = m.Sections.SelectMany(sec => m.RowNames(sec)).ToList();
        Assert.Equal(placed.Count, placed.Distinct().Count());
        Assert.Equal(ShownNames(m.Settings, new SettingsEnvironment(true)).Order(), placed.Order());
        // Groups first, in the TV's order, then Tester (a tester build), Set up Maru (set up already), Updates and About.
        Assert.Equal([.. SettingsCatalog.Groups.Select(SettingsCatalog.GroupLabel), "Tester", "Set up Maru", "Updates", "About"], m.Sections.Select(s => s.Title));
        // The public build has no Tester section and no Tester setting anywhere.
        var pub = Model(tester: false);
        Assert.DoesNotContain(pub.Sections, s => s.Key == DeskSection.TesterKey);
        Assert.DoesNotContain(pub.Sections.SelectMany(pub.RowNames), n => SettingsCatalog.Get(n).Tier == SettingTier.Tester);
    }

    [Fact]
    public void The_editor_follows_the_settings_kind()
    {
        foreach (var s in Model().All)
        {
            var expected = s.Setting.Kind switch
            {
                SettingKind.Toggle => DeskEditorKind.Toggle,
                SettingKind.Number => DeskEditorKind.Number,
                SettingKind.Choice => DeskEditorKind.Choice,
                SettingKind.List => s.Setting.Info.IsPath ? DeskEditorKind.FolderList : DeskEditorKind.List,
                _ => s.Setting.Info.IsProgram ? DeskEditorKind.ProgramFile : s.Setting.Info.IsPath ? DeskEditorKind.Folder : DeskEditorKind.Text,
            };
            Assert.True(expected == s.Editor, $"{s.Name}: {s.Editor}, expected {expected}");
        }
        Assert.Equal(DeskEditorKind.FolderList, Model().Get("MediaFolders").Editor);
        Assert.Equal(DeskEditorKind.ProgramFile, Model().Get("ShellExe").Editor);
    }


    [Fact]
    public void Restart_needed_follows_RequiresRestart()
    {
        foreach (var s in Model().All)
            Assert.Equal(s.Setting.Info.RequiresRestart ? DeskSettingsModel.RestartHintText : "", s.RestartHint);
        Assert.Contains(Model().All, s => s.RestartNeeded);
    }

    [Fact]
    public void Values_round_trip_through_the_store()
    {
        var m = Model();
        Assert.True(m.Get("RefreshHdrOnReturn").SetOn(!m.Get("RefreshHdrOnReturn").IsOn));
        Assert.True(m.Get("TvHdmiPort").SetNumber(4));
        string theme = m.Get("Theme").Choices.Last().Value;
        Assert.True(m.Get("Theme").SetChoice(theme));
        Assert.True(m.Get("SplashStartText").SetText("  OFF TO THE SOFA  "));
        Assert.True(m.Get("MediaFolders").Add(@"D:\Films"));
        Assert.True(m.Get("MediaFolders").Add(@"\\server\Shows"));
        Assert.True(m.Get("MediaFolders").RemoveAt(0));
        Assert.True(m.Get("UpdateSource").SetText(@"C:\Users\me\Desktop\Big Picture V1\artifacts\releases"));

        var again = new DeskSettingsModel(_store);
        Assert.Equal(m.Get("RefreshHdrOnReturn").IsOn, again.Get("RefreshHdrOnReturn").IsOn);
        Assert.Equal(4, again.Get("TvHdmiPort").Number);
        Assert.Equal(theme, again.Get("Theme").Text);
        Assert.Equal("OFF TO THE SOFA", again.Get("SplashStartText").Text);
        Assert.Equal([@"\\server\Shows"], again.Get("MediaFolders").Items);
        Assert.Equal(@"C:\Users\me\Desktop\Big Picture V1\artifacts\releases", again.Settings.UpdateSource);
        Assert.Equal(8, _store.Saves);
        Assert.Equal("1 changed", again.Summary(again.Section(nameof(SettingGroup.Watching))));
    }


    [Theory]
    [InlineData("Hotkey", "Shift+F9", "needs Win, Ctrl or Alt")]
    [InlineData("UpdateSource", "http://example.org/maru", "https")]
    [InlineData("UpdateSource", "releases", "full folder path")]
    [InlineData("ShellExe", @"Maru\Maru.exe", "full path")]
    public void A_refused_text_is_not_saved_and_says_why(string name, string value, string why)
    {
        var m = Model();
        var s = m.Get(name);
        var before = s.Text;
        Assert.False(s.SetText(value));
        Assert.Contains(why, s.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _store.Saves);
        Assert.Equal(before, new DeskSettingsModel(_store).Get(name).Text);
        Assert.Equal(s.Error, m.Status);
    }

    [Fact]
    public void A_number_outside_its_limits_is_refused_not_changed_quietly()
    {
        var m = Model();
        var port = m.Get("TvHdmiPort");
        Assert.False(port.SetNumber(port.Maximum + 1));
        Assert.Equal(SettingValidation.RangeText(port.Setting), port.Error);
        Assert.Equal(0, _store.Saves);
        Assert.True(port.SetNumber(port.Maximum));
        Assert.Null(port.Error);
    }

    [Fact]
    public void A_folder_that_is_not_a_full_path_or_twice_is_refused()
    {
        var folders = Model().Get("MediaFolders");
        Assert.False(folders.Add("movies"));
        Assert.Contains("full folder path", folders.Error);
        Assert.True(folders.Add(@"D:\Films"));
        Assert.Null(folders.Error);
        Assert.False(folders.Add(@"d:\films"));
        Assert.Contains("already in the list", folders.Error);
    }

    [Fact]
    public void A_good_value_after_a_refused_one_clears_the_reason()
    {
        var hotkey = Model().Get("Hotkey");
        Assert.False(hotkey.SetText("Shift+F9"));
        Assert.True(hotkey.SetText("Ctrl+Alt+F9"));
        Assert.Null(hotkey.Error);
        Assert.Equal("Ctrl+Alt+F9", _store.Current.Hotkey);
    }

    [Fact]
    public void A_failed_save_is_shown()
    {
        var m = Model();
        _store.Fail = true;
        Assert.False(m.Get("TvHdmiPort").SetNumber(2));
        Assert.StartsWith("Not saved:", m.Get("TvHdmiPort").Error);
    }

    [Fact]
    public void Reload_reads_changes_made_by_the_TVs_settings_screen()
    {
        var m = Model();
        var tv = new SettingsViewModel(_store);
        tv.SetNumber("TvHdmiPort", 2);
        Assert.NotEqual(2, m.Get("TvHdmiPort").Number);
        m.Reload();
        Assert.Equal(2, m.Get("TvHdmiPort").Number);
    }

    [Fact]
    public void Every_default_value_passes_validation()
    {
        var defaults = TestPc.Settings;
        foreach (var d in SettingsCatalog.All)
            Assert.True(SettingValidation.Problem(d, d.Get(defaults)) is null, $"{d.Name}: {SettingValidation.Problem(d, d.Get(defaults))}");
    }

    // ---- the window itself (headless) ----

    [Fact]
    public void The_window_shows_a_row_for_every_setting() => Headless.Run(() =>
    {
        var view = new DeskSettingsView(new DeskContext { Store = _store, Version = "0.1.1" });
        var w = Headless.Show(view, Couch.Core.Design.DesignTokens.Desk.WindowWidth, Couch.Core.Design.DesignTokens.Desk.WindowHeight);
        var seen = new HashSet<string>();
        foreach (var section in view.Model.Sections)
        {
            view.Select(section.Key);
            Headless.Settle();
            Assert.Equal(section.Key, view.ShownSection);
            // More options starts closed; opened, its rows are there too.
            if (view.MoreExpander is { } more) { Assert.False(more.IsExpanded); more.IsExpanded = true; Headless.Settle(); }
            foreach (var g in view.GetVisualDescendants().OfType<Grid>().Where(g => g.Tag is string)) seen.Add((string)g.Tag!);
        }
        Assert.Equal(ShownNames(view.Model.Settings, SettingsEnvironment.Current).Order(), seen.Order());
        w.Close();
    });

    [Fact]
    public void The_window_shows_why_a_value_was_refused() => Headless.Run(() =>
    {
        var view = new DeskSettingsView(new DeskContext { Store = _store });
        var w = Headless.Show(view, Couch.Core.Design.DesignTokens.Desk.WindowWidth, Couch.Core.Design.DesignTokens.Desk.WindowHeight);
        view.Select(nameof(SettingGroup.ControllersAndRemote));
        view.Model.Get("Hotkey").SetText("Shift+F9");
        Headless.Settle();
        var shown = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains(view.Model.Get("Hotkey").Error, shown);
        w.Close();
    });

    [Fact]
    public void Check_for_updates_opens_Updates_and_checks()
    {
        int asked = 0;
        Headless.Run(() =>
        {
            var view = new DeskSettingsView(new DeskContext
            {
                Store = _store,
                Version = "0.1.0",
                Updates = _ => { asked++; return Task.FromResult(new Couch.Core.Install.UpdateReport(Couch.Core.Install.UpdateState.UpToDate, "0.1.0", null, "up to date")); },
            });
            Assert.True(view.CheckForUpdates().IsCompleted);
            Assert.Equal(DeskSection.UpdatesKey, view.ShownSection);
            Assert.Equal(UpdatesModel.UpToDateText, view.Updates.Headline);
        });
        Assert.Equal(1, asked);
    }
}
