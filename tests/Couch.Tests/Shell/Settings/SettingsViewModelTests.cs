using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Shell.Settings;

public class SettingsViewModelTests
{
    private readonly MemorySettingsStore _store = new();
    private SettingsViewModel Vm() => new(_store);

    [Fact]
    public void Every_setting_appears_in_exactly_one_group()
    {
        var vm = Vm();
        // A page's own rows, its sub pages (SettingSections), its More options, the Tester page (tester builds), the Updates page and surround's own page
        // (SurroundSetupPage), behind its one row.
        var shown = vm.Groups.SelectMany(g => vm.PageRows(g).Concat(vm.MoreRows(g)))
            .SelectMany(r => r.Section is { } section ? vm.SectionItems(section) : [vm.Item(r.Setting!.Name)]).Concat(vm.TesterItems()).Concat(vm.SurroundItems())
            .Concat(vm.UpdateItems().Where(i => !i.Setting.Info.HiddenUntilSet)).Select(i => i.Name).ToList();
        // Every setting, but those that wait for a real value (the update source) until they have one,
        // those that do nothing any more (kept so old files still load), the Tester tier outside a
        // tester build, and rows that do not apply to these settings (SettingVisibility).
        var expected = SettingsLoader.Properties.Select(p => SettingsCatalog.Get(p.Name))
            .Where(d => d.Info is { HiddenUntilSet: false, NoLongerShown: false })
            .Where(d => d.Tier != SettingTier.Tester || vm.Env.Tester)
            // Surround's page shows its rows before surround is on; its Tester ones wait for surround.
            .Where(d => SettingVisibility.Applies(d, vm.Settings, d.Tier == SettingTier.Tester ? vm.Env : vm.Env with { SurroundPage = true }))
            .Select(d => d.Name);
        Assert.Equal(expected.OrderBy(n => n), shown.OrderBy(n => n));
        Assert.Equal(shown.Count, shown.Distinct().Count());
    }

    [Fact]
    public void The_groups_are_the_ones_in_the_brief_in_order()
    {
        Assert.Equal(
            ["Picture and TV", "Sound", "Watching", "Games and apps", "Controllers and remote", "Look", "Profiles"],
            Vm().Groups.Select(SettingsCatalog.GroupLabel));
    }

    [Fact]
    public void A_toggle_is_saved_at_once()
    {
        var vm = Vm();
        string? changed = null;
        vm.Changed += n => changed = n;
        vm.Toggle("ShowSplash");
        Assert.False(_store.Current.ShowSplash);
        Assert.Equal(1, _store.Saves);
        Assert.Equal("ShowSplash", changed);
        Assert.Equal(SettingsViewModel.SavedText, vm.Status);
    }

    [Fact]
    public void A_stepper_moves_by_its_step_and_stops_at_its_limits()
    {
        var vm = Vm();
        Assert.True(vm.Step("SplashSoundVolume", +1));
        Assert.Equal(40, _store.Current.SplashSoundVolume);
        vm.SetNumber("SplashSoundVolume", 100);
        Assert.False(vm.Step("SplashSoundVolume", +1));
        Assert.Equal(100, _store.Current.SplashSoundVolume);
        vm.SetNumber("TvHdmiPort", 1);
        Assert.False(vm.Step("TvHdmiPort", -1));
        vm.SetNumber("TvHdmiPort", 99);
        Assert.Equal(4, _store.Current.TvHdmiPort);
    }

    [Fact]
    public void A_choice_must_be_one_of_its_values()
    {
        var vm = Vm();
        vm.SetChoice("TvOnExit", "sleep");
        Assert.Equal("sleep", _store.Current.TvOnExit);
        Assert.Throws<ArgumentException>(() => vm.SetChoice("TvOnExit", "explode"));
    }

    [Fact]
    public void Text_is_trimmed()
    {
        var vm = Vm();
        vm.SetText("SplashStartText", "  HELLO  ");
        Assert.Equal("HELLO", _store.Current.SplashStartText);
    }

    [Fact]
    public void Lists_add_and_remove_and_refuse_empty_and_repeats()
    {
        var vm = Vm();
        Assert.Null(vm.AddToList("MediaFolders", @" D:\movies "));
        Assert.Equal([@"D:\movies"], _store.Current.MediaFolders);
        Assert.NotNull(vm.AddToList("MediaFolders", @"d:\MOVIES"));
        Assert.NotNull(vm.AddToList("MediaFolders", "   "));
        Assert.Null(vm.AddToList("MediaFolders", @"E:\shows"));
        vm.RemoveFromList("MediaFolders", 0);
        Assert.Equal([@"E:\shows"], _store.Current.MediaFolders);
        vm.RemoveFromList("MediaFolders", 9); // nothing there: nothing happens
        Assert.Equal([@"E:\shows"], _store.Current.MediaFolders);
    }

