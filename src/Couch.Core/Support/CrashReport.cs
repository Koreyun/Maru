using System.Globalization;
using System.Text;

namespace Couch.Core.Support;

/// <summary>
/// What a crash leaves behind: one plain text file in the logs
/// folder, crash-YYYYMMDD-HHMMSS-PROGRAM.txt, with the time, the program and its version, where
/// the exception was caught, the exception with its inner ones, and the last lines of the log.
/// Send logs picks it up with the logs (LogBundle takes every .txt there).
/// </summary>
public static class CrashReport
{
    /// <summary>How many of the log's last lines go into a report.</summary>
    public const int LogLines = 200;

    /// <summary>The exit code of a shell that ended because of a crash (any code but 0 counts as a crash to the agent, ShellExitRule).</summary>
    public const int ShellExitCode = 70;

    /// <summary>How long the shell's crash screen waits for a choice before it goes back to the desk by itself.</summary>
    public static readonly TimeSpan AutoDeskAfter = TimeSpan.FromSeconds(30);

    public static string FileName(DateTime localTime, string program) =>
        $"crash-{localTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Safe(program)}.txt";

    /// <summary>The report's text. <paramref name="source"/> says which handler caught it ("UI thread", "background thread", ...).</summary>
    public static string Build(DateTime localTime, string program, string version, string source, bool fatal,
        Exception exception, IReadOnlyList<string> lastLogLines, IReadOnlyList<string>? context = null)
    {
        var b = new StringBuilder();
        b.AppendLine($"{Brand.AppName} crash report");
        b.AppendLine($"time:     {localTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        b.AppendLine($"program:  {program} {version}");
        b.AppendLine($"caught:   {source}{(fatal ? " (the program ends)" : " (the program carries on)")}");
        b.AppendLine($"error:    {exception.GetType().FullName}: {OneLine(exception.Message)}");
        foreach (var line in context ?? []) b.AppendLine("context:  " + line);
        b.AppendLine();
        b.AppendLine("---- exception ----");
        b.AppendLine(Describe(exception));
        b.AppendLine();
        b.AppendLine($"---- the last {lastLogLines.Count} log lines ----");
        foreach (var line in lastLogLines) b.AppendLine(line);
        return b.ToString();
    }

    /// <summary>The exception, then each inner exception (and every one of an AggregateException), each with its stack.</summary>
    public static string Describe(Exception exception)
    {
        var b = new StringBuilder();
        Append(b, exception, 0);
        return b.ToString().TrimEnd();
    }

    private static void Append(StringBuilder b, Exception e, int depth)
    {
        if (depth > 8) { b.AppendLine("(more inner exceptions left out)"); return; }
        string indent = new(' ', depth * 2);
        b.AppendLine($"{indent}{(depth == 0 ? "" : "inner: ")}{e.GetType().FullName}: {OneLine(e.Message)}");
        if (e.StackTrace is { Length: > 0 } stack)
            foreach (var line in stack.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)) b.AppendLine(indent + line);
        if (e is AggregateException agg)
            foreach (var inner in agg.InnerExceptions) Append(b, inner, depth + 1);
        else if (e.InnerException is { } next) Append(b, next, depth + 1);
    }

    /// <summary>The newest <paramref name="count"/> lines of the given lines (oldest first).</summary>
    public static IReadOnlyList<string> Tail(IEnumerable<string> lines, int count)
    {
        var q = new Queue<string>(count);
        foreach (var line in lines)
        {
            if (q.Count == count) q.Dequeue();
            q.Enqueue(line);
        }
        return q.ToArray();
    }

