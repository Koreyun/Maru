using Serilog;

namespace Couch.Core.Logging;

public static class LogExtensions
{
    // Log text often holds device IDs such as MONITOR\GSM5CE9\{4d36e96e-...}; passing it as a
    // literal property keeps Serilog from reading the braces as a template, and :l writes it
    // without quotes, so the file reads exactly like the prototype's log.

    public static void Line(this ILogger log, string text) => log.Information("{Line:l}", text);

    public static void Warn(this ILogger log, string text) => log.Warning("{Line:l}", text);
}
