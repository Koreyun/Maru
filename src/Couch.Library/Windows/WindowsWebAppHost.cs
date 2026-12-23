using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.WebApps;
using Couch.Library.WebApps;

namespace Couch.Library.Windows;

/// <summary>
/// Edge for the web apps (Core IWebAppHost). An app's processes are the msedge.exe processes
/// whose command line names its profile folder (Core EdgeLaunch.IsProfileProcess): Edge passes
/// --user-data-dir to every process it starts, so the desk's own Edge is never counted, closed
/// or ended. Command lines come from NtQueryInformationProcess (ProcessCommandLineInformation,
/// Windows 8.1 and later) with the least access right, and are read once per process.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsWebAppHost : IWebAppHost
{
    private const string EdgeProcess = "msedge";
    private readonly Dictionary<(int Pid, DateTime Started), string?> _lines = [];
    private readonly object _gate = new();
    private readonly bool _tapAltForFocus;

    /// <param name="tapAltForFocus">An Alt tap before asking for the front, the quick menu's workaround (QuickMenuTapAltForFocus).</param>
    public WindowsWebAppHost(bool tapAltForFocus = true) => _tapAltForFocus = tapAltForFocus;

    public string? FindEdge(string? setting) => EdgeLaunch.Find(setting, File.Exists,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public void EnsureFolder(string folder) => Directory.CreateDirectory(folder);

    public IReadOnlyList<AppProcess> Processes(string profileFolder)
    {
        var pids = Pids(profileFolder);
        if (pids.Count == 0) return [];
        var withWindow = Windows(pids).Select(w => w.Pid).ToHashSet();
        return [.. pids.Select(p => new AppProcess(p, withWindow.Contains(p)))];
    }

    public int Start(string edge, string arguments)
    {
        var info = new ProcessStartInfo(edge, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(edge) ?? "" };
        using var p = Process.Start(info) ?? throw new InvalidOperationException("Edge did not start");
        return p.Id;
    }

    public int StartTv(string edge, string arguments, TvPage page, Action<string> note)
    {
        var toEdge = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var fromEdge = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        Process p;
        try
        {
            // Chromium's switches: the pipe instead of a port, and on Windows the two inherited handles (read, write).
            // Under a Windows compatibility layer Edge starts itself a second time and ends the first, which loses
            // the pipe; the last switch is the one it gives that second start, so it stays with the first.
            string pipes = $" --edge-skip-compat-layer-relaunch --remote-debugging-pipe --remote-debugging-io-pipes={toEdge.GetClientHandleAsString()},{fromEdge.GetClientHandleAsString()}";
            var info = new ProcessStartInfo(edge, arguments + pipes) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(edge) ?? "" };
            p = Process.Start(info) ?? throw new InvalidOperationException("Edge did not start");
        }
        catch
        {
            toEdge.Dispose();
            fromEdge.Dispose();
            throw;
        }
        finally
        {
            toEdge.DisposeLocalCopyOfClientHandle();
            fromEdge.DisposeLocalCopyOfClientHandle();
        }
        using (p)
        {
            int pid = p.Id;
            var link = new TvPageLink(toEdge, fromEdge);
            try { link.Open(page, TvPageLimit); }
            catch (Exception ex)
            {
                link.Dispose();
                try { p.Kill(entireProcessTree: true); }
                catch (Exception kill) when (kill is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
                throw new InvalidOperationException($"its page could not be opened as a TV ({ex.Message})", ex);
            }
            Showing = link;
            _ = Follow(link, page, note);
            return pid;
        }
    }

    private static readonly TimeSpan TvPageLimit = TimeSpan.FromSeconds(10);

    /// <summary>Holds the link while the app runs (what it told Edge ends with it), and says once in the log whether the site kept the TV screens.</summary>
    private static async Task Follow(TvPageLink link, TvPage page, Action<string> note)
    {
        await Task.Delay(TvPageLimit).ConfigureAwait(false);
        if (!link.Ended && link.Where(TimeSpan.FromSeconds(3)) is { } at)
        {
            var asked = new Uri(page.Url);
            note(at.StartsWith(asked.Host + asked.AbsolutePath, StringComparison.OrdinalIgnoreCase)
                ? $"the TV screens are up ({at})"
                : $"the site did not keep the TV screens: asked for {asked.Host}{asked.AbsolutePath}, now on {at}");
        }
        // YouTube's device message comes with the home screen, which can wait for "who is watching": asked for a few minutes, said when the answer changes.
        bool notice = page.Script?.Contains(TvPage.DeviceNoticeName, StringComparison.Ordinal) == true;
        string said = "";
        for (int s = 0; !link.Ended; s++)
        {
            if (notice && s < 300 && s % 5 == 0 && link.Evaluate(TvPage.DeviceNoticeExpression, TimeSpan.FromSeconds(3)) is { Length: > 0 } did && did != said)
            {
                said = did;
                note($"YouTube's message about old devices: {did}");
            }
            await Task.Delay(1000).ConfigureAwait(false);
        }
        Interlocked.CompareExchange(ref _showing, null, link);
        link.Dispose();
    }

    private static TvPageLink? _showing;

    /// <summary>The link of the app opened as a TV last, while it is open (one runs at a time): the surround sets its picture hold through it.</summary>
    public static TvPageLink? Showing
    {
        get => Volatile.Read(ref _showing) is { Ended: false } link ? link : null;
        private set => Volatile.Write(ref _showing, value);
    }

    public int Restore(string profileFolder)
    {
        var windows = Windows(Pids(profileFolder));
        foreach (var (hwnd, _) in windows)
        {
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            if (_tapAltForFocus)
            {
                keybd_event(VkMenu, 0, 0, 0);
                keybd_event(VkMenu, 0, KeyUp, 0);
            }
            SetForegroundWindow(hwnd);
        }
        return windows.Count;
    }

    public int Close(string profileFolder)
    {
        var windows = Windows(Pids(profileFolder));
        foreach (var (hwnd, _) in windows) PostMessage(hwnd, WmClose, 0, 0);
        return windows.Count;
    }

    public int Minimise(string profileFolder)
    {
        var windows = Windows(Pids(profileFolder));
        // SW_MINIMIZE hands the activation to the next window (the shell, already back in front).
        foreach (var (hwnd, _) in windows) ShowWindow(hwnd, SwMinimize);
        return windows.Count;
    }

    public int End(string profileFolder)
    {
        int n = 0;
        foreach (int pid in Pids(profileFolder))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
                n++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return n;
    }

    /// <summary>The app's process ids: msedge.exe with its profile folder on the command line.</summary>
    private List<int> Pids(string profileFolder)
    {
        var mine = new List<int>();
        var live = new HashSet<(int, DateTime)>();
        foreach (var p in Process.GetProcessesByName(EdgeProcess))
        {
            using (p)
            {
                DateTime started;
                try { started = p.StartTime; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { continue; }
                var key = (p.Id, started);
                live.Add(key);
                string? line;
                lock (_gate)
                {
                    if (!_lines.TryGetValue(key, out line)) _lines[key] = line = CommandLine(p.Id);
                }
                if (EdgeLaunch.IsProfileProcess(line, profileFolder)) mine.Add(p.Id);
            }
        }
        lock (_gate)
            foreach (var gone in _lines.Keys.Where(k => !live.Contains(k)).ToList()) _lines.Remove(gone);
        return mine;
    }

    /// <summary>Visible, unowned top-level windows of these processes (minimised ones included).</summary>
    private static List<(nint Hwnd, int Pid)> Windows(IReadOnlyCollection<int> pids)
    {
        var found = new List<(nint, int)>();
        if (pids.Count == 0) return found;
        var set = pids.ToHashSet();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (set.Contains((int)pid) && IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == 0) found.Add((hwnd, (int)pid));
            return true;
        }, 0);
        return found;
    }

    /// <summary>A process's command line, or null when Windows will not say.</summary>
    internal static string? CommandLine(int pid)
    {
        nint h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == 0) return null;
        try
        {
            NtQueryInformationProcess(h, ProcessCommandLineInformation, 0, 0, out int size);
            if (size <= 0 || size > 1 << 20) return null;
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buffer, size, out _) != 0) return null;
                // A UNICODE_STRING: ushort Length (bytes), ushort MaximumLength, then the pointer to the characters.
                int length = Marshal.ReadInt16(buffer) & 0xFFFF;
                nint chars = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return length == 0 || chars == 0 ? null : Marshal.PtrToStringUni(chars, length / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseHandle(h); }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const uint WmClose = 0x0010;
    private const int SwMinimize = 6, SwRestore = 9;
    private const uint GwOwner = 4;
    private const byte VkMenu = 0x12;
    private const uint KeyUp = 0x0002;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int infoClass, nint info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
}
