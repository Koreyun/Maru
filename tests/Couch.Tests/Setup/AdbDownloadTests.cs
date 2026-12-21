using System.IO.Compression;
using System.Net;
using Couch.Core.Setup;
using Couch.Platform.Windows.Tools;
using Couch.Tests.Fakes;

namespace Couch.Tests.Setup;

/// <summary>Setup's download of Google's Platform-Tools: the rules, and a download that never leaves this PC.</summary>
public class AdbDownloadTests
{
    [Fact]
    public void It_downloads_only_from_googles_own_address()
    {
        Assert.StartsWith("https://dl.google.com/android/repository/", AdbDownload.Url, StringComparison.Ordinal);
        Assert.Contains(AdbDownload.Consent, l => l.Contains("dl.google.com"));
        Assert.Contains(AdbDownload.Consent, l => l.Contains("developer.android.com/studio/terms"));
    }

    [Theory]
    [InlineData("platform-tools/adb.exe", true)]
    [InlineData("platform-tools/AdbWinApi.dll", true)]
    [InlineData("platform-tools/", true)]
    [InlineData("other/readme.txt", false)]
    [InlineData("platform-tools/../../evil.exe", false)]
    [InlineData("../platform-tools/adb.exe", false)]
    [InlineData(@"platform-tools\..\..\evil.exe", false)]
    [InlineData("platform-tools/C:/Windows/evil.exe", false)]
    public void Only_platform_tools_is_unpacked_and_never_outside_its_folder(string entry, bool taken)
    {
        string root = Path.Combine(Path.GetTempPath(), "maru-adb-test");
        string? target = AdbDownload.EntryTarget(root, entry);
        Assert.Equal(taken, target is not null);
        if (target is not null) Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, target, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US", true)]
    [InlineData("CN=Google LLC, O=Googles LLC, C=US", false)]
    [InlineData("CN=O=Google LLC Fake, O=Someone Else", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_googles_signature_is_accepted(string? subject, bool ok)
    {
        Assert.Equal(ok, AdbDownload.SignedByGoogle(subject));
    }

    [Fact]
    public void The_setting_keeps_localappdata_as_a_variable()
    {
        Assert.Equal(@"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe",
            AdbDownload.ForSetting(@"C:\Users\x\AppData\Local\Maru\tools\platform-tools\adb.exe", @"C:\Users\x\AppData\Local"));
        Assert.Equal(@"D:\Other\adb.exe", AdbDownload.ForSetting(@"D:\Other\adb.exe", @"C:\Users\x\AppData\Local"));
        Assert.Equal(@"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe",
            AdbDownload.AdbPathIn(AdbDownload.ToolsFolder(@"%LOCALAPPDATA%\Maru")));
    }

    /// <summary>Hands back a made-up zip, so no test ever reaches Google.</summary>
    private sealed class ZipHandler(byte[] zip) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }
        return ms.ToArray();
    }

    [Fact]
    public async Task An_unsigned_adb_is_refused_and_the_old_copy_stays()
    {
        string data = Path.Combine(Path.GetTempPath(), "maru-adb-" + Guid.NewGuid().ToString("N"));
        try
        {
            string old = Path.Combine(data, "tools", "platform-tools", "adb.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, "the copy that works");
            var handler = new ZipHandler(Zip(("platform-tools/adb.exe", "not really adb"), ("../escape.txt", "x")));
            var log = new FakeWorld().Log;
            var said = new List<string>();

            var result = await new WindowsAdbDownloader(data, log, handler).DownloadAsync(said.Add, CancellationToken.None);

            Assert.False(result.Ok);
            Assert.Null(result.AdbPath);
            Assert.Contains("signature", result.Message);
            Assert.Equal([new Uri(AdbDownload.Url)], handler.Asked);
            Assert.Equal("the copy that works", File.ReadAllText(old));
            // Nothing half-done is left behind, and nothing escaped the folder.
            Assert.Equal(["platform-tools"], Directory.GetFileSystemEntries(Path.Combine(data, "tools")).Select(Path.GetFileName));
            Assert.False(File.Exists(Path.Combine(data, "escape.txt")));
            Assert.Contains("Checking Google's signature…", said);
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, recursive: true); }
    }

    [Fact]
    public async Task A_download_without_adb_is_refused()
    {
        string data = Path.Combine(Path.GetTempPath(), "maru-adb-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new ZipHandler(Zip(("something-else/readme.txt", "hello")));
            var result = await new WindowsAdbDownloader(data, new FakeWorld().Log, handler).DownloadAsync(_ => { }, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Contains("no adb.exe", result.Message);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(data, "tools")));
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, recursive: true); }
    }
}
