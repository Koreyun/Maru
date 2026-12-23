using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Links;

/// <summary>Does what a session action says: calls an address, or starts a file.</summary>
public interface ISessionActionRunner
{
    /// <summary>Sends this JSON to the address and says how it answered.</summary>
    Task<string> Post(Uri address, string json);

    /// <summary>Starts the file, with the event in the environment (MARU_EVENT), and says how it ended.</summary>
    Task<string> Run(string file, string eventName);
}

/// <summary>
/// Something of the person's own as a couch session starts and ends (SessionStartAction,
/// SessionEndAction): a web address, called with {"event":"start"} or {"event":"stop"}, or a script
/// or program on this PC. Never waited for: a lamp that does not answer must not hold up the screens.
/// An address often holds its own password, so the log only ever says whose it is.
/// </summary>
public sealed class SessionActions(Func<(string Start, string End)> targets, ISessionActionRunner runner, bool live, ILogger log)
{
    public const string StartEvent = "start", EndEvent = "stop";

    public static readonly IReadOnlyList<string> Files = [".exe", ".cmd", ".bat", ".ps1"];

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public Task Started() => Do(StartEvent, targets().Start);

    public Task Ended() => Do(EndEvent, targets().End);

    /// <summary>Why this cannot be an action, or null (empty is off).</summary>
    public static string? Problem(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0 || Address(t) is not null) return null;
        if (!Path.IsPathFullyQualified(t)) return "Write a web address (https://…) or a file with its whole path (C:\\…).";
        return Files.Contains(Path.GetExtension(t), StringComparer.OrdinalIgnoreCase) ? null : "The file must be a program or a script: exe, cmd, bat or ps1.";
    }

    private static Uri? Address(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Length > 0 ? u : null;

    /// <summary>For the log and the settings row: the address's host or the file's name, never the rest.</summary>
    public static string Describe(string? text)
    {
        string t = (text ?? "").Trim();
        return t.Length == 0 ? "" : Address(t) is { } u ? u.Host : Path.GetFileName(t);
    }

    private async Task Do(string name, string target)
    {
        target = target.Trim();
        if (target.Length == 0) return;
        string who = Describe(target);
        if (Problem(target) is { } problem) { log.Line($"action: {name}: not run ({problem})"); return; }
        if (!live) { log.Line($"dry-run: would run the {name} action ({who})"); return; }
        log.Line($"action: {name}: before: {who}");
        try
        {
            string result = Address(target) is { } address
                ? await runner.Post(address, $"{{\"event\":\"{name}\"}}").ConfigureAwait(false)
                : await runner.Run(target, name).ConfigureAwait(false);
            log.Line($"action: {name}: after: {who} {result}");
        }
        // The message of a failed call may hold the whole address: only its kind is logged.
        catch (Exception ex) { log.Warn($"action: {name}: {who} failed ({ex.GetType().Name})"); }
    }
}