    [Fact]
    public void Setting_the_same_value_saves_nothing()
    {
        var vm = Vm();
        vm.SetChoice("TvOnExit", "home");
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public void A_failed_save_keeps_the_change_and_says_so()
    {
        _store.Fail = true;
        var vm = Vm();
        vm.Toggle("TvControl");
        Assert.False(vm.Settings.TvControl);
        Assert.True(vm.LastSaveFailed);
        Assert.StartsWith("Not saved:", vm.Status);
    }

    [Fact]
    public void Groups_say_how_many_settings_were_changed()
    {
        var vm = Vm();
        Assert.Equal("", vm.GroupSummary(SettingGroup.PictureAndTv));
        vm.SetChoice("TvOnExit", "sleep");
        vm.Toggle("MatchRefreshRate");
        Assert.Equal("2 changed", vm.GroupSummary(SettingGroup.PictureAndTv));
        vm.Reset("TvOnExit");
        Assert.Equal("1 changed", vm.GroupSummary(SettingGroup.PictureAndTv));
    }

    [Fact]
    public void The_file_store_writes_through_the_writer_to_the_given_folder()
    {
        var files = new FakeFileSystem();
        var paths = new AppPaths(@"C:\Users\test\AppData\Local"); // never the real settings.json
        var vm = new SettingsViewModel(new FileSettingsStore(files, paths));
        vm.SetChoice("Frontend", "none");
        Assert.Contains("\"Frontend\": \"none\"", files.Files[paths.SettingsFile]);
        Assert.Equal("none", new SettingsLoader(files, paths).Load().Settings.Frontend);
        Assert.Equal(SettingsViewModel.SavedAfterRestartText, vm.Status); // Frontend needs a restart
    }

    [Fact]
    public void The_file_is_read_again_only_when_it_changed_and_nobody_shares_what_was_read()
    {
        var folder = Directory.CreateTempSubdirectory("maru-settings").FullName;
        try
        {
            var files = new PhysicalFileSystem();
            var paths = new AppPaths(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(paths.SettingsFile)!);
            File.WriteAllText(paths.SettingsFile, """{ "TvHdmiPort": 2, "MediaFolders": ["D:\\films"] }""");
            var store = new FileSettingsStore(files, paths);
            var first = store.Load();
            Assert.Equal(2, first.TvHdmiPort);
            first.MediaFolders[0] = "changed by one page";
            Assert.Equal(@"D:\films", store.Load().MediaFolders[0]);
            Assert.Equal(1, store.Reads);

            // Another program (the agent, a hand edit), and its own save: read again.
            File.WriteAllText(paths.SettingsFile, """{ "TvHdmiPort": 3, "HomeShowsClock": true }""");
            Assert.Equal(3, store.Load().TvHdmiPort);
            Assert.True(store.Save(SettingsCatalog.With(store.Load(), nameof(CouchSettings.TvHdmiPort), 4)).Saved);
            Assert.Equal(4, store.Load().TvHdmiPort);
            // Held for a moment: said so, and not remembered.
            File.WriteAllText(paths.SettingsFile, """{ "TvHdmiPort": 1, "HomeShowsClock": false }""");
            using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                store.Load();
                Assert.True(store.LoadUnreadable);
            }
            Assert.Equal(1, store.Load().TvHdmiPort);
            Assert.False(store.LoadUnreadable);
        }
        finally { Directory.Delete(folder, true); }
    }


    [Fact]
    public void Only_the_setup_switch_opens_the_setup_window()
    {
        Assert.True(SettingsRoutes.IsSetupWindow(["Maru.exe", "--setup"]));
        Assert.False(SettingsRoutes.IsSetupWindow(["Maru.exe", "--desk-test"]));
        Assert.Equal("--setup", Couch.Core.Setup.SetupGate.ShellSwitch);
    }

    [Fact]
    public void A_change_keeps_what_another_page_saved_since_the_screen_opened()
    {
        // Settings, then "Set up again": setup saves the TV and returns to the same screen.
        var vm = Vm();
        var setUp = SettingsCatalog.With(_store.Current, "TvMonitorId", "GSM5CE9");
        _store.Save(setUp);

        vm.Toggle("ShowSplash");

        Assert.Equal("GSM5CE9", _store.Current.TvMonitorId);
        Assert.False(_store.Current.ShowSplash);
    }

    [Fact]
    public void A_list_change_keeps_an_item_another_page_added_to_the_same_list()
    {
        // Round two review's nit (2026-12-09): add and remove started from the screen's copy.
        var vm = Vm();
        Assert.Null(vm.AddToList("MediaFolders", @"D:\movies"));
        _store.Save(SettingsCatalog.With(_store.Current, "MediaFolders", new[] { @"D:\movies", @"G:\shows" })); // the desk window added one

        Assert.Null(vm.AddToList("MediaFolders", @"E:\films"));
        Assert.Equal([@"D:\movies", @"G:\shows", @"E:\films"], _store.Current.MediaFolders);

        _store.Save(SettingsCatalog.With(_store.Current, "MediaFolders", new[] { @"H:\more", @"D:\movies", @"G:\shows", @"E:\films" }));
        vm.RemoveFromList("MediaFolders", 0); // the screen shows D:\movies first
        Assert.Equal([@"H:\more", @"G:\shows", @"E:\films"], _store.Current.MediaFolders);
    }

