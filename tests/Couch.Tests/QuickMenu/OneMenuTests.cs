using Couch.Core.QuickMenu;

namespace Couch.Tests.QuickMenu;

/// <summary>The one menu over Maru's pages, a web app and a game: its first card is the way on or back.</summary>
public class OneMenuTests
{
    private readonly List<string> _did = [];

    private sealed class Volume : ISystemVolume
    {
        public VolumeLevel? Read() => new(0.5f, false);
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }

    private QuickMenuModel Model(IReadOnlyList<QuickMenuPlace>? places = null, WebAppChoice? app = null)
    {
        var log = Serilog.Core.Logger.None;
        var m = new QuickMenuModel(new VolumeControl(new Volume(), log), NoRunningGame.Instance, () => Task.FromResult(true), log)
        {
            Places = places ?? [],
            App = app,
            Said = s => _did.Add("said " + s),
        };
        m.Closed += why => _did.Add("closed");
        m.Open("test");
        return m;
    }

    [Fact]
    public async Task Go_to_lists_the_places_and_goes_once_the_menu_has_closed()
    {
        var games = new QuickMenuPlace("Games", "IconLibrary", true, () => _did.Add("games"));
        var m = Model([games]);
        Assert.Equal(QuickMenuItem.GoTo, m.Items[0]);
        await m.Choose(QuickMenuItem.GoTo);
        Assert.Equal(QuickMenuView.Places, m.View);
        m.Back();
        Assert.Equal(QuickMenuView.Menu, m.View);
        m.ChoosePlace(games); // not in the list's view: nothing
        Assert.Empty(_did);
        await m.Choose(QuickMenuItem.GoTo);
        m.ChoosePlace(games);
        Assert.Equal(["closed", "games"], _did);
    }

    [Fact]
    public async Task Over_a_web_app_Back_to_Maru_comes_first_and_Maru_is_there_before_the_menu_goes()
    {
        var m = Model(app: new WebAppChoice("YouTube", () => { _did.Add("back"); return true; }));
        Assert.Equal(QuickMenuItem.BackToMaru, m.Items[0]);
        Assert.DoesNotContain(QuickMenuItem.GoTo, m.Items);
        Assert.DoesNotContain(QuickMenuItem.QuitGame, m.Items);
        Assert.Equal("YouTube", m.Over);
        await m.Choose(QuickMenuItem.BackToMaru);
        Assert.Equal(["back", "closed"], _did);
    }

    [Fact]
    public async Task An_app_that_ended_meanwhile_only_closes_the_menu()
    {
        var m = Model(app: new WebAppChoice("YouTube", () => false));
        await m.Choose(QuickMenuItem.BackToMaru);
        Assert.False(m.IsOpen);
    }

    [Fact]
    public void With_nowhere_to_go_the_menu_starts_with_the_volume() => Assert.Equal(QuickMenuItem.VolumeUp, Model().Items[0]);

    [Fact]
    public async Task Leaving_is_said_after_the_menu_has_closed()
    {
        var m = Model();
        await m.Choose(QuickMenuItem.BackToDesk);
        await m.ConfirmDesk();
        Assert.Equal(["closed", "said Exiting to desktop"], _did);
    }
}
