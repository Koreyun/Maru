using System.Text.RegularExpressions;

namespace Couch.Core;

/// <summary>
/// A second, isolated copy of Maru beside the installed one, for testing on the desk
///. Off unless the MARU_INSTANCE environment variable
/// is set to a short lowercase name (MARU_INSTANCE=test). Then the agent's pipe, the tray's and
/// session's mutexes, the loading screen's signal and the settings window's signals all end in
/// ".test", so the copy can never answer the installed shell, take the installed tray's place or
/// share its session lock; and the agent tracks only the shell it was built with (the installed
/// one, or another developer's, is also called Maru.exe). The agent and the shell log it when
/// they start.
/// </summary>
public static partial class TestInstance
{
    public const string Variable = "MARU_INSTANCE";

    private static readonly (string? Name, string? Problem) Current = Parse(Environment.GetEnvironmentVariable(Variable));

    /// <summary>The instance's name, or null for the normal (installed) Maru.</summary>
    public static string? Name => Current.Name;

    /// <summary>Why MARU_INSTANCE was set but not used (a name that is not allowed), or null.</summary>
    public static string? Problem => Current.Problem;

    public static bool Active => Current.Name is not null;

    /// <summary>1 to 16 lowercase letters and digits; anything else is not used (and said why), so a typo cannot reach the real names.</summary>
    public static (string? Name, string? Problem) Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);
        string v = raw.Trim();
        return Allowed().IsMatch(v)
            ? (v, null)
            : (null, $"{Variable}=\"{v}\" is not used: it must be 1 to 16 lowercase letters or digits");
    }

    /// <summary>A pipe, mutex or event name for this instance: unchanged normally, "name.test" for MARU_INSTANCE=test.</summary>
    public static string Isolate(string name, string? instance) => instance is null ? name : name + "." + instance;

    /// <summary><see cref="Isolate(string, string?)"/> for the instance this process runs as.</summary>
    public static string Isolate(string name) => Isolate(name, Name);

    /// <summary>
    /// Whether a running shell is this instance's own. A test instance: only the one built at
    /// <paramref name="expectedPath"/>. The normal Maru: any Maru.exe (port first, as before),
    /// except one known to run from somewhere else than its own shell, such as a developer's
    /// build in a worktree. TV checks 2026-11-19: leaving couch mode closed, and after 5 s
    /// ended, another worktree's `Maru.exe --profile-fixture` measuring on the desk.
    /// </summary>
    public static bool OwnsShell(string? processPath, string? expectedPath, string? instance) =>
        instance is null
            ? processPath is not { Length: > 0 } || expectedPath is not { Length: > 0 } || SamePath(processPath, expectedPath)
            : processPath is { Length: > 0 } && expectedPath is { Length: > 0 } && SamePath(processPath, expectedPath);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The line the agent and the shell log at start ("" for the normal Maru).</summary>
    public static string Describe(string? instance, string? problem) =>
        problem is not null ? "instance: " + problem + "; running as the normal Maru"
        : instance is null ? ""
        : $"instance: test instance '{instance}' ({Variable}): pipe, mutex and signal names end in .{instance}, and only the shell built beside this program is tracked";

    public static string Describe() => Describe(Name, Problem);

    [GeneratedRegex("^[a-z0-9]{1,16}$")]
    private static partial Regex Allowed();
}