    [Fact]
    public void A_remove_takes_the_item_shown_also_when_the_file_writes_it_in_another_case()
    {
        // Review of e20d542 (2026-12-09): the item was found by its exact text, so a folder another
        // page saved as D:\Movies was not removed by pressing D:\movies (Add counts them the same).
        var vm = Vm();
        Assert.Null(vm.AddToList("MediaFolders", @"D:\movies"));
        _store.Save(SettingsCatalog.With(_store.Current, "MediaFolders", new[] { @"G:\shows", @"D:\Movies" }));
        vm.RemoveFromList("MediaFolders", 0);
        Assert.Equal([@"G:\shows"], _store.Current.MediaFolders);
    }

    [Fact]
    public void A_save_that_failed_is_tried_again_with_the_same_value()
    {
        _store.Fail = true;
        var vm = Vm();
        Assert.NotNull(vm.SetText("TvMonitorId", "GSM5CE9"));
        _store.Fail = false;
        Assert.Null(vm.SetText("TvMonitorId", "GSM5CE9"));
        Assert.Equal("GSM5CE9", _store.Current.TvMonitorId);
        Assert.False(vm.LastSaveFailed);
    }

    private sealed class HeldFileStore(CouchSettings onDisk) : ISettingsStore
    {
        public bool Held { get; set; }
        public CouchSettings OnDisk { get; private set; } = onDisk;
        public bool LoadUnreadable => Held;
        public CouchSettings Load() => Held ? TestPc.Settings : SettingsCatalog.Clone(OnDisk);
        public SettingsWriteResult Save(CouchSettings settings)
        {
            OnDisk = SettingsCatalog.Clone(settings);
            return new SettingsWriteResult(true, true, 0, null, "saved");
        }
    }

    [Fact]
    public void A_settings_file_that_cannot_be_read_now_is_not_written_over_with_defaults()
    {
        var mine = SettingsCatalog.With(SettingsCatalog.With(TestPc.Settings, "TvMonitorId", "GSM5CE9"), "ShowSplash", false);
        var store = new HeldFileStore(mine);
        var vm = new SettingsViewModel(store);
        store.Held = true;

        Assert.StartsWith("Not saved:", vm.SetText("TvMonitorId", "AOC2590"));

        Assert.Equal("GSM5CE9", store.OnDisk.TvMonitorId);
        Assert.False(store.OnDisk.ShowSplash);
    }

    [Fact]
    public void A_change_another_page_already_saved_redraws_the_row()
    {
        // The desk window switched the splash off while this screen still shows it on.
        var vm = Vm();
        _store.Save(SettingsCatalog.With(_store.Current, "ShowSplash", false));
        string? changed = null;
        vm.Changed += n => changed = n;

        vm.Toggle("ShowSplash");

        Assert.Equal("ShowSplash", changed);
        Assert.Equal(false, vm.Item("ShowSplash").Value);
    }

    [Fact]
    public void A_damaged_settings_file_can_still_be_saved_over_and_is_kept()
    {
        // Round two review (2026-12-09): every change over a file that is not valid JSON was
        // refused with "try again in a moment", which never helps. Only a file that cannot be
        // opened just now is refused; a damaged one is replaced and kept as settings.json.unreadable.
        var files = new FakeFileSystem();
        var paths = new AppPaths(@"C:\Users\test\AppData\Local"); // never the real settings.json
        const string damaged = "{ \"TvMonitorId\": \"GSM5CE9\", oops";
        files.Files[paths.SettingsFile] = damaged;
        var vm = new SettingsViewModel(new FileSettingsStore(files, paths));

        Assert.Null(vm.SetText("TvMonitorId", "AOC2590"));

        Assert.Equal("AOC2590", new SettingsLoader(files, paths).Load().Settings.TvMonitorId);
        Assert.Equal(damaged, files.Files[new SettingsWriter(files, paths).UnreadableFile]);
    }

    [Fact]
    public void A_settings_file_held_by_another_program_is_not_written_over()
    {
        var files = new FakeFileSystem();
        var paths = new AppPaths(@"C:\Users\test\AppData\Local");
        const string mine = "{ \"TvMonitorId\": \"GSM5CE9\" }";
        files.Files[paths.SettingsFile] = mine;
        var vm = new SettingsViewModel(new FileSettingsStore(files, paths));
        files.FailReads = true;

        Assert.StartsWith("Not saved:", vm.SetText("TvMonitorId", "AOC2590"));

        files.FailReads = false;
        Assert.Equal(mine, files.Files[paths.SettingsFile]);
    }
}
