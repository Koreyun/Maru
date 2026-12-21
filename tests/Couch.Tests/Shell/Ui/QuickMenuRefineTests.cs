using Avalonia.Controls;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.QuickMenu;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The rc.44 UI review's quick menu changes: Exit to desktop asks first in the main menu's words,
/// and the cards that end something stand apart (a wider gap before them, the icon in the Error colour).
/// </summary>
public class QuickMenuRefineTests
{
    [Fact]
    public void Exit_to_desktop_asks_with_Stay_first_in_the_main_menus_words() => Headless.Run(() =>
    {
        var panel = new QuickMenuPanel(SampleQuickMenu.Model("Ember", confirmExit: true));
        var window = Headless.Show(panel, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            Headless.Settle();
            var buttons = panel.Pressables.Cast<CouchButton>().Select(b => b.Content as string).ToList();
            Assert.Equal([Couch.Core.Support.PlainWords.Stay, Couch.Core.Support.PlainWords.ReturnHome], buttons);
            Assert.Equal("Exit to desktop", Couch.Core.Support.PlainWords.ReturnHome);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Quit_game_and_Exit_to_desktop_are_set_apart() => Headless.Run(() =>
    {
        var panel = new QuickMenuPanel(SampleQuickMenu.Model("Ember", full: true));
        var window = Headless.Show(panel, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            Headless.Settle();
            var rows = panel.Pressables.OfType<CouchListRow>().ToList();
            Assert.Equal(["Quit game", "Exit to desktop"], rows.Where(r => r.Classes.Contains("destructive")).Select(r => r.Title));
            Assert.DoesNotContain(rows, r => r.Title == "Power" && r.Classes.Contains("destructive"));
        }
        finally { window.Close(); }
    });
}
