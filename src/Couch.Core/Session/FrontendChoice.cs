using Couch.Core.Settings;

namespace Couch.Core.Session;

/// <summary>
/// Which frontend a run really uses, and which process the loading screen follows for it.
/// Frontend = couch (the default; the value keeps Couch's name so existing settings still work)
/// needs the Maru shell, Maru.exe; when it cannot be found the run opens no frontend. That is
/// logged and shown (the tray's notice uses CouchErrors.FrontendMissing).
/// </summary>
public static class FrontendChoice
{
    public const string Couch = "couch", None = "none";

    /// <summary>The process name (without .exe) the loading screen tracks.</summary>
    public const string ShellProcess = Brand.ShellProcess;

    /// <param name="Settings">The settings the run uses (Frontend replaced when it fell back).</param>
    /// <param name="FellBack">The shell was asked for but not found, so no frontend opens.</param>
    /// <param name="Line">One log line saying what was chosen and why.</param>
    public sealed record Resolution(CouchSettings Settings, bool FellBack, string Line);

    /// <summary>
    /// Settings with the frontend this run uses. <paramref name="shellExe"/> is where
    /// Maru.exe was found, or null when it was not.
    /// </summary>
    public static Resolution Resolve(CouchSettings settings, string? shellExe)
    {
        if (!Is(settings.Frontend, Couch))
            return new(settings, false, $"frontend: {settings.Frontend} (Frontend setting)");
        if (shellExe is not null)
            return new(settings, false, $"frontend: couch, the {Brand.AppName} shell at {shellExe}");
        string where = settings.ShellExe.Length > 0 ? settings.ShellExe : $"{Brand.ShellExe} next to {Brand.AgentExe}";
        return new(SettingsCatalog.With(settings, nameof(CouchSettings.Frontend), None), true,
            $"frontend: Frontend = couch, but the {Brand.AppName} shell was not found ({where}); no frontend opens this run. Fix ShellExe in settings.json or reinstall {Brand.AppName}");
    }

    /// <summary>
    /// The process the loading screen tracks as "the frontend" (CouchCurtain's Checker sets
    /// CurtainDirector.FrontendPid from it), or "" for none: only while
    /// RestoreDeskWhenFrontendCloses is on.
    /// </summary>
    public static string CurtainWatchProcess(CouchSettings s)
    {
        if (!s.RestoreDeskWhenFrontendCloses) return "";
        if (Is(s.Frontend, Couch)) return ShellProcess;
        return "";
    }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
