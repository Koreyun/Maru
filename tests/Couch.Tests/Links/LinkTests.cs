using System.Net;
using Couch.Core.Links;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Platform.Windows.Links;
using Couch.Tests.Fakes;

namespace Couch.Tests.Links;

public class LinkTests
{
    [Theory]
    [InlineData("maru://start", LinkAction.Start)]
    [InlineData("MARU://Desk/", LinkAction.Desk)]
    [InlineData("maru://toggle", LinkAction.Toggle)]
    public void Knows_its_links(string link, LinkAction expected) => Assert.Equal(expected, MaruLink.Parse(link));

    [Theory]
    [InlineData("maru://start?x=1")]
    [InlineData("maru://quit")]
    [InlineData("--live")]
    [InlineData("")]
    public void Knows_nothing_else(string link) => Assert.Null(MaruLink.Parse(link));

    private sealed class Entry : ILinkRegistration
    {
        public string? Now { get; set; }
        public string? Command() => Now;
        public void Set(string command) => Now = command;
        public void Remove() => Now = null;
    }

    [Fact]
    public void Windows_entry_follows_the_setting_and_another_copys_is_left()
    {
        var e = new Entry();
        List<string> log = [];
        LinkRegistrationRule.Apply(true, @"C:\M\maru-agent.exe", e, log.Add);
        Assert.Equal("conhost.exe --headless \"C:\\M\\maru-agent.exe\" link \"%1\"", e.Now);
        LinkRegistrationRule.Apply(true, @"C:\M\maru-agent.exe", e, log.Add);
        Assert.Single(log);
        LinkRegistrationRule.Apply(false, @"C:\Other\maru-agent.exe", e, log.Add);
        Assert.NotNull(e.Now);
        LinkRegistrationRule.Apply(false, @"C:\M\maru-agent.exe", e, log.Add);
        Assert.Null(e.Now);
    }

    [Fact]
    public void The_real_entry_is_written_and_taken_away_again()
    {
        string root = @"Software\MaruTests\" + Guid.NewGuid().ToString("N");
        var e = new WindowsLinkRegistration(root);
        try
        {
            Assert.Null(e.Command());
            e.Set("run \"%1\"");
            Assert.Equal("run \"%1\"", e.Command());
        }
        finally { e.Remove(); }
        Assert.Null(e.Command());
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\MaruTests", throwOnMissingSubKey: false);
    }
}

public class SessionActionTests
{
    private const string Hook = "https://home.example/api/webhook/very-private-1234";

    private sealed class Runner : ISessionActionRunner
    {
        public List<string> Did { get; } = [];
        public Exception? Fails { get; set; }
        public Task<string> Post(Uri a, string json) { Did.Add($"{a} {json}"); return Fails is null ? Task.FromResult("answered 200") : throw Fails; }
        public Task<string> Run(string f, string e) { Did.Add($"{f} {e}"); return Task.FromResult("ended with 0"); }
    }

    [Theory]
    [InlineData("")]
    [InlineData(Hook)]
    [InlineData("http://192.168.1.5:8123/api/webhook/x")]
    [InlineData(@"D:\scripts\lamps.ps1")]
    public void Takes_an_address_or_a_file(string text) => Assert.Null(SessionActions.Problem(text));

    [Theory]
    [InlineData("lamps.ps1")]
    [InlineData(@"D:\notes.txt")]
    [InlineData("ftp://x/y")]
    [InlineData("javascript:alert(1)")]
    public void Refuses_anything_else(string text) => Assert.NotNull(SessionActions.Problem(text));

