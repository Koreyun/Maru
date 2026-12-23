using Couch.Core.WebApps;

namespace Couch.Tests.WebApps;

/// <summary>Edge's command line for a web app, its own profile folder, and telling its processes from the desk's Edge.</summary>
public sealed class EdgeLaunchTests
{
    private const string Profile = @"C:\Users\someone\AppData\Local\Maru\webapps\netflix";
    private static readonly WebApp Netflix = WebAppCatalog.BuiltIn("netflix")!;
    private static readonly WebApp YouTube = WebAppCatalog.BuiltIn("youtube")!;

    [Fact]
    public void An_app_window_opens_full_screen_with_its_own_profile()
    {
        var args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions());
        Assert.Equal(
        [
            "--user-data-dir=" + Profile,
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-features=msImplicitSignin,CalculateNativeWinOcclusion",
            "--disable-sync",
            "--kiosk",
            "--app=https://www.netflix.com/browse",
        ], args);
        // Microsoft's kiosk types are InPrivate, which would sign the person out.
        Assert.DoesNotContain(args, a => a.StartsWith("--edge-kiosk-type", StringComparison.Ordinal));
        Assert.DoesNotContain("--mute-audio", args);
    }

    [Fact]
    public void With_the_box_setting_off_the_app_window_starts_full_screen_as_before()
    {
        var args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions { HideFullScreenBox = false });
        Assert.Equal(["--app=https://www.netflix.com/browse", "--start-fullscreen"], args.Skip(5));
    }

    [Fact]
    public void Each_edge_feature_is_left_on_when_its_setting_is_off()
    {
        var args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions { KeepSignedOut = false });
        Assert.Contains("--disable-features=CalculateNativeWinOcclusion", args);
        Assert.DoesNotContain("--disable-sync", args);
        args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions { AwakeUnderMenu = false });
        Assert.Contains("--disable-features=msImplicitSignin", args);
        args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions { AwakeUnderMenu = false, KeepSignedOut = false });
        Assert.DoesNotContain(args, a => a.StartsWith("--disable-", StringComparison.Ordinal));
    }

    [Fact]
    public void The_tv_it_says_it_is_is_a_recent_one()
    {
        var tizen = System.Text.RegularExpressions.Regex.Match(EdgeLaunch.TvUserAgent, @"Tizen (\d+)\.");
        Assert.True(int.Parse(tizen.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 9);
        Assert.Contains(" TV Safari/", EdgeLaunch.TvUserAgent);
    }

    [Fact]
    public void Kiosk_is_microsofts_digital_signage_command_with_the_profile()
    {
        var args = EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions { Window = WebAppWindow.Kiosk });
        Assert.Equal(
        [
            "--user-data-dir=" + Profile,
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-features=msImplicitSignin,CalculateNativeWinOcclusion",
            "--disable-sync",
            "--kiosk",
            "https://www.netflix.com/browse",
            "--edge-kiosk-type=fullscreen",
        ], args);
        Assert.DoesNotContain(args, a => a.StartsWith("--app", StringComparison.Ordinal));
    }

    [Fact]
    public void Position_mute_and_the_tv_user_agent_are_added_only_when_asked()
    {
        var args = EdgeLaunch.Arguments(YouTube, Profile, new EdgeLaunchOptions { Muted = true, Position = (-2560, 0) });
        Assert.Contains("--window-position=-2560,0", args);
        Assert.Contains("--mute-audio", args);
        Assert.Contains("--user-agent=" + EdgeLaunch.TvUserAgent, args);
        Assert.Contains("SMART-TV", EdgeLaunch.TvUserAgent);

        var off = EdgeLaunch.Arguments(YouTube, Profile, new EdgeLaunchOptions { TvUserAgent = false });
        Assert.DoesNotContain(off, a => a.StartsWith("--user-agent", StringComparison.Ordinal));
        // Only an app that asks for it says it is a TV.
        Assert.DoesNotContain(EdgeLaunch.Arguments(Netflix, Profile, new EdgeLaunchOptions()), a => a.StartsWith("--user-agent", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_app_gets_a_different_profile_folder_on_its_command_line()
    {
        string data = @"C:\data\Maru";
        var lines = WebAppCatalog.BuiltIns.Select(a => EdgeLaunch.Arguments(a, WebAppRules.ProfileFolder(data, a.Id), new EdgeLaunchOptions())[0]).ToList();
        Assert.Equal(lines.Count, lines.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(lines, l => Assert.StartsWith(@"--user-data-dir=C:\data\Maru\webapps\", l));
    }

    [Fact]
    public void The_command_line_quotes_paths_with_spaces_the_way_windows_reads_them()
    {
        string line = EdgeLaunch.CommandLine(["--user-data-dir=C:\\Users\\Jo Smith\\Maru\\webapps\\plex", "--app=https://app.plex.tv/desktop", "--user-agent=A \"quoted\" agent"]);
        Assert.Equal("\"--user-data-dir=C:\\Users\\Jo Smith\\Maru\\webapps\\plex\" --app=https://app.plex.tv/desktop \"--user-agent=A \\\"quoted\\\" agent\"", line);
        Assert.Equal("\"a b\\\\\"", EdgeLaunch.CommandLine(["a b\\"]));
    }

    [Theory]
    [InlineData("\"C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe\" --user-data-dir=C:\\Users\\someone\\AppData\\Local\\Maru\\webapps\\netflix --app=https://www.netflix.com/browse", true)]
    [InlineData("\"C:\\...\\msedge.exe\" --type=renderer --user-data-dir=\"C:\\Users\\someone\\AppData\\Local\\Maru\\webapps\\netflix\" --lang=en-GB", true)]
    [InlineData("\"C:\\...\\msedge.exe\" --type=gpu-process --user-data-dir=c:/users/someone/appdata/local/maru/webapps/netflix/ --gpu-preferences=x", true)]
    [InlineData("\"C:\\...\\msedge.exe\" --profile-directory=Default", false)] // the desk's own Edge
    [InlineData("\"C:\\...\\msedge.exe\" --user-data-dir=C:\\Users\\someone\\AppData\\Local\\Maru\\webapps\\netflix-2 --app=x", false)]
    [InlineData("\"C:\\...\\msedge.exe\" --user-data-dir=C:\\Users\\someone\\AppData\\Local\\Maru\\webapps", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_apps_own_processes_are_its_own(string? commandLine, bool mine) =>
        Assert.Equal(mine, EdgeLaunch.IsProfileProcess(commandLine, Profile));

    [Fact]
    public void A_line_this_class_makes_is_found_again_by_it()
    {
        string spaced = @"C:\Users\Jo Smith\AppData\Local\Maru\webapps\plex";
        string line = "\"C:\\msedge.exe\" " + EdgeLaunch.CommandLine(EdgeLaunch.Arguments(Netflix, spaced, new EdgeLaunchOptions()));
        Assert.True(EdgeLaunch.IsProfileProcess(line, spaced));
        Assert.False(EdgeLaunch.IsProfileProcess(line, @"C:\Users\Jo"));
    }

    [Fact]
    public void Edge_is_looked_for_in_the_setting_then_its_usual_places()
    {
        var candidates = EdgeLaunch.Candidates(@"D:\Edge\msedge.exe", @"C:\Program Files (x86)", @"C:\Program Files", @"C:\Users\a\AppData\Local");
        Assert.Equal(
        [
            @"D:\Edge\msedge.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Users\a\AppData\Local\Microsoft\Edge\Application\msedge.exe",
        ], candidates);
        Assert.Equal(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            EdgeLaunch.Find("", p => p.StartsWith(@"C:\Program Files\", StringComparison.Ordinal), @"C:\Program Files (x86)", @"C:\Program Files", null));
        Assert.Null(EdgeLaunch.Find(null, _ => false, @"C:\Program Files (x86)", @"C:\Program Files", null));
    }
}
