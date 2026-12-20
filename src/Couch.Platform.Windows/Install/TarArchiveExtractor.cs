using System.Diagnostics;
using Couch.Core.Install;

namespace Couch.Platform.Windows.Install;

/// <summary>
/// Reads archives with Windows' own tar.exe (System32, since Windows 10 1803): it is bsdtar on
/// libarchive. It reads this 7z (LZMA) only where it was built with liblzma: Windows 11 since about
/// 23H2, not Windows 10 (<see cref="CanRead7z"/>). Chosen over a NuGet 7z
/// reader so Maru ships no extra archive code for one file it unpacks once. Arguments are passed
/// one by one (no shell, no quoting), and only the one named entry is unpacked; bsdtar refuses
/// entries that climb out of the folder ("..") or are absolute unless told otherwise.
/// </summary>
public sealed class TarArchiveExtractor : IArchiveExtractor
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>%SystemRoot%\System32\tar.exe; never one found on PATH.</summary>
    public static string TarPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");

    public static bool IsAvailable => File.Exists(TarPath);

    /// <summary>Whether this Windows' tar was built with liblzma, from what "tar --version" says.</summary>
    public bool CanRead7z
    {
        get
        {
            try { return Reads7z(Run(CancellationToken.None, Environment.SystemDirectory, "--version")); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        }
    }

    /// <summary>"bsdtar 3.5.2 - libarchive 3.5.2 zlib/1.2.5.f-ipp" does not; "… liblzma/5.8.3 …" does.</summary>
    public static bool Reads7z(string version) => version.Contains("liblzma", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> List(string archive, CancellationToken ct) =>
        Run(ct, Path.GetDirectoryName(Path.GetFullPath(archive))!, "-tf", Path.GetFileName(archive)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => !e.EndsWith('/')).ToList();

    public void Extract(string archive, string entry, string folder, CancellationToken ct) =>
        Run(ct, Path.GetFullPath(folder), "-xf", Path.GetRelativePath(Path.GetFullPath(folder), Path.GetFullPath(archive)), entry);

    /// <summary>
    /// Runs tar.exe in <paramref name="folder"/>, with paths from there: it reads its arguments in
    /// Windows' old code page, so a full path through a user name like 마루 was not found.
    /// </summary>
    private static string Run(CancellationToken ct, string folder, params string[] args)
    {
        if (!IsAvailable) throw new InvalidOperationException($"tar.exe was not found at {TarPath}");
        var psi = new ProcessStartInfo(TarPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("tar.exe did not start");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using (ct.Register(() => { try { p.Kill(); } catch (InvalidOperationException) { } }))
        {
            if (!p.WaitForExit(Timeout))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                throw new IOException($"tar.exe {args[0]} took longer than {Timeout.TotalSeconds:0} s");
            }
        }
        ct.ThrowIfCancellationRequested();
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        if (p.ExitCode != 0) throw new IOException($"tar.exe {args[0]} failed ({p.ExitCode}): {error.Trim()}");
        return output;
    }
}
