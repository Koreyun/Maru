using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Couch.Core.Logging;

/// <summary>
/// The one log every Maru program writes to: a file per day in %LOCALAPPDATA%\Maru\logs,
/// in the prototype's line format (see Log in prototype/CouchMode.ps1):
///   2026-11-15 12:12:39  [36160] display: desk arrangement captured
/// with the level added after the process id (INF, WRN, ERR) so warnings stand out.
/// </summary>
public static class CouchLog
{
    public const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss}  [{ProcessId}] {Level:u3} {Message:lj}{NewLine}{Exception}";

    /// <summary>maru-20261115.log, maru-20261116.log, ... (Couch wrote couch-*.log; those stay in Couch's own folder).</summary>
    public const string FileNamePattern = Brand.LogPrefix + ".log";

    /// <summary>The most one log file holds before the next is started (a day's log is usually a few megabytes).</summary>
    public const long FileSizeLimitBytes = 32L * 1024 * 1024;

    public static Logger Create(string logDirectory, string program, LogEventLevel minimumLevel = LogEventLevel.Debug)
    {
        Directory.CreateDirectory(logDirectory);
        return new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .Enrich.WithProperty("ProcessId", Environment.ProcessId)
            .Enrich.WithProperty("Program", program)
            .WriteTo.File(
                Path.Combine(logDirectory, FileNamePattern),
                outputTemplate: OutputTemplate,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 60,
                // At most this much a file (Serilog's own default is 1 GB): a runaway log rolls to a
                // new file, and with the 60 kept, the logs can never take more than about 2 GB.
                fileSizeLimitBytes: FileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                // The agent and the shell may write at the same time.
                shared: true)
            .CreateLogger();
    }
}