    [Fact]
    public async Task Calls_as_it_starts_and_runs_as_it_ends_without_logging_the_address()
    {
        var w = new FakeWorld();
        var r = new Runner();
        var a = new SessionActions(() => (Hook, @"D:\s\off.cmd"), r, live: true, w.Log);
        await a.Started();
        await a.Ended();
        Assert.Equal([Hook + " {\"event\":\"start\"}", @"D:\s\off.cmd stop"], r.Did);
        r.Fails = new HttpRequestException("no route to " + Hook);
        await a.Started(); // never throws: a lamp must not stop the TV
        Assert.DoesNotContain(w.LogLines(), l => l.Contains("private"));
        Assert.Contains(w.LogLines(), l => l.Contains("home.example failed"));
    }

    [Fact]
    public async Task A_dry_run_only_says_so()
    {
        var w = new FakeWorld();
        var r = new Runner();
        await new SessionActions(() => (Hook, ""), r, live: false, w.Log).Started();
        Assert.Empty(r.Did);
        Assert.Contains(w.LogLines(), l => l.StartsWith("dry-run: would run the start action"));
    }

    [Fact]
    public void The_address_is_in_no_row_log_or_log_bundle()
    {
        var d = SettingsCatalog.Get(nameof(CouchSettings.SessionStartAction));
        Assert.Equal("home.example", d.Format(Hook));
        Assert.Equal("home.example", d.LogText(Hook));
        string json = $"{{ \"SessionStartAction\": \"{Hook}\", \"SessionEndAction\": \"{Hook}\" }}";
        Assert.DoesNotContain("private", new Redactor(null, null).SettingsJson(json));
    }

    private sealed class Hears : HttpMessageHandler
    {
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            Body = r.Method + " " + r.Content!.Headers.ContentType!.MediaType + " " + await r.Content.ReadAsStringAsync(c);
            return new(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task The_real_runner_posts_json_and_runs_a_script_with_the_event()
    {
        var hears = new Hears();
        Assert.Equal("answered 204", await new WindowsSessionActionRunner(hears).Post(new Uri(Hook), "{\"event\":\"start\"}"));
        Assert.Equal("POST application/json {\"event\":\"start\"}", hears.Body);
        string dir = Directory.CreateTempSubdirectory("maru action ").FullName;
        try
        {
            string cmd = Path.Combine(dir, "say it.cmd"), ps = Path.Combine(dir, "say it.ps1");
            File.WriteAllText(cmd, "@echo %MARU_EVENT%> cmd.txt\r\n@exit /b 3\r\n");
            File.WriteAllText(ps, "Set-Content ps.txt $env:MARU_EVENT\r\n");
            // PowerShell alone took over the real 10 seconds to start on GitHub once: what is tested here is not how fast.
            var runner = new WindowsSessionActionRunner(limit: TimeSpan.FromMinutes(2));
            Assert.Equal("ended with 3", await runner.Run(cmd, "start"));
            Assert.Equal("ended with 0", await runner.Run(ps, "stop"));
            Assert.Equal("start", File.ReadAllText(Path.Combine(dir, "cmd.txt")).Trim());
            Assert.Equal("stop", File.ReadAllText(Path.Combine(dir, "ps.txt")).Trim());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_real_runner_stops_waiting_for_a_script_that_goes_on()
    {
        string dir = Directory.CreateTempSubdirectory("maru action ").FullName;
        string cmd = Path.Combine(dir, "wait.cmd"), go = Path.Combine(dir, "go"), left = Path.Combine(dir, "left");
        File.WriteAllText(cmd, "@echo off\r\n:again\r\nif exist go goto done\r\nping -n 2 127.0.0.1 >nul\r\ngoto again\r\n:done\r\necho.> left\r\n");
        try { Assert.Equal("is still running", await new WindowsSessionActionRunner(limit: TimeSpan.FromMilliseconds(200)).Run(cmd, "start")); }
        finally
        {
            // Let it end by itself, then clear up as far as Windows allows.
            File.WriteAllText(go, "");
            for (int i = 0; i < 100 && !File.Exists(left); i++) await Task.Delay(100);
            for (int i = 0; i < 50 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { await Task.Delay(100); }
            }
        }
    }
}