    /// <summary>
    /// The last lines of the newest maru-*.log in the folder, read while the log is still open
    /// for writing (the shell and the agent share it). Empty when there is none or it cannot be read.
    /// </summary>
    public static IReadOnlyList<string> LastLogLines(string logDirectory, int count = LogLines)
    {
        if (!Directory.Exists(logDirectory)) return [];
        try
        {
            var newest = new DirectoryInfo(logDirectory).GetFiles(Brand.LogPrefix + "*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest is null) return [];
            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line) lines.Add(line);
            return Tail(lines, count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [$"(the log could not be read: {ex.Message})"];
        }
    }

    /// <summary>Writes the report; the file's full path, or null (never throws: a crash handler must not crash).</summary>
    public static string? Write(string logDirectory, DateTime localTime, string program, string text)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            string path = Path.Combine(logDirectory, FileName(localTime, program));
            for (int n = 2; File.Exists(path) && n < 100; n++)
                path = Path.Combine(logDirectory, Path.GetFileNameWithoutExtension(FileName(localTime, program)) + $"-{n}.txt");
            File.WriteAllText(path, text);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>How many crash reports are kept by default (the setting CrashReportsKept).</summary>
    public const int DefaultKept = 100;

    /// <summary>
    /// Removes all but the newest <paramref name="keep"/> crash reports in the folder (by the time
    /// in their names, then by when they were written); 0 keeps them all. Returns a line to log,
    /// or "" when nothing was removed. Never throws.
    /// </summary>
    public static string Prune(string logDirectory, int keep)
    {
        if (keep <= 0) return "";
        try
        {
            if (!Directory.Exists(logDirectory)) return "";
            var reports = new DirectoryInfo(logDirectory).GetFiles("crash-*.txt")
                .OrderByDescending(f => f.Name.Length >= 21 ? f.Name[..21] : f.Name, StringComparer.Ordinal) // crash-YYYYMMDD-HHMMSS
                .ThenByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            if (reports.Count <= keep) return "";
            int removed = 0, failed = 0;
            foreach (var old in reports.Skip(keep))
            {
                try { old.Delete(); removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            }
            return $"crash reports: {reports.Count} in the logs folder; removed the {removed} oldest, kept the newest {keep} (CrashReportsKept)" +
                   (failed > 0 ? $"; {failed} could not be removed" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"crash reports: could not tidy the logs folder: {ex.Message}";
        }
    }

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

    private static string Safe(string program) =>
        new(program.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-').ToArray());
}

/// <summary>A failure made on purpose by <see cref="CrashTest"/>.</summary>
public sealed class CrashTestException(string message) : Exception(message);

/// <summary>
/// Failures made on purpose, for checking crash recovery in tester builds: the variable
/// MARU_CRASH_TEST, read only when MARU_DATA_ROOT also points at a scratch folder, so the
/// installed Maru never reads it. Release builds leave it out. Kinds:
///   ui, task, thread   the shell throws on its interface thread, in a lost task, or on a background thread
///   watcher            the tray's controller watcher throws on its first two starts (watcher-always: every start)
///   agent              the agent throws on a background thread (a fatal crash)
///   enter:STEP         CouchSession.Enter throws as STEP starts (EnterStep names, e.g. enter:displays)
/// An optional delay in seconds follows an at sign: ui@5.
/// </summary>
public static class CrashTest
{
    public const string Variable = "MARU_CRASH_TEST";

    public sealed record Request(string Kind, string Argument, TimeSpan Delay);

    /// <summary>The request in effect for this process, or null. Release builds never read the variable.</summary>
    public static Request? Current { get; } = ReadVariable();

    private static Request? ReadVariable()
    {
        Request? request = null;
        return request;
    }

    public static Request? Parse(string? raw, string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(dataRoot)) return null;
        string v = raw.Trim().ToLowerInvariant();
        var delay = TimeSpan.Zero;
        int at = v.IndexOf('@');
        if (at >= 0)
        {
            if (double.TryParse(v[(at + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0) delay = TimeSpan.FromSeconds(sec);
            v = v[..at];
        }
        int colon = v.IndexOf(':');
        string kind = colon >= 0 ? v[..colon] : v, arg = colon >= 0 ? v[(colon + 1)..] : "";
        return kind is "ui" or "task" or "thread" or "watcher" or "watcher-always" or "agent" or "enter"
            ? new Request(kind, arg, delay) : null;
    }

    public static bool Is(string kind) => Current?.Kind == kind;

    /// <summary>The line a program logs at start when a crash test is on ("" otherwise).</summary>
    public static string Describe() => Current is { } r
        ? $"crash test: {Variable}={r.Kind}{(r.Argument.Length > 0 ? ":" + r.Argument : "")}{(r.Delay > TimeSpan.Zero ? $" after {r.Delay.TotalSeconds:0.#} s" : "")} (only because {IO.DataRoot.Variable} is set)"
        : "";
}
