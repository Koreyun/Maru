using Couch.Core.Ipc;
using Couch.Core.WebApps;
using Couch.Shell.Host;

namespace Couch.Tests.Shell;

/// <summary>Round four review: a new link retells only a game the agent was told of and not told the end of.</summary>
public class GameAnnouncementTests
{
    [Fact]
    public void A_game_told_and_still_running_is_told_again()
    {
        var a = new GameAnnouncement();
        a.Sent(new GameStarted("steam:1"));
        Assert.Equal("steam:1", a.ToRetell("steam:1"));
    }

    [Fact]
    public void A_game_behind_its_loading_screen_is_not_told_yet()
    {
        // The Play controller holds it as Current before GameStarted goes; a launch that then fails sends no GameEnded.
        var a = new GameAnnouncement();
        Assert.Null(a.ToRetell("steam:1"));
    }

    [Fact]
    public void A_game_whose_end_was_sent_is_not_told_again_while_the_controller_still_holds_it()
    {
        var a = new GameAnnouncement();
        a.Sent(new GameStarted("steam:1"));
        a.Sent(new GameEnded("steam:1"));
        Assert.Null(a.ToRetell("steam:1"));
    }

    [Fact]
    public void A_web_app_is_told_again_while_it_runs()
    {
        var a = new GameAnnouncement();
        string id = WebAppIds.GameId("youtube");
        a.Sent(new GameStarted(id));
        Assert.Equal(id, a.ToRetell(id)); // or YouTube's controller keys stay dead until it is opened again
        a.Sent(new GameEnded(id));
        Assert.Null(a.ToRetell(id));
    }

    [Fact]
    public void Told_again_goes_over_the_link_and_an_older_message_without_it_still_reads()
    {
        var back = (GameStarted)IpcCodec.Decode(IpcCodec.Encode(new GameStarted("steam:1", Again: true)))!;
        Assert.True(back.Again);
    }

    [Fact]
    public void Only_the_game_told_is_told_again()
    {
        var a = new GameAnnouncement();
        a.Sent(new GameStarted("steam:1"));
        a.Sent(new GameEnded("steam:2"));
        Assert.Null(a.ToRetell("steam:2"));
        Assert.Null(a.ToRetell(null));
        Assert.Equal("steam:1", a.ToRetell("steam:1"));
    }
}
