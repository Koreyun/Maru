using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Couch.Tests.Fakes;

/// <summary>Collects rendered log lines so tests can check what was logged.</summary>
public sealed class ListSink(List<string> lines) : ILogEventSink
{
    public void Emit(LogEvent logEvent)
    {
        lock (lines) lines.Add(logEvent.RenderMessage());
    }

    public static ILogger Logger(List<string> lines) =>
        new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new ListSink(lines)).CreateLogger();
}
