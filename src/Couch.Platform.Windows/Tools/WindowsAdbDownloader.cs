using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Couch.Core.Logging;
using Couch.Core.Setup;
using Serilog;

namespace Couch.Platform.Windows.Tools;

/// <summary>
/// Downloads Google's SDK Platform-Tools into %LOCALAPPDATA%\Maru\tools\platform-tools when the
/// person chooses it in setup. Unpacks into a side folder first, checks that adb.exe carries a
/// valid Windows signature from Google LLC, and only then puts the folder in place. Anything
/// that fails leaves the old copy (if any) as it was and nothing half-unpacked behind.
/// </summary>
public sealed class WindowsAdbDownloader(string dataDirectory, ILogger log, HttpMessageHandler? handler = null) : IAdbDownloader
{
    /// <summary>A download that brings nothing for this long has stopped (HttpClient's own limit ends with the headers).</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromSeconds(30);

    public async Task<AdbDownloadResult> DownloadAsync(Action<string> say, CancellationToken cancel)
    {
        string tools = AdbDownload.ToolsFolder(dataDirectory);
        string zip = Path.Combine(tools, "platform-tools-download.zip");
        string staging = Path.Combine(tools, "platform-tools-new");
        string final = Path.Combine(tools, AdbDownload.ZipFolder);
        try
        {
            Directory.CreateDirectory(tools);
            log.Line($"adb download: fetching {AdbDownload.Url} (the person chose it in setup)");
            say("Downloading from Google…");
            long bytes = await Fetch(zip, cancel);
            log.Line($"adb download: {bytes} bytes");

            say("Unpacking…");
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            int files = 0;
            using (var archive = ZipFile.OpenRead(zip))
            {
                foreach (var entry in archive.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (AdbDownload.EntryTarget(staging, entry.FullName) is not { } target) continue;
                    if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                    files++;
                }
            }
            string adb = AdbDownload.AdbPathIn(staging);
            if (!File.Exists(adb)) return Fail("the download has no adb.exe in it");
            log.Line($"adb download: unpacked {files} files");

            say("Checking Google's signature…");
            if (SignatureProblem(adb) is { } problem) return Fail(problem);

            // Swap in the new folder; an old copy is set aside first and removed afterwards.
            string? old = null;
            if (Directory.Exists(final))
            {
                old = final + "-old-" + DateTime.UtcNow.Ticks;
                try { Directory.Move(final, old); }
                catch (IOException) { return Fail("the old copy is in use; close anything using adb.exe and try again"); }
            }
            Directory.Move(Path.Combine(staging, AdbDownload.ZipFolder), final);
            if (old is not null) TryDelete(old);
            string path = AdbDownload.AdbPathIn(tools);
            log.Line($"adb download: in place at {path}");
            return new AdbDownloadResult(true, "Google's Android tool is ready.", path);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return Fail("stopped"); }
        // Windows' own sentences ("No such host is known. (dl.google.com:443)") are for the log.
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return Fail(NoAnswer, ex.Message); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 0x70 or 0x27) { return Fail("there is not enough room on the disk", ex.Message); }
        catch (UnauthorizedAccessException ex) { return Fail("Windows did not let it be saved", ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Fail(ex.Message);
        }
        finally
        {
            TryDelete(staging);
            try { if (File.Exists(zip)) File.Delete(zip); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public const string NoAnswer = "Google could not be reached; check the internet connection and try again";

    private AdbDownloadResult Fail(string why, string? detail = null)
    {
        log.Line("adb download: not done: " + why + (detail is null ? "" : $" ({detail})"));
        return new AdbDownloadResult(false, "Not downloaded: " + why + ".");
    }

    private async Task<long> Fetch(string zip, CancellationToken cancel)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(3);
        using var response = await http.GetAsync(AdbDownload.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > AdbDownload.MaxBytes)
            throw new InvalidDataException("the download is far bigger than expected");
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = File.Create(zip);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await ReadSome(input, buffer, cancel)) > 0)
        {
            total += read;
            if (total > AdbDownload.MaxBytes) throw new InvalidDataException("the download is far bigger than expected");
            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
        }
        return total;
    }

    private async Task<int> ReadSome(Stream input, byte[] buffer, CancellationToken cancel)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stall.CancelAfter(StallLimit);
        try { return await input.ReadAsync(buffer, stall.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException("Google's server stopped answering; check the internet connection and try again");
        }
    }

    /// <summary>Null if Windows trusts the file's signature and it is Google's; else why not.</summary>
    private string? SignatureProblem(string file)
    {
        int trust = WinTrust.Verify(file);
        if (trust != 0)
        {
            log.Line($"adb download: Windows does not trust adb.exe's signature (0x{trust:X8})");
            return "adb.exe's signature is not valid";
        }
        string? subject;
        try
        {
#pragma warning disable SYSLIB0057 // reads the signer of a signed file; there is no newer call for that
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            subject = cert.Subject;
        }
        catch (System.Security.Cryptography.CryptographicException) { subject = null; }
        log.Line($"adb download: adb.exe is signed by {subject ?? "(unreadable)"}");
        return AdbDownload.SignedByGoogle(subject) ? null : "adb.exe is not signed by Google";
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>WinVerifyTrust with the standard Authenticode policy, no UI, no revocation lookups.</summary>
    private static class WinTrust
    {
        private static Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Data
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;          // 2 = WTD_UI_NONE
            public uint fdwRevocationChecks; // 0 = WTD_REVOKE_NONE
            public uint dwUnionChoice;       // 1 = WTD_CHOICE_FILE
            public IntPtr pFile;
            public uint dwStateAction;       // 1 = verify, 2 = close
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref Data data);

        public static int Verify(string path)
        {
            IntPtr name = Marshal.StringToHGlobalUni(path);
            IntPtr file = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            try
            {
                Marshal.StructureToPtr(new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = name }, file, false);
                var data = new Data
                {
                    cbStruct = (uint)Marshal.SizeOf<Data>(),
                    dwUIChoice = 2,
                    fdwRevocationChecks = 0,
                    dwUnionChoice = 1,
                    pFile = file,
                    dwStateAction = 1,
                };
                int result = WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);
                data.dwStateAction = 2;
                WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(file);
                Marshal.FreeHGlobal(name);
            }
        }
    }
}
